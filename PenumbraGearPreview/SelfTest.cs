using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Textures;
using PenumbraGearPreview.Gallery;
using PenumbraGearPreview.Game;
using PenumbraGearPreview.Ipc;
using PenumbraGearPreview.Preview;
using PenumbraGearPreview.Windows;

namespace PenumbraGearPreview;

/// <summary>
/// A scripted check that runs inside the game, for testing without anyone at the keyboard.
/// Put a file named selftest.txt in the plugin's config folder; it is picked up within a second, renamed to selftest.last.txt,
/// and run one line at a time. Results go to trace.log (lines starting with "[test]") and snapshots to snapshots\.
/// </summary>
/// <remarks>
/// Commands:
///   mod NAME-OR-FOLDER           preview a mod, wait until it is dressed, check what the character wears, take a snapshot
///   rapid FRAMES A | B | C       preview mods FRAMES apart without waiting (like fast hovering), then check the last one
///   sweep COUNT [TEXT]           preview COUNT gear mods (names containing TEXT) one after another, checking each
///   find TEXT                    list gear mods whose name contains TEXT
///   pose ID                      switch the pose (0 = idle), check the animation, take a snapshot
///   poses                        list the poses
///   hideother on|off             the "only show the mod's gear" setting
///   conflicts on|off             the "only show this mod" setting
///   snap LABEL / snapfull LABEL  snapshot of the preview window / the whole game screen
///   state                        log the Try On state and the mods turned off / left alone
///   keep / unkeep                keep the current mod on for an outfit / stop keeping every mod
///   foreign on|disable|off NAME  set or remove a temporary setting on a mod the way another plugin would
///   setting NAME                 log a mod's setting as it applies right now
///   wearing                      log your own gear and gear mods that change it
///   wait FRAMES
///   end                          end the preview
/// Settings the script changes are put back when it finishes.
/// </remarks>
internal sealed class SelfTest
{
    private static readonly Guid PngContainer = new("1b7cfaf4-713f-473c-bbcd-6137425faeaf");

    /// <summary> Lock key the self-test uses to act like another plugin's temporary settings (negative: an identification lock). </summary>
    private const int ForeignKey = -4242;

    private readonly PreviewController controller;
    private readonly ModCatalog        catalog;
    private readonly PenumbraIpc       ipc;
    private readonly Configuration     config;
    private readonly string            directory;
    private readonly GalleryCapture    capture;
    private readonly GalleryStore      store;
    private readonly GalleryCatalog    gallery;
    private readonly GalleryWindow     galleryWindow;
    private readonly GlamourerIpc      glamourer;

    /// <summary> The Fitting Room's own "hide other equipment" before the script changed it. </summary>
    private bool? savedGameHideOther;

    private bool? savedDisplayGear;

    /// <summary> Temporary settings the script set "as another plugin", removed when it finishes. </summary>
    private readonly List<(Guid Collection, string Directory, string Name)> foreignSettings = [];

    private readonly Queue<string> lines = new();
    private Func<bool>?            waitUntil;
    private int                    waitFrames;
    private int                    waitLimit;
    private Action?                afterWait;
    private int                    frame;
    private int                    passed, failed;
    private (ushort Pose, bool HideOther, bool Conflicts)? savedSettings;

    private (string Label, SnapTarget Target)? snapRequest;
    private Task?                      snapTask;
    private int                        snapCount;

    public SelfTest(PreviewController controller, ModCatalog catalog, PenumbraIpc ipc, Configuration config, string directory,
        GalleryCapture capture, GalleryStore store, GalleryCatalog gallery, GalleryWindow galleryWindow, GlamourerIpc glamourer)
    {
        this.glamourer  = glamourer;
        this.controller = controller;
        this.catalog    = catalog;
        this.ipc        = ipc;
        this.config     = config;
        this.directory  = directory;
        this.capture    = capture;
        this.store      = store;
        this.gallery    = gallery;
        this.galleryWindow = galleryWindow;
    }

    private bool Running
        => savedSettings != null;

    /// <summary> Framework tick. </summary>
    public void Update()
    {
        ++frame;
        if (!Running)
        {
            if (frame % 30 == 0)
                CheckForScript();
            return;
        }

        try
        {
            Step();
        }
        catch (Exception ex)
        {
            Log($"error: {ex}");
            Finish();
        }
    }

    /// <summary> Draw tick: snapshots are taken from here, where ImGui is ready. </summary>
    public void Draw()
    {
        if (snapRequest is not { } request)
            return;

        snapRequest = null;
        try
        {
            snapTask = TakeSnapshot(request.Label, request.Target);
        }
        catch (Exception ex)
        {
            Log($"snapshot {request.Label} failed: {ex.Message}");
        }
    }

    private void CheckForScript()
    {
        var path = Path.Combine(directory, "selftest.txt");
        if (!File.Exists(path))
            return;

        string[] script;
        try
        {
            script = File.ReadAllLines(path);
            File.Move(path, Path.Combine(directory, "selftest.last.txt"), true);
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning(ex, "Could not read the self-test script.");
            return;
        }

        foreach (var line in script.Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith('#')))
            lines.Enqueue(line);

        savedSettings = (config.PoseTimelineId, config.HideOtherGear, config.TurnOffConflictingMods);
        passed        = failed = 0;
        Log($"start: {lines.Count} commands, logged in: {Plugin.ClientState.IsLoggedIn}");
    }

    private void Step()
    {
        if (waitFrames > 0)
        {
            --waitFrames;
            return;
        }

        if (waitUntil != null)
        {
            if (!waitUntil() && --waitLimit > 0)
                return;

            if (waitLimit <= 0)
                Log("  (gave up waiting)");
            waitUntil = null;
        }

        if (afterWait != null)
        {
            var next = afterWait;
            afterWait = null;
            next();
            return;
        }

        if (!lines.TryDequeue(out var line))
        {
            Finish();
            return;
        }

        Run(line);
    }

    /// <summary> Wait <paramref name="frames"/> frames, then until <paramref name="until"/> holds (at most <paramref name="limit"/> frames), then run <paramref name="then"/>. </summary>
    private void Wait(int frames, Func<bool>? until = null, int limit = 600, Action? then = null)
    {
        waitFrames = Math.Max(frames, 1);
        waitUntil  = until;
        waitLimit  = limit;
        afterWait  = then;
    }

    private void Run(string line)
    {
        var space   = line.IndexOf(' ');
        var command = (space < 0 ? line : line[..space]).ToLowerInvariant();
        var arg     = space < 0 ? string.Empty : line[(space + 1)..].Trim();
        Log($"> {line}");
        switch (command)
        {
            case "mod":
                if (FindMod(arg) is { } mod)
                    Preview(mod, snap: true);
                break;
            case "rapid":
                Rapid(arg);
                break;
            case "sweep":
                Sweep(arg);
                break;
            case "find":
                foreach (var (dir, name) in GearMods(arg).Take(40))
                {
                    var gear = catalog.GetGear(dir, name);
                    Log($"  {name} [{dir}]: {string.Join(", ", gear.Items.GroupBy(i => i.Slot).Select(g => $"{g.Key}={g.First().Name}{(g.Count() > 1 ? $" (+{g.Count() - 1})" : "")}"))}");
                }

                break;
            case "clashes":
            {
                // Gear mods (names containing TEXT) for which an enabled mod would be turned off while previewing.
                var parts  = arg.Split(' ', 2);
                var limit  = int.TryParse(parts[0], out var l) ? l : 200;
                var filter = parts.Length > 1 ? parts[1] : string.Empty;
                if (controller.PreviewCollection is not { } collection)
                {
                    Log("  no collection");
                    break;
                }

                var found = 0;
                foreach (var (dir, name) in GearMods(filter).Take(limit))
                {
                    var clashes = controller.FindConflicts(collection.Id, catalog.GetGear(dir, name));
                    if (clashes.Count == 0)
                        continue;

                    ++found;
                    var gearKeys = catalog.GetGear(dir, name).ItemKeys;
                    Log($"  {name}: would turn off {string.Join(", ", clashes.Select(c => $"{c.Value.Name} [{string.Join("; ", catalog.SharedKeys(c.Key, gearKeys).Take(4))}]"))}");
                }

                Log($"  {found} mods clash with an enabled mod");
                break;
            }
            case "pose":
                if (!ushort.TryParse(arg, out var id))
                {
                    Log("  not a number");
                    break;
                }

                config.PoseTimelineId = id;
                Wait(45, then: () =>
                {
                    Log($"  pose {id} ({Poses.NameOf(id)}): {TryOnService.DescribePose()}");
                    Snap($"pose-{id}");
                });
                break;
            case "keys":
                // ActionTimeline rows whose key contains TEXT, among the first 2000.
                Log($"  {string.Join(", ", Plugin.Data.GetExcelSheet<Lumina.Excel.Sheets.ActionTimeline>().Where(r => r.RowId < 2000)
                    .Select(r => (r.RowId, Key: r.Key.ExtractText())).Where(r => r.Key.Contains(arg, StringComparison.OrdinalIgnoreCase))
                    .Take(60).Select(r => $"{r.RowId}={r.Key}"))}");
                break;
            case "poses":
                Log($"  {string.Join(", ", Poses.All.Select(p => $"{p.TimelineId}={p.Name}"))}");
                break;
            case "hideother":
                config.HideOtherGear = arg is "on" or "true" or "1";
                Wait(5);
                break;
            case "displaygear":
                // Experiment: the agent's DisplayGear flag, which seems to decide whether your own gear is loaded at all.
                if (!TryOnService.SetDisplayGear(arg is "on" or "true" or "1", out var wasShown))
                {
                    Log("  the Try On window is closed");
                    break;
                }

                savedDisplayGear ??= wasShown;
                Wait(20, () => TryOnService.IsSettled, 300, () => Log($"  {TryOnService.DescribeState()}"));
                break;
            case "gamehideother":
                // The Fitting Room's own switch, for testing with your gear shown (turn "hideother" off first).
                if (TryOnService.HideOtherEquipment is not { } before)
                {
                    Log("  the Try On window is closed");
                    break;
                }

                savedGameHideOther ??= before;
                TryOnService.SetHideOtherEquipment(arg is "on" or "true" or "1");
                Wait(10, () => TryOnService.IsSettled, 300, () => Log($"  {TryOnService.DescribeState()}"));
                break;
            case "camera":
            {
                // camera YAW PITCH ZOOM: move the camera like dragging / scrolling in the preview window.
                var v = arg.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(s => float.TryParse(s, out var f) ? f : 0f).ToArray();
                controller.AddCameraInput(v.ElementAtOrDefault(0), v.ElementAtOrDefault(1), v.ElementAtOrDefault(2));
                Wait(10, then: LogCamera);
                break;
            }
            case "resetcamera":
                Log($"  reset: {TryOnService.ResetCamera()}");
                Wait(10, then: LogCamera);
                break;
            case "camstate":
                LogCamera();
                break;
            case "loadbits":
                // loadbits FRAMES: log the model loading bits every frame for a while.
                WatchLoadBits(int.TryParse(arg, out var n) ? n : 60);
                break;
            case "modloadbits":
                // modloadbits NAME: preview a mod and log the loading bits while it is put on.
                if (FindMod(arg) is { } bitsMod)
                {
                    controller.RequestMod(bitsMod.Directory, bitsMod.Name, PreviewSource.Window);
                    WatchLoadBits(60);
                }

                break;
            case "gallery":
                galleryWindow.IsOpen = arg != "close";
                Wait(5);
                break;
            case "galleryview":
            {
                // galleryview SLOT|mods|favorites [SEARCH]: switch the gallery's tab and search.
                var parts = arg.Split(' ', 2);
                GearSlot? slot = Enum.TryParse<GearSlot>(parts[0], true, out var s) ? s : null;
                galleryWindow.SetView(slot, parts.Length > 1 ? parts[1] : string.Empty, parts[0].Equals("favorites", StringComparison.OrdinalIgnoreCase));
                galleryWindow.IsOpen = true;
                Wait(10);
                break;
            }
            case "snapgallery":
                Snap(arg.Length > 0 ? arg : "gallery", SnapTarget.Gallery);
                break;
            case "autocapture":
                config.GalleryAutoCapture = arg is "on" or "true" or "1";
                break;
            case "shoot":
                // shoot NAME: preview a mod and wait until the gallery has its picture (or says why not).
                if (FindMod(arg) is { } shootMod)
                    Shoot(shootMod);
                break;
            case "retake":
                if (FindMod(arg) is { } retakeMod)
                {
                    capture.RequestRetake(retakeMod.Directory);
                    Shoot(retakeMod);
                }

                break;
            case "scan":
            {
                // scan COUNT [TEXT]: take pictures of COUNT gear mods (names containing TEXT) that have none yet.
                var parts  = arg.Split(' ', 2);
                var count  = int.TryParse(parts[0], out var c) ? c : 5;
                var filter = parts.Length > 1 ? parts[1] : string.Empty;
                var list   = GearMods(filter).Where(m => store.ShotsFor(m.Directory).Count == 0 && catalog.GetGear(m.Directory, m.Name).HasGear)
                    .Take(count).ToList();
                Log($"  scanning {list.Count}: {string.Join(", ", list.Select(m => m.Name))}");
                capture.StartScan(list);
                Wait(10, () => !capture.Scanning || capture.ScanPaused, 60 * 60 * 10,
                    () => Log($"  scan: {capture.ScanMessage} done {capture.ScanDone}/{capture.ScanTotal}, taken {capture.ScanTaken}, skipped {capture.ScanFailed}"));
                break;
            }
            case "stopscan":
                capture.StopScan();
                break;
            case "keepsettings":
                // Keep the pose / hide other / conflict settings as they are now when the script ends, and save them.
                savedSettings = (config.PoseTimelineId, config.HideOtherGear, config.TurnOffConflictingMods);
                config.Save();
                Log($"  kept and saved: pose {config.PoseTimelineId}, only the mod's gear {config.HideOtherGear}, only this mod {config.TurnOffConflictingMods}");
                break;
            case "saveconfig":
                // Save the settings now (as any settings change would) and show what is saved next to what is in use.
                config.Save();
                Log($"  saved: pose {config.PoseTimelineId}, only the mod's gear {config.HideOtherGear}, only this mod {config.TurnOffConflictingMods}"
                  + $" | in use: pose {controller.Pose}, only the mod's gear {controller.HideOtherGear}, only this mod {controller.TurnOffConflictingMods}"
                  + $" | scan {controller.GalleryScanRunning}");
                break;
            case "wearcheck":
            {
                // The Equip calls reach Glamourer and Penumbra with the right types, without changing anything:
                // aimed at an object and a mod that don't exist.
                Log($"  glamourer offers SetItem: {glamourer.Available}");
                Log($"  glamourer, missing object: {glamourer.SetItem(9999, GearSlot.Body, 1) ?? "worked (unexpected)"}");
                var own = ipc.GetCollectionForObject(0);
                Log($"  penumbra turn-on, missing mod: {(own is { } c ? ipc.SetModEnabled(c.Id, "__gear_preview_missing__", "__gear_preview_missing__", true).ToString() : "no collection")}");
                break;
            }
            case "perf":
            {
                // perf: time the heavy work (reading every mod's items, the gallery's cards, settings, file checks). Changes nothing
                // but caches, which rebuild by themselves.
                var sw = System.Diagnostics.Stopwatch.StartNew();
                double Lap() { var ms = sw.Elapsed.TotalMilliseconds; sw.Restart(); return ms; }
                catalog.Invalidate();
                catalog.Refresh(false);
                var tList = Lap();
                var all = catalog.AllGear();
                var tGear = Lap();
                var index = catalog.ModsByItemKey();
                var tIndex = Lap();
                var tContent = catalog.TimeContentCheck();
                Lap();
                foreach (var g in all.Take(30))
                    catalog.GetGear(g.Directory, g.Name);
                var tOne = Lap() / Math.Max(1, Math.Min(30, all.Count));
                var clash = catalog.ModsChangingAny(catalog.Mods.Select(m => m.Directory), all.FirstOrDefault()?.ItemKeys ?? []);
                var tClash = Lap();
                gallery.Refresh(forceSettings: true);
                var tCards = Lap();
                var cards = gallery.ModCards.Concat(gallery.SlotCards.Values.SelectMany(l => l)).ToList();
                foreach (var card in cards)
                    gallery.StandingOf(card);
                var tStand = Lap();
                var own = ipc.GetCollectionForObject(0);
                var userSettings = own is { } c ? ipc.GetUserModSettings(c.Id) : null;
                var tSettings = Lap();
                foreach (var card in gallery.ModCards.Take(20))
                    capture.ModStamp(card.Directory);
                var tStamp = Lap() / Math.Max(1, Math.Min(20, gallery.ModCards.Count));
                Log($"  {catalog.Mods.Count} mods, {all.Count} gear mods, {index.Count} item keys, {cards.Count} cards, {userSettings?.Count ?? 0} settings");
                Log($"  ms: mod list {tList:0.0} | all gear {tGear:0.0} | item index {tIndex:0.0} | content check {tContent:0.0} | one mod {tOne:0.00}"
                  + $" | clashes {tClash:0.0} ({clash.Count}) | gallery cards {tCards:0.0} | standings {tStand:0.0} | user settings {tSettings:0.0}"
                  + $" | file check per mod {tStamp:0.00}");
                break;
            }
            case "startest":
            {
                // startest TEXT: star the first starMod whose name contains TEXT and one of its pieces, check that they're in the
                // favorites and saved, then put both back as they were. PASS/FAIL.
                gallery.Refresh();
                var starMod = gallery.ModCards.FirstOrDefault(c => c.ModName.Contains(arg, StringComparison.OrdinalIgnoreCase));
                if (starMod == null)
                {
                    Log("  no such starMod");
                    break;
                }

                var piece = gallery.SlotCards.Values.SelectMany(l => l).First(c => c.Directory == starMod.Directory);
                var starBefore = (Mod: starMod.Starred, Piece: piece.Starred, Count: gallery.FavoriteCards.Count);
                gallery.SetStarred(starMod, true);
                gallery.SetStarred(piece, true);
                var listed = gallery.FavoriteCards.Contains(starMod) && gallery.FavoriteCards.Contains(piece);
                var saved  = config.GalleryFavorites.Contains(starMod.StarKey) && config.GalleryFavorites.Contains(piece.StarKey);
                // Rebuild every card (as after Penumbra reloads its mods) and check the new cards kept their stars.
                catalog.Invalidate();
                gallery.Refresh();
                var rebuilt = gallery.CardFor(starMod.Directory, null) is { } newMod && !ReferenceEquals(newMod, starMod)
                 && gallery.CardFor(piece.Directory, piece.Slot) is { } newPiece;
                if (rebuilt)
                {
                    starMod = gallery.CardFor(starMod.Directory, null)!;
                    piece   = gallery.CardFor(piece.Directory, piece.Slot)!;
                }

                var kept   = rebuilt && starMod.Starred && piece.Starred && gallery.FavoriteCards.Contains(starMod) && gallery.FavoriteCards.Contains(piece);
                gallery.SetStarred(starMod, false);
                gallery.SetStarred(piece, false);
                var gone   = !starMod.Starred && !gallery.FavoriteCards.Contains(starMod) && !config.GalleryFavorites.Contains(piece.StarKey);
                gallery.SetStarred(starMod, starBefore.Mod);
                gallery.SetStarred(piece, starBefore.Piece);
                var ok = listed && saved && kept && gone && gallery.FavoriteCards.Count == starBefore.Count;
                Log($"  {(ok ? "PASS" : "FAIL")}: {starMod.ModName} + {piece.Slot} piece ({piece.Main.Name}) | listed {listed} | saved {saved} | kept after refresh {kept}"
                  + $" | removed {gone} | favorites {starBefore.Count} -> {gallery.FavoriteCards.Count} (put back)");
                if (ok) ++passed; else ++failed;
                break;
            }
            case "wearitems":
            {
                // wearitems TEXT: what Equip would put on for the first mod whose name contains TEXT (whole-mod card and slot cards). Changes nothing.
                gallery.Refresh();
                var cards = gallery.ModCards.Concat(gallery.SlotCards.Values.SelectMany(l => l))
                    .Where(c => c.ModName.Contains(arg, StringComparison.OrdinalIgnoreCase)).ToList();
                if (cards.Count == 0)
                {
                    Log("  no such mod");
                    break;
                }

                foreach (var card in cards.Where(c => c.Directory == cards[0].Directory))
                    Log($"  {card.Slot?.ToString() ?? "whole mod"}: {string.Join(", ", GalleryWear.ItemsOf(card).Select(i => $"{i.Slot}={i.Name} ({i.ItemId})"))}");
                break;
            }
            case "viewpose":
                Log($"  view: {TryOnService.ViewPose?.ToString() ?? "closed"} | turned: {controller.ViewTurned}");
                break;
            case "rawcamera":
            {
                // rawcamera YAW PITCH ZOOM: turn/zoom the Try On view directly, as the game's own window would (not via the preview window).
                var parts = arg.Split(' ');
                float Part(int i) => parts.Length > i && float.TryParse(parts[i], System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : 0;
                if (Part(0) != 0 || Part(1) != 0)
                    TryOnService.RotateCamera(Part(0), Part(1));
                if (Part(2) != 0)
                    TryOnService.ZoomCamera(Part(2));
                Wait(10, then: () => Log($"  view: {TryOnService.ViewPose?.ToString() ?? "closed"} | turned: {controller.ViewTurned}"));
                break;
            }
            case "resetview":
                controller.ResetView();
                Wait(5);
                break;
            case "waitcapture":
            {
                // waitcapture: wait until the gallery has dealt with what is shown now, and log what it says.
                var countBefore = store.Count;
                Wait(5, () => capture.Settled, 1800, () => Log($"  {capture.Status} | pictures {countBefore} -> {store.Count} | view turned: {controller.ViewTurned}"));
                break;
            }
            case "galleryinfo":
            {
                gallery.Refresh(forceSettings: true);
                Log($"  {gallery.ModCards.Count} gear mods, {store.Count} pictures of {store.ModCount} mods, collection {gallery.CollectionName}");
                Log($"  slots: {string.Join(", ", gallery.SlotCards.Select(kv => $"{kv.Key}={kv.Value.Count}"))}");
                var favorites = $"{gallery.FavoriteCards.Count} starred here | {gallery.SlotCards.Values.Sum(l => l.Count(c => c.GlamourerFavorite))} pieces"
                  + $" with a Glamourer star | sizes: {config.GalleryCardWidth:0} default"
                  + string.Concat(config.GalleryCardWidths.Select(kv => $", {kv.Key} {kv.Value:0}"));
                var standings = gallery.ModCards.Select(card => (card, standing: gallery.StandingOf(card))).ToList();
                Log($"  favorites: {favorites} | on: {standings.Count(x => x.standing.Enabled)} | overridden: {standings.Count(x => x.standing.OverriddenBy.Count > 0)}"
                  + $" | ties: {standings.Count(x => x.standing.Ties.Count > 0)}");
                foreach (var (card, standing) in standings.Where(x => x.standing.Enabled && x.standing.OverriddenBy.Count > 0).Take(6))
                    Log($"    {card.ModName} (priority {standing.Priority}) overridden by {string.Join(", ", standing.OverriddenBy.Select(o => $"{o.Name} ({o.Priority})"))}");
                var outdated = gallery.ModCards.Where(card => card.Shot != null)
                    .Select(card => gallery.OutdatedReason(card, gallery.StandingOf(card), checkNow: true) ?? "up to date")
                    .GroupBy(reason => reason).Select(g => $"{g.Count()} {g.Key}");
                Log($"  pictures: {string.Join(" | ", outdated)}");
                break;
            }
            case "shotinfo":
                // shotinfo NAME: the options saved with the mod's pictures, next to the user's own settings for it.
                if (FindMod(arg) is { } infoMod)
                {
                    gallery.Refresh(forceSettings: true);
                    var card = gallery.ModCards.FirstOrDefault(c => string.Equals(c.Directory, infoMod.Directory, StringComparison.OrdinalIgnoreCase));
                    if (card != null)
                    {
                        var standing = gallery.StandingOf(card);
                        Log($"  own settings: {standing.HasSettings}, options \"{standing.Options}\" | outdated: {gallery.OutdatedReason(card, standing, checkNow: true) ?? "no"}");
                    }

                    foreach (var shot in store.ShotsFor(infoMod.Directory))
                        Log($"  picture {shot.File}: options \"{shot.Options}\"");
                }

                break;
            case "gearstable":
            {
                // The gear list must stay the same object while nothing changes (the gallery rebuilds its cards when it doesn't).
                var gearBefore = catalog.AllGear();
                var since      = DateTime.UtcNow;
                Wait(1, () =>
                    {
                        catalog.AllGear();
                        return DateTime.UtcNow - since > TimeSpan.FromSeconds(12);
                    }, 1_000_000,
                    () => Log($"  gear list kept over 12 s: {ReferenceEquals(gearBefore, catalog.AllGear())} ({gearBefore.Count} mods)"));
                break;
            }
            case "scanstart":
            {
                // scanstart COUNT [TEXT]: like scan, but carry on with the script while it runs (see waitscan).
                var parts = arg.Split(' ', 2);
                var count = int.TryParse(parts[0], out var c) ? c : 5;
                var list  = GearMods(parts.Length > 1 ? parts[1] : string.Empty)
                    .Where(m => store.ShotsFor(m.Directory).Count == 0 && catalog.GetGear(m.Directory, m.Name).HasGear).Take(count).ToList();
                Log($"  scanning {list.Count}: {string.Join(", ", list.Select(m => m.Name))}");
                capture.StartScan(list);
                break;
            }
            case "waitscan":
                Wait(10, () => !capture.Scanning || capture.ScanPaused, 60 * 60 * 10,
                    () => Log($"  scan: {capture.ScanMessage} done {capture.ScanDone}/{capture.ScanTotal}, taken {capture.ScanTaken}, skipped {capture.ScanFailed}"));
                break;
            case "conflicts":
                config.TurnOffConflictingMods = arg is "on" or "true" or "1";
                controller.RequestConflictUpdate();
                Wait(5);
                break;
            case "snap":
                Snap(arg.Length > 0 ? arg : "snap");
                break;
            case "snapfull":
                Snap(arg.Length > 0 ? arg : "full", SnapTarget.Screen);
                break;
            case "state":
                Log($"  {TryOnService.DescribeState()} | pose: {TryOnService.DescribePose()}");
                LogConflicts();
                break;
            case "keep":
                controller.Pin();
                Wait(10, then: LogConflicts);
                break;
            case "unkeep":
                controller.UnpinAll();
                Wait(10, () => !controller.IsDressing, 900, LogConflicts);
                break;
            case "foreign":
                Foreign(arg);
                break;
            case "setting":
                if (FindMod(arg) is { } settingMod)
                    LogSetting(settingMod);
                break;
            case "wearing":
                Wearing();
                break;
            case "wait":
                Wait(int.TryParse(arg, out var frames) ? frames : 60);
                break;
            case "end":
                controller.RequestEnd();
                Wait(30, then: () => Log($"  after end: {TryOnService.DescribeState()}"));
                break;
            default:
                Log("  unknown command");
                break;
        }
    }

    private (string Directory, string Name)? FindMod(string text)
    {
        var mods = catalog.Mods;
        var hit  = mods.FirstOrDefault(m => string.Equals(m.Directory, text, StringComparison.OrdinalIgnoreCase));
        if (hit.Directory == null)
            hit = mods.FirstOrDefault(m => string.Equals(m.Name, text, StringComparison.OrdinalIgnoreCase));
        if (hit.Directory == null)
            hit = mods.FirstOrDefault(m => m.Name.Contains(text, StringComparison.OrdinalIgnoreCase));
        if (hit.Directory != null)
            return hit;

        Log($"  no mod matches \"{text}\"");
        return null;
    }

    /// <summary> Mods that change at least one equipment item (a quick check: Penumbra's item type, no details read). </summary>
    private IEnumerable<(string Directory, string Name)> GearMods(string filter)
        => catalog.Mods.Where(m => (filter.Length == 0 || m.Name.Contains(filter, StringComparison.OrdinalIgnoreCase))
         && catalog.ChangesEquipment(m.Directory));

    /// <summary> Preview one mod, wait for it to be dressed, check it and optionally snapshot it. </summary>
    private void Preview((string Directory, string Name) mod, bool snap, Action? then = null)
    {
        if (!catalog.GetGear(mod.Directory, mod.Name).HasGear)
        {
            Log($"  skipped {mod.Name}: nothing to try on");
            then?.Invoke();
            return;
        }

        var start = frame;
        controller.RequestMod(mod.Directory, mod.Name, PreviewSource.Window);
        // The models load a few frames after the last slot is put on; give them a moment before looking.
        Wait(5, () => !controller.IsDressing, 900, () => Wait(20, then: () =>
        {
            Check(mod.Name, frame - start);
            if (snap)
                Snap(Safe(mod.Name), then: then);
            else
                then?.Invoke();
        }));
    }

    private void Check(string name, int frames)
    {
        var problem = controller.CheckWorn();
        if (problem == null)
            ++passed;
        else
            ++failed;

        var turnedOff = controller.TurnedOffMods.ToList();
        Log($"  {(problem == null ? "PASS" : "FAIL")} {name} after {frames} frames{(problem != null ? $": {problem}" : "")}"
          + $"{(turnedOff.Count > 0 ? $" | turned off: {string.Join(", ", turnedOff)}" : "")}"
          + $"{(controller.LeftAloneMods.Count > 0 ? $" | left alone: {string.Join(", ", controller.LeftAloneMods)}" : "")}");
        Log($"    shown: {string.Join(", ", controller.ShownItems.Select(i => $"{i.Slot}={i.Name} ({i.ItemId})"))}");
        Log($"    {TryOnService.DescribeState()}");
    }

    private void Shoot((string Directory, string Name) mod)
    {
        if (!config.GalleryAutoCapture && !capture.Scanning)
        {
            // No picture would come: don't wait half an hour for one at 1 fps.
            Log($"  FAIL {mod.Name}: auto-capture is off, so no picture is taken (turn it on first)");
            ++failed;
            return;
        }

        var before = store.Count;
        var start  = frame;
        controller.RequestMod(mod.Directory, mod.Name, PreviewSource.Window);
        Wait(10, () => capture.Settled, 1800, () =>
        {
            var shot = store.ShotsFor(mod.Directory).MaxBy(s => s.TakenUtc);
            Log($"  {mod.Name} after {frame - start} frames: {capture.Status} | pictures {before} -> {store.Count}"
              + (shot != null ? $" | {shot.File} {shot.Width}x{shot.Height}, items {string.Join(", ", shot.Items.Select(i => i.Name))}" : ""));
        });
    }

    private void WatchLoadBits(int count)
    {
        var last = string.Empty;
        var seen = 0;
        Wait(1, () =>
        {
            var bits = TryOnService.ModelLoadBits is { } b
                ? $"models={b.Models:X} files={b.Files:X} settled={TryOnService.IsSettled} dressing={controller.IsDressing}"
                : "none";
            if (bits != last)
                Log($"  frame {seen}: {bits}");
            last = bits;
            return ++seen >= count;
        }, count + 5);
    }

    private void LogCamera()
        => Log($"  camera: {(TryOnService.CameraState is { } c ? $"pos {c.Position} lookAt {c.LookAt}" : "none")} | texture {TryOnService.DescribeTexture()}"
          + $" | load bits {(TryOnService.ModelLoadBits is { } b ? $"{b.Models:X}/{b.Files:X}" : "none")}");

    private void LogConflicts()
        => Log($"  turned off: [{string.Join(", ", controller.TurnedOffMods)}] left alone: [{string.Join(", ", controller.LeftAloneMods)}]"
          + $" kept: [{string.Join(", ", controller.Pinned.Select(p => p.Gear.Name))}]");

    /// <summary> Log a mod's setting as it applies right now (temporary settings included). </summary>
    private void LogSetting((string Directory, string Name) mod)
    {
        if (controller.PreviewCollection is not { } collection || ipc.GetAllModSettings(collection.Id) is not { } settings)
        {
            Log("  no collection");
            return;
        }

        Log(settings.TryGetValue(mod.Directory, out var s)
            ? $"  setting {mod.Name}: enabled={s.Enabled} priority={s.Priority} temporary={s.Temporary}"
            : $"  setting {mod.Name}: none");
    }

    /// <summary> foreign on|disable|off NAME: set or remove a temporary setting the way another plugin (Glamourer, say) would. </summary>
    private void Foreign(string arg)
    {
        var parts = arg.Split(' ', 2);
        if (parts.Length < 2 || parts[0] is not ("on" or "disable" or "off"))
        {
            Log("  usage: foreign on|disable|off NAME");
            return;
        }

        if (FindMod(parts[1]) is not { } mod)
            return;
        if (controller.PreviewCollection is not { } collection || ipc.GetAllModSettings(collection.Id) is not { } settings)
        {
            Log("  no collection");
            return;
        }

        if (parts[0] == "off")
        {
            Log($"  removed: {ipc.RemoveTemporaryModSettings(collection.Id, mod.Directory, mod.Name, ForeignKey)}");
            foreignSettings.RemoveAll(f => f.Directory == mod.Directory);
        }
        else
        {
            var priority = settings.TryGetValue(mod.Directory, out var s) ? s.Priority : 0;
            var ec = ipc.SetTemporaryModSettingsAs(collection.Id, mod.Directory, mod.Name, parts[0] == "on", priority,
                "Gear Preview self-test (acting as another plugin)", ForeignKey);
            Log($"  set {(parts[0] == "on" ? "on" : "off")} as another plugin: {ec}");
            if (!foreignSettings.Any(f => f.Directory == mod.Directory))
                foreignSettings.Add((collection.Id, mod.Directory, mod.Name));
        }

        LogSetting(mod);
    }

    /// <summary> Log your own gear and gear mods that change it (to test previews of what you are wearing). </summary>
    private void Wearing()
    {
        var own   = TryOnService.OwnGearItemIds();
        var items = Plugin.Data.GetExcelSheet<Lumina.Excel.Sheets.Item>();
        Log($"  own gear: {string.Join(", ", own.Select(id => $"{id}={(items.GetRowOrDefault(id) is { } row ? row.Name.ExtractText() : "?")}"))}");
        var found = 0;
        foreach (var (dir, name) in GearMods(string.Empty))
        {
            var hits = catalog.GetGear(dir, name).Items.Where(i => own.Contains(i.ItemId)).ToList();
            if (hits.Count == 0)
                continue;

            Log($"  {name} [{dir}] changes {string.Join(", ", hits.Select(i => $"{i.Slot}={i.Name} ({i.ItemId})"))}");
            if (++found >= 15)
                break;
        }
    }

    private void Rapid(string arg)
    {
        var parts = arg.Split(' ', 2);
        if (parts.Length < 2 || !int.TryParse(parts[0], out var gap))
        {
            Log("  usage: rapid FRAMES A | B | C");
            return;
        }

        var mods = parts[1].Split('|', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(FindMod).Where(m => m != null).Select(m => m!.Value).ToList();
        if (mods.Count == 0)
            return;

        void Next(int index)
        {
            if (index == mods.Count - 1)
            {
                Preview(mods[index], snap: true);
                return;
            }

            controller.RequestMod(mods[index].Item1, mods[index].Item2, PreviewSource.Window);
            Wait(gap, then: () => Next(index + 1));
        }

        Next(0);
    }

    private void Sweep(string arg)
    {
        var parts  = arg.Split(' ', 2);
        var count  = int.TryParse(parts[0], out var c) ? c : 10;
        var filter = parts.Length > 1 ? parts[1] : string.Empty;
        var all    = GearMods(filter).ToList();
        if (all.Count == 0)
        {
            Log("  no gear mods match");
            return;
        }

        // Spread the picks over the whole list.
        var step  = Math.Max(1, all.Count / count);
        var picks = all.Where((_, i) => i % step == 0).Take(count).ToList();
        Log($"  {all.Count} gear mods match, previewing {picks.Count}");

        void Next(int index)
        {
            if (index < picks.Count)
                Preview(picks[index], snap: index % 5 == 0, () => Next(index + 1));
        }

        Next(0);
    }

    private void Snap(string label, SnapTarget target = SnapTarget.Preview, Action? then = null)
    {
        snapRequest = (label, target);
        // Wait for the snapshot to be written before going on, so it shows this moment.
        snapTask = null;
        Wait(3, () => snapTask is { IsCompleted: true }, 180, then);
    }

    private enum SnapTarget
    {
        Preview,
        Gallery,
        Screen,
    }

    private Task TakeSnapshot(string label, SnapTarget target)
    {
        var viewport = ImGui.GetMainViewport();
        var (pos, size) = target switch
        {
            SnapTarget.Screen  => (viewport.Pos, viewport.Size),
            SnapTarget.Gallery => GalleryWindow.LastWindowRect,
            _                  => PreviewWindow.LastWindowRect,
        };
        if (size.X < 1 || size.Y < 1)
            (pos, size) = (viewport.Pos, viewport.Size);

        var uv0 = Vector2.Clamp((pos - viewport.Pos) / viewport.Size, Vector2.Zero, Vector2.One);
        var uv1 = Vector2.Clamp((pos + size - viewport.Pos) / viewport.Size, Vector2.Zero, Vector2.One);
        var args = new ImGuiViewportTextureArgs
        {
            ViewportId            = viewport.ID,
            AutoUpdate            = false,
            TakeBeforeImGuiRender = false,
            KeepTransparency      = false,
            Uv0                   = uv0,
            Uv1                   = uv1,
        };

        var folder = Path.Combine(directory, "snapshots");
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, $"{++snapCount:D3}-{label}.png");
        return Plugin.Textures.CreateFromImGuiViewportAsync(args, "GearPreviewSelfTest")
            .ContinueWith(t => Plugin.TextureReadback.SaveToFileAsync(t.Result, PngContainer, path, null, false))
            .Unwrap()
            .ContinueWith(t => Log(t.IsCompletedSuccessfully ? $"  snapshot {path}" : $"  snapshot {label} failed: {t.Exception?.GetBaseException().Message}"));
    }

    private static string Safe(string name)
        => new(name.Select(ch => char.IsLetterOrDigit(ch) || ch is '-' or '_' ? ch : '_').Take(48).ToArray());

    private void Finish()
    {
        Log($"done: {passed} passed, {failed} failed");
        foreach (var (collection, dir, name) in foreignSettings)
            Log($"  removed the setting made as another plugin on {name}: {ipc.RemoveTemporaryModSettings(collection, dir, name, ForeignKey)}");
        foreignSettings.Clear();

        if (savedDisplayGear is { } displayGear)
        {
            TryOnService.SetDisplayGear(displayGear, out _);
            savedDisplayGear = null;
        }

        if (savedGameHideOther is { } gameHideOther)
        {
            TryOnService.SetHideOtherEquipment(gameHideOther);
            savedGameHideOther = null;
        }

        if (savedSettings is { } saved)
        {
            config.PoseTimelineId = saved.Pose;
            config.HideOtherGear  = saved.HideOther;
            if (config.TurnOffConflictingMods != saved.Conflicts)
            {
                config.TurnOffConflictingMods = saved.Conflicts;
                controller.RequestConflictUpdate();
            }
        }

        savedSettings = null;
        lines.Clear();
        waitUntil  = null;
        waitFrames = 0;
        afterWait  = null;
    }

    private static void Log(string message)
        => Trace.Write($"[test] {message}");
}
