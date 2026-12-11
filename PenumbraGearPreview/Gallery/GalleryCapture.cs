using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Dalamud.Interface.Textures;
using PenumbraGearPreview.Game;
using PenumbraGearPreview.Ipc;
using PenumbraGearPreview.Preview;

namespace PenumbraGearPreview.Gallery;

/// <summary>
/// Takes the gallery's pictures. Whenever a preview has finished dressing the Try On character and everything has loaded,
/// the Try On render is copied straight from the game's texture (no screenshot, so no windows in the way) and saved, unless
/// the gallery already has an up-to-date picture of it. It can also walk through a list of mods to picture them all.
/// </summary>
/// <remarks>
/// Pictures are only taken when they can be compared: the mod alone (nothing kept for an outfit), only its gear shown, the
/// default idle pose and an unturned view. Mods turned off because they change the same gear don't mix in, so a picture
/// shows the mod itself even if another mod overrides it in game.
/// </remarks>
internal sealed unsafe class GalleryCapture
{
    private static readonly Guid JpegContainer = new("19e4a5aa-5662-4fc5-a0c0-1758028e1057");

    private static readonly IReadOnlyDictionary<string, object> JpegProps = new Dictionary<string, object> { ["ImageQuality"] = 0.9f };

    /// <summary> Frames everything has to stay loaded before the picture, on top of the configured delay. </summary>
    private const int MinReadyFrames = 8;

    private readonly PreviewController controller;
    private readonly ModCatalog        catalog;
    private readonly PenumbraIpc       ipc;
    private readonly GalleryStore      store;
    private readonly Configuration     config;

    private int      watchedVersion = -1;
    private bool     handled;
    private int      readyFrames;
    private DateTime readySince = DateTime.MaxValue;

    private Task?        saving;
    private PendingShot? savingShot;

    private readonly HashSet<string> retakes = new(StringComparer.OrdinalIgnoreCase);
    private string?  modRoot;
    private DateTime modRootRead = DateTime.MinValue;

    private sealed record PendingShot(GalleryShot Shot, string Path, int PlanVersion);

    /// <summary> How the last preview went for the gallery: (mod directory, plan version, picture taken or not needed). </summary>
    private (string Directory, int Version, bool Ok, string Note)? lastOutcome;

    public GalleryCapture(PreviewController controller, ModCatalog catalog, PenumbraIpc ipc, GalleryStore store, Configuration config)
    {
        this.controller = controller;
        this.catalog    = catalog;
        this.ipc        = ipc;
        this.store      = store;
        this.config     = config;
    }

    /// <summary> A short line about pictures for the preview window. </summary>
    public string Status { get; private set; } = string.Empty;

    public StatusKind StatusKind { get; private set; }

    /// <summary> Shown in the preview window next to the status: the view has to be reset before pictures are taken. </summary>
    public bool NeedsViewReset { get; private set; }

    /// <summary> Pictures are held up by a setting or view the user chose (not by loading). </summary>
    public bool UserBlocked { get; private set; }

    /// <summary> For the self-test: the current preview has been dealt with (picture saved, not needed, or held up). </summary>
    public bool Settled
        => saving == null && !controller.IsRequestPending && watchedVersion == controller.PlanVersion && (handled || UserBlocked);

    /// <summary> Take a new picture of this mod the next time it is previewed, even if the gallery has one. </summary>
    public void RequestRetake(string directory)
    {
        retakes.Add(directory);
        skipped.Remove(directory);
        if (controller.IsShowing(directory))
            handled = false;
    }

    /// <summary> Framework tick, after the preview controller's. </summary>
    public void Update()
    {
        store.Update();
        if (saving != null)
        {
            if (!saving.IsCompleted)
                return;

            FinishSave();
        }

        UpdateScan();
        if (!config.GalleryAutoCapture && !Scanning)
        {
            SetStatus(string.Empty);
            NeedsViewReset = false;
            return;
        }

        if (controller.PlanVersion != watchedVersion)
        {
            watchedVersion = controller.PlanVersion;
            handled        = false;
            readyFrames    = 0;
            readySince     = DateTime.MaxValue;
        }

        if (handled)
            return;

        var blocker = Blocker(out var waiting);
        NeedsViewReset = blocker != null && controller.ViewTurned;
        if (blocker != null || waiting)
        {
            readyFrames = 0;
            readySince  = DateTime.MaxValue;
            if (blocker != null)
                SetStatus(blocker, StatusKind.Warning);
            else if (controller.Current is { Collection: var c } && c != Guid.Empty)
                SetStatus("Gallery: waiting for the character to load...", StatusKind.Info);
            else
                SetStatus(string.Empty);
            return;
        }

        if (readyFrames++ == 0)
            readySince = DateTime.UtcNow;
        if (readyFrames < MinReadyFrames || DateTime.UtcNow - readySince < TimeSpan.FromMilliseconds(Math.Clamp(config.GalleryPictureDelayMs, 0, 5000)))
        {
            SetStatus("Gallery: taking a picture...", StatusKind.Info);
            return;
        }

        var current = controller.Current!;
        var shot    = Describe(current);
        handled = true;
        if (!NeedsPicture(shot, out var why))
        {
            SetStatus("Gallery: already has this picture.", StatusKind.Info);
            lastOutcome = (current.Gear.Directory, watchedVersion, true, "up to date");
            return;
        }

        StartSave(shot, why);
    }

    /// <summary>
    /// Why no picture can be taken of what is shown (null if one can), or <paramref name="waiting"/> if it just isn't ready.
    /// Only the reasons the user can do something about are returned as text.
    /// </summary>
    private string? Blocker(out bool waiting)
    {
        waiting     = false;
        UserBlocked = false;
        if (controller.Current is not { } current || current.Collection == Guid.Empty || !current.Gear.HasGear || controller.LoneItem != null)
        {
            waiting = true;
            return null;
        }

        UserBlocked = true;
        if (controller.Pinned.Count > 0)
            return "Gallery: no pictures while an outfit is kept.";
        if (controller.Pose != 0)
            return "Gallery: pictures are only taken in the default idle pose.";
        if (controller.ViewTurned)
            return "Gallery: pictures are paused while the view is turned.";

        UserBlocked = false;
        if (controller.IsRequestPending || controller.IsDressing || !TryOnService.IsOpen)
        {
            waiting = true;
            return null;
        }

        if (TryOnService.HideOtherEquipment == false)
        {
            UserBlocked = true;
            return "Gallery: pictures are only taken with \"Only show the mod's gear\" on.";
        }

        if (controller.SomeFailed)
        {
            lastOutcome = (current.Gear.Directory, controller.PlanVersion, false, "not every item could be put on");
            handled     = true;
            return "Gallery: not every item could be put on, so no picture was taken.";
        }

        if (!controller.AllPutOn || !TryOnService.IsIdleAndLoaded || TryOnService.HideOtherEquipment != true || TryOnService.Texture == null)
            waiting = true;
        return null;
    }

    private GalleryShot Describe(ActiveMod current)
    {
        var gear     = current.Gear;
        // The options the picture really shows: the preview's temporary setting, with the mod's defaults filled in where the
        // user chose nothing, so it compares like for like with the user's own settings later.
        var options  = ipc.GetEffectiveOptions(current.Collection, gear.Directory)
         ?? ipc.GetCurrentModSettings(current.Collection, gear.Directory, gear.Name)?.Options;
        var mixed    = controller.TurnOffConflictingMods
            ? controller.LeftAloneMods.ToList()
            : controller.FindConflicts(current.Collection, gear).Values.Select(c => c.Name).ToList();

        return new GalleryShot
        {
            Directory   = gear.Directory,
            ModName     = gear.Name,
            Items       = controller.ShownItems.Select(i => new ShotItem { ItemId = i.ItemId, Name = i.Name, Slot = i.Slot }).ToList(),
            TakenUtc    = DateTime.UtcNow,
            ModStampUtc = ModStamp(gear.Directory),
            Options     = PenumbraIpc.OptionsKey(options),
            MixedWith   = mixed,
        };
    }

    private bool NeedsPicture(GalleryShot shot, out string why)
    {
        why = string.Empty;
        if (retakes.Contains(shot.Directory))
        {
            why = "asked for";
            return true;
        }

        var existing = store.Find(shot.Directory, shot.Items.Select(i => i.ItemId));
        if (existing == null)
            why = "new";
        else if (existing.ModStampUtc != shot.ModStampUtc)
            why = "the mod changed";
        else if (existing.Options != shot.Options)
            why = "other options";
        else if (existing.MixedWith.Count > 0 && shot.MixedWith.Count == 0)
            why = "the old one may show other mods";
        return why.Length > 0;
    }

    private void StartSave(GalleryShot shot, string why)
    {
        var tex = TryOnService.Texture;
        if (tex == null || tex->D3D11ShaderResourceView == null || tex->ActualWidth == 0 || tex->ActualHeight == 0)
        {
            handled = false;
            return;
        }

        var width  = (int)tex->ActualWidth;
        var height = (int)tex->ActualHeight;
        var uv1    = new Vector2(width / (float)Math.Max(tex->AllocatedWidth, 1u), height / (float)Math.Max(tex->AllocatedHeight, 1u));
        var path   = store.NewPicturePath(shot.Directory);
        shot.Width  = width;
        shot.Height = height;
        shot.File   = Path.GetFileName(path);

        try
        {
            var wrap = new GameTextureWrap((nint)tex->D3D11ShaderResourceView, (int)tex->AllocatedWidth, (int)tex->AllocatedHeight);
            var args = new TextureModificationArgs
            {
                MakeOpaque = true,
                NewWidth   = width,
                NewHeight  = height,
                Uv0        = Vector2.Zero,
                Uv1        = Vector2.Min(uv1, Vector2.One),
            };

            saving = Plugin.Textures.CreateFromExistingTextureAsync(wrap, args, false, "GearPreviewGallery")
                .ContinueWith(t => Plugin.TextureReadback.SaveToFileAsync(t.Result, JpegContainer, path, JpegProps, false))
                .Unwrap();
            savingShot = new PendingShot(shot, path, controller.PlanVersion);
            Trace.Write($"Gallery: taking a picture of {shot.ModName} ({why}): {string.Join(", ", shot.Items.Select(i => i.Name))}"
              + $"{(shot.MixedWith.Count > 0 ? $" | may show {string.Join(", ", shot.MixedWith)}" : "")}");
            SetStatus("Gallery: saving the picture...", StatusKind.Info);
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning(ex, "Could not copy the Try On picture.");
            SetStatus($"Gallery: couldn't take the picture ({ex.Message}).", StatusKind.Warning);
            lastOutcome = (shot.Directory, controller.PlanVersion, false, ex.Message);
        }
    }

    private void FinishSave()
    {
        var task    = saving!;
        var pending = savingShot!;
        saving     = null;
        savingShot = null;

        if (!task.IsCompletedSuccessfully)
        {
            var message = task.Exception?.GetBaseException().Message ?? "cancelled";
            Plugin.Log.Warning(task.Exception?.GetBaseException(), "Could not save a gallery picture.");
            Trace.Write($"Gallery: saving failed: {message}");
            SetStatus($"Gallery: couldn't save the picture ({message}).", StatusKind.Warning);
            lastOutcome = (pending.Shot.Directory, pending.PlanVersion, false, message);
            TryDelete(pending.Path);
            return;
        }

        // Something else was put on while the picture was being copied: it may show the wrong thing. Take it again later.
        if (controller.PlanVersion != pending.PlanVersion)
        {
            Trace.Write($"Gallery: dropped the picture of {pending.Shot.ModName}, the preview changed while it was saved.");
            TryDelete(pending.Path);
            return;
        }

        store.Add(pending.Shot);
        retakes.Remove(pending.Shot.Directory);
        skipped.Remove(pending.Shot.Directory);
        lastOutcome = (pending.Shot.Directory, pending.PlanVersion, true, "taken");
        SetStatus("Gallery: picture saved.", StatusKind.Good);
        Trace.Write($"Gallery: saved {pending.Shot.File} ({new FileInfo(pending.Path).Length / 1024} KB).");
    }

    /// <summary> Newest write time of the mod's folder and its settings files: changes when the mod is updated or edited. </summary>
    public DateTime ModStamp(string directory)
    {
        // Asked again now and then: the mod folder can be moved in Penumbra's settings.
        if (modRoot == null || DateTime.UtcNow - modRootRead > TimeSpan.FromSeconds(60))
        {
            modRoot     = ipc.GetModDirectory();
            modRootRead = DateTime.UtcNow;
        }

        if (modRoot == null)
            return DateTime.MinValue;

        try
        {
            var folder = new DirectoryInfo(Path.Combine(modRoot, directory));
            if (!folder.Exists)
                return DateTime.MinValue;

            var latest = folder.LastWriteTimeUtc;
            foreach (var file in folder.EnumerateFiles("*.json"))
            {
                if (file.LastWriteTimeUtc > latest)
                    latest = file.LastWriteTimeUtc;
            }

            // Whole seconds: the index file doesn't need to round-trip sub-second precision exactly.
            return new DateTime(latest.Ticks - latest.Ticks % TimeSpan.TicksPerSecond, DateTimeKind.Utc);
        }
        catch
        {
            return DateTime.MinValue;
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch
        {
            // Not there or in use; a stray file does no harm.
        }
    }

    private void SetStatus(string text, StatusKind kind = StatusKind.Info)
    {
        Status     = text;
        StatusKind = kind;
    }

    // ---- Taking pictures of many mods ----

    private readonly Queue<(string Directory, string Name)> scanQueue = new();
    private (string Directory, string Name, DateTime Started, int Frames)? scanCurrent;
    private bool                                                           scanning;
    private int                                                            scanFailsInARow;

    /// <summary> Mods a scan couldn't picture this session, with why; "take missing pictures" leaves them out. </summary>
    private readonly Dictionary<string, string> skipped = new(StringComparer.OrdinalIgnoreCase);

    private readonly List<string> failsInARow = [];

    public string? SkipReason(string directory)
        => skipped.GetValueOrDefault(directory);

    public bool Scanning
        => scanning;

    public bool ScanPaused { get; private set; }

    public int ScanTotal { get; private set; }

    public int ScanDone { get; private set; }

    public int ScanTaken { get; private set; }

    public int ScanFailed { get; private set; }

    public string ScanMessage { get; private set; } = string.Empty;

    public string? ScanCurrentName
        => scanCurrent?.Name;

    /// <summary> Preview each of these mods in turn and take its picture. Hovering in Penumbra is ignored meanwhile. </summary>
    public void StartScan(IReadOnlyList<(string Directory, string Name)> mods)
    {
        if (Scanning || mods.Count == 0)
            return;

        // The controller uses the gallery's settings (default pose, only the mod's gear, only this mod) while this runs;
        // yours are left as they are.
        scanning = true;
        controller.GalleryScanRunning = true;
        controller.UnpinAll();
        controller.ResetView();
        scanQueue.Clear();
        foreach (var mod in mods)
            scanQueue.Enqueue(mod);
        ScanTotal       = mods.Count;
        ScanDone        = ScanTaken = ScanFailed = 0;
        scanFailsInARow = 0;
        failsInARow.Clear();
        ScanPaused      = false;
        ScanMessage     = string.Empty;
        scanCurrent     = null;
        Trace.Write($"Gallery: taking pictures of {mods.Count} mods.");
    }

    public void PauseScan(bool pause)
    {
        if (!Scanning)
            return;

        ScanPaused  = pause;
        ScanMessage = pause ? "Paused." : string.Empty;
        if (!pause)
        {
            scanFailsInARow = 0;
            failsInARow.Clear();
            controller.ResetView();
            // Whatever was being pictured starts over.
            if (scanCurrent is { } c)
                scanCurrent = c with { Started = DateTime.UtcNow, Frames = 0 };
        }
    }

    public void StopScan()
        => EndScan("Stopped.");

    private void EndScan(string message)
    {
        if (!scanning)
            return;

        Trace.Write($"Gallery: done taking pictures ({message} {ScanTaken} taken, {ScanFailed} skipped, {ScanDone} of {ScanTotal}).");
        scanning                      = false;
        scanCurrent                   = null;
        scanQueue.Clear();
        ScanPaused                    = false;
        ScanMessage                   = $"{message} {ScanTaken} pictures taken, {ScanFailed} mods skipped.";
        controller.GalleryScanRunning = false;
        controller.RequestEnd();
    }

    private void UpdateScan()
    {
        if (!Scanning || ScanPaused)
            return;

        if (scanCurrent is not { } current)
        {
            if (!scanQueue.TryDequeue(out var next))
            {
                EndScan("Done.");
                return;
            }

            // Turned the view in the meantime? Face the camera again before the next picture.
            if (controller.ViewTurned)
                controller.ResetView();
            controller.RequestMod(next.Directory, next.Name, PreviewSource.Gallery);
            scanCurrent = (next.Directory, next.Name, DateTime.UtcNow, 0);
            lastOutcome = null;
            return;
        }

        scanCurrent = current with { Frames = current.Frames + 1 };
        if (controller.IsRequestPending || current.Frames < 2)
            return;

        // The request went through: is the controller showing this mod?
        string? failure = null;
        if (!controller.IsShowing(current.Directory) || controller.Current is not { Collection: var c } || c == Guid.Empty)
            failure = "couldn't be previewed";
        else if (lastOutcome is { } outcome && string.Equals(outcome.Directory, current.Directory, StringComparison.OrdinalIgnoreCase)
              && outcome.Version == controller.PlanVersion && saving == null)
            failure = outcome.Ok ? string.Empty : outcome.Note;
        // Give up on time, not frames: the game can run at 1 fps in the background, where 600 frames would be ten minutes.
        // Still wait for a few dozen frames, since dressing the character needs them, however slowly they come.
        else if (current.Frames > 60 && DateTime.UtcNow - current.Started > TimeSpan.FromSeconds(30))
            failure = "timed out";
        else if (UserBlocked && current.Frames > 10)
        {
            // Something the user changed is in the way (the view turned, say): wait for them.
            ScanPaused  = true;
            ScanMessage = $"Paused: {Status["Gallery: ".Length..]}";
            return;
        }

        if (failure == null)
            return;

        ++ScanDone;
        scanCurrent = null;
        if (failure.Length == 0)
        {
            if (lastOutcome is { Note: "taken" })
                ++ScanTaken;
            scanFailsInARow = 0;
            failsInARow.Clear();
            return;
        }

        ++ScanFailed;
        Trace.Write($"Gallery: skipped {current.Name}: {failure}.");
        skipped[current.Directory] = failure;
        failsInARow.Add(current.Directory);
        if (++scanFailsInARow >= 5)
        {
            // So many in a row likely share one cause (the Try On window closed, say), not the mods: they stay missing.
            foreach (var directory in failsInARow)
                skipped.Remove(directory);
            failsInARow.Clear();
            ScanPaused  = true;
            ScanMessage = $"Paused after {scanFailsInARow} mods in a row couldn't be pictured (last: {current.Name}, {failure}). Is the Try On window open?";
        }
    }
}

internal enum StatusKind
{
    Info,
    Good,
    Warning,
}
