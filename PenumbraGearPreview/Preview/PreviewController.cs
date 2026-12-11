using System;
using System.Collections.Generic;
using System.Linq;
using Penumbra.Api.Enums;
using PenumbraGearPreview.Game;
using PenumbraGearPreview.Ipc;

namespace PenumbraGearPreview.Preview;

internal enum PreviewSource
{
    Hover,
    Selection,
    ChangedItem,
    Window,
    Gallery,
}

/// <summary> A mod whose temporary settings are on, and where. </summary>
internal sealed class ActiveMod
{
    public required ModGear Gear           { get; init; }
    public required Guid    Collection     { get; init; }
    public required string  CollectionName { get; init; }
    public          int     Priority       { get; set; }
}

/// <summary>
/// Turns previewed mods on temporarily (Penumbra temporary settings, never saved) and dresses the game's
/// Try On character in their gear. All game and Penumbra calls happen in <see cref="Update"/>, on the framework thread.
/// </summary>
/// <remarks>
/// Every preview starts from a fresh outfit: whatever earlier previews put on is cleared, then every slot of the
/// hovered mod (plus mods the user chose to keep on) is tried on. The Try On window is checked on the next frames and
/// slots that didn't take are tried again, with another item for that slot if the game keeps refusing one.
/// </remarks>
internal sealed class PreviewController : IDisposable
{
    /// <summary> Frames to wait before trying a slot that didn't take again. </summary>
    private const int RetryFrames = 15;

    /// <summary> Times one item is tried on before the next item for that slot is used. </summary>
    private const int TriesPerItem = 2;

    /// <summary> Give up on a plan after this many frames. </summary>
    private const int PlanTimeoutFrames = 900;

    /// <summary> Frames the Try On window has to stay settled before what it shows is checked. </summary>
    private const int SettleFrames = 2;

    private readonly PenumbraIpc     ipc;
    private readonly ModCatalog      catalog;
    private readonly Configuration   config;
    private readonly TryOnChatFilter chatFilter = new();

    private Request? pending;
    private bool     endRequested;
    private bool     replanRequested;
    private int      priorityBump;
    private bool     tryOnWasOpen;
    private DateTime tryOnClosedSince   = DateTime.MaxValue;
    private DateTime ignoreTryOnClosing = DateTime.MinValue;
    private ushort   appliedPose;
    private bool?    savedHideOther;

    private TryOnPlan? planField;

    /// <summary> What the character is being dressed in; every new plan (or none) bumps <see cref="PlanVersion"/>. </summary>
    private TryOnPlan? plan
    {
        get => planField;
        set
        {
            planField = value;
            ++PlanVersion;
        }
    }

    private List<PreviewItem> shownItems = [];

    /// <summary> Items Gear Preview has put on in the Try On window this session, to spot ones a reset missed. </summary>
    private readonly HashSet<uint> triedByUs = [];

    /// <summary> Item the user picked per slot, per mod directory, so switching back keeps their choice. </summary>
    private readonly Dictionary<string, Dictionary<GearSlot, uint>> picks = new(StringComparer.OrdinalIgnoreCase);

    private sealed record Request(string Directory, string Name, uint? ItemId, PreviewSource Source, bool Force);

    public PreviewController(PenumbraIpc ipc, ModCatalog catalog, Configuration config)
    {
        this.ipc     = ipc;
        this.catalog = catalog;
        this.config  = config;
        ipc.PenumbraDisposed += OnPenumbraDisposed;
    }

    /// <summary> The mod being previewed. </summary>
    public ActiveMod? Current { get; private set; }

    /// <summary> A single item being tried on that belongs to no known mod (from Penumbra's Changed Items tab). </summary>
    public PreviewItem? LoneItem { get; private set; }

    /// <summary> Mods kept on (pinned) to build an outfit. Off unless the user asks for it. </summary>
    public List<ActiveMod> Pinned { get; } = [];

    /// <summary> Items the Try On window is confirmed to show right now. </summary>
    public IReadOnlyList<PreviewItem> ShownItems
        => shownItems;

    /// <summary> True while items are still being put on. </summary>
    public bool IsDressing
        => plan is { Phase: not PlanPhase.Done };

    /// <summary> A short message about what happened last, for the window. </summary>
    public string Status { get; private set; } = string.Empty;

    public bool StatusIsError { get; private set; }

    public bool IsActive
        => Current != null || Pinned.Count > 0 || LoneItem != null;

    /// <summary> Ask to preview a mod. Safe to call from the UI. </summary>
    public void RequestMod(string directory, string name, PreviewSource source)
    {
        if (!IsBlocked(source))
            pending = new Request(directory, name, null, source, false);
    }

    /// <summary> Ask to preview a mod with one specific item for its slot (or just an item, if directory is empty). </summary>
    public void RequestItem(string directory, string name, uint itemId, PreviewSource source)
    {
        if (!IsBlocked(source))
            pending = new Request(directory, name, itemId, source, false);
    }

    /// <summary>
    /// While the gallery takes pictures of many mods, hovering in Penumbra doesn't start previews, and previews use the
    /// gallery's settings (<see cref="Pose"/>, <see cref="HideOtherGear"/>, <see cref="TurnOffConflictingMods"/>) instead of
    /// the user's, which are left untouched.
    /// </summary>
    public bool GalleryScanRunning
    {
        get => galleryScanRunning;
        set
        {
            if (galleryScanRunning == value)
                return;

            galleryScanRunning = value;
            if (!config.TurnOffConflictingMods)
                RequestConflictUpdate();
        }
    }

    private bool galleryScanRunning;

    /// <summary> The pose previews use: the user's choice, or the default idle while the gallery takes pictures. </summary>
    public ushort Pose
        => galleryScanRunning ? (ushort)0 : config.PoseTimelineId;

    /// <summary> Whether previews hide gear the mod doesn't change: the user's choice, or always while the gallery takes pictures. </summary>
    public bool HideOtherGear
        => galleryScanRunning || config.HideOtherGear;

    /// <summary> Whether other mods changing the same gear are turned off: the user's choice, or always while the gallery takes pictures. </summary>
    public bool TurnOffConflictingMods
        => galleryScanRunning || config.TurnOffConflictingMods;

    private bool IsBlocked(PreviewSource source)
        => GalleryScanRunning && source is PreviewSource.Hover or PreviewSource.Selection or PreviewSource.ChangedItem;

    /// <summary> A preview request is waiting for the next framework tick. </summary>
    public bool IsRequestPending
        => pending != null;

    /// <summary> Bumped every time the character starts being dressed for something new, or the preview ends. </summary>
    public int PlanVersion { get; private set; }

    /// <summary> The character has been dressed and every slot of the plan took. </summary>
    public bool AllPutOn
        => plan is { Phase: PlanPhase.Done } p && p.Slots.Count > 0 && p.Slots.All(s => s.Confirmed);

    /// <summary> Dressing finished but some slot couldn't be put on. </summary>
    public bool SomeFailed
        => plan is { Phase: PlanPhase.Done } p && p.Slots.Any(s => !s.Confirmed);

    /// <summary>
    /// The Try On view is turned or zoomed away from where the window starts it: from the preview window or from the
    /// game's own window, as the game's state shows it.
    /// </summary>
    public bool ViewTurned { get; private set; }

    private bool resetViewRequested;
    private bool tryOnOpenLastTick;

    // The zoom (projection scale) the window starts at, learnt a few ticks after it opens or the view is reset;
    // null until then, and while it's null only turning is noticed.
    private float? homeZoom;
    private int    homeZoomTicks;
    private const int HomeZoomDelay = 5;

    /// <summary> Turn the Try On character back to face the camera, at the window's starting zoom. </summary>
    public void ResetView()
        => resetViewRequested = true;

    /// <summary> Preview a mod that changes no gear, by reloading the whole Try On character. </summary>
    public void RequestForced(string directory, string name)
        => pending = new Request(directory, name, null, PreviewSource.Window, true);

    /// <summary> End every preview and turn all previewed mods back off. </summary>
    public void RequestEnd()
        => endRequested = true;

    /// <summary> Dress the Try On character again from scratch and reload every slot. </summary>
    public void RequestRefresh()
        => replanRequested = true;

    /// <summary> The "only show this mod" setting changed: turn other mods off or back on, then dress again. </summary>
    public void RequestConflictUpdate()
    {
        conflictsChanged = true;
        replanRequested  = true;
    }

    private bool conflictsChanged;

    /// <summary> True if this mod is what we are showing right now. </summary>
    public bool IsShowing(string directory)
        => Current != null && string.Equals(Current.Gear.Directory, directory, StringComparison.OrdinalIgnoreCase);

    /// <summary> Keep the current mod on while other mods are previewed (outfit building). </summary>
    public void Pin()
    {
        if (Current == null || Current.Collection == Guid.Empty || IsPinned(Current.Gear.Directory))
            return;

        Pinned.Add(Current);
        Trace.Write($"Kept on for the outfit: {Current.Gear.Name}");
        SetStatus($"Keeping {Current.Gear.Name} on. Mods you preview next are added on top of it.");
    }

    public bool IsPinned(string directory)
        => Pinned.Any(p => string.Equals(p.Gear.Directory, directory, StringComparison.OrdinalIgnoreCase));

    public void Unpin(string directory)
    {
        var mod = Pinned.FirstOrDefault(p => string.Equals(p.Gear.Directory, directory, StringComparison.OrdinalIgnoreCase));
        if (mod == null)
            return;

        Pinned.Remove(mod);
        Trace.Write($"No longer kept on: {mod.Gear.Name}");
        if (Current != mod)
            pendingRemovals.Enqueue(mod);
        // Its own clashing mods may come back on, and it may itself clash with what is still on show.
        conflictsChanged = true;
        replanRequested  = true;
    }

    /// <summary> Stop keeping every mod on; only the current preview stays. </summary>
    public void UnpinAll()
    {
        foreach (var mod in Pinned.ToList())
            Unpin(mod.Gear.Directory);
    }

    private readonly Queue<ActiveMod> pendingRemovals = new();

    private float cameraYaw, cameraPitch, cameraZoom;

    /// <summary> Queue camera movement from the preview window (applied on the next framework tick). </summary>
    public void AddCameraInput(float yaw, float pitch, float zoom)
    {
        cameraYaw   += yaw;
        cameraPitch += pitch;
        cameraZoom  += zoom;
    }

    private void UpdateViewTurned()
    {
        if (TryOnService.ViewPose is not { } view)
        {
            ViewTurned = false;
            return;
        }

        // Learn the starting zoom only from a view that isn't turned, so a turn right after opening can't be mistaken for it.
        if (homeZoomTicks > 0 && --homeZoomTicks == 0)
        {
            if (MathF.Abs(view.Rotation) < 0.001f)
                homeZoom = view.Zoom;
            else
                homeZoomTicks = HomeZoomDelay;
        }

        ViewTurned = MathF.Abs(view.Rotation) >= 0.001f
                  || homeZoom is { } home && MathF.Abs(view.Zoom - home) >= 0.0005f;
    }

    /// <summary> Framework tick. </summary>
    public void Update()
    {
        while (pendingRemovals.TryDequeue(out var removal))
            RemoveTemporary(removal);

        // A freshly opened Try On window starts at its own view: learn its zoom once it has settled.
        var tryOnOpen = TryOnService.IsOpen;
        if (tryOnOpen && !tryOnOpenLastTick)
        {
            homeZoom      = null;
            homeZoomTicks = HomeZoomDelay;
        }

        tryOnOpenLastTick = tryOnOpen;

        if (resetViewRequested)
        {
            resetViewRequested = false;
            if (TryOnService.ResetCamera())
                homeZoomTicks = HomeZoomDelay;
            cameraYaw = cameraPitch = cameraZoom = 0;
        }

        if (cameraYaw != 0 || cameraPitch != 0)
            TryOnService.RotateCamera(cameraYaw, cameraPitch);
        if (cameraZoom != 0)
            TryOnService.ZoomCamera(cameraZoom);
        cameraYaw = cameraPitch = cameraZoom = 0;
        UpdateViewTurned();

        if (endRequested)
        {
            endRequested = false;
            pending      = null;
            EndAll("Preview ended. Previewed mods are back to how they were.");
            return;
        }

        UpdateNativeWindowParking();
        WatchTryOnWindow();
        ApplyHideOtherGear();

        if (conflictsChanged)
        {
            conflictsChanged = false;
            if (ipc.Available)
                UpdateTurnedOff();
        }

        if (pending is { } request)
        {
            pending = null;
            if (!ipc.Available && !ipc.CheckAvailable())
            {
                SetStatus("Penumbra is not loaded.", true);
            }
            else
            {
                try
                {
                    Apply(request);
                }
                catch (Exception ex)
                {
                    Plugin.Log.Error(ex, "Preview failed.");
                    SetStatus($"Preview failed: {ex.Message}", true);
                }
            }
        }
        else if (replanRequested)
        {
            replanRequested = false;
            StartPlan();
        }

        try
        {
            Dress();
        }
        catch (Exception ex)
        {
            Plugin.Log.Error(ex, "Trying on the preview failed.");
            plan = null;
        }

        // Only touch the animation once the user has picked a pose, and put the idle back when they pick it again.
        var pose = Pose;
        if (IsActive && (pose != 0 || appliedPose != 0))
        {
            TryOnService.SetPose(pose);
            appliedPose = pose;
        }
    }

    private void Apply(Request request)
    {
        Trace.Write($"Request from {request.Source}: \"{request.Name}\" [{request.Directory}]{(request.ItemId is { } id ? $" item {id}" : "")}{(request.Force ? " (forced)" : "")}");
        // An item hovered in a Changed Items list that belongs to no mod we know: just try it on with your current mods.
        if (request.Directory.Length == 0)
        {
            if (request.ItemId is not { } loneId || ItemRules.Describe(loneId) is not { } lone)
                return;

            SwitchCurrent(null);
            UpdateTurnedOff();
            LoneItem = lone;
            StartPlan();
            return;
        }

        LoneItem = null;
        var gear = catalog.GetGear(request.Directory, request.Name);
        Trace.Write($"  mod changes {gear.Items.Count} items in {gear.Items.Select(i => i.Slot).Distinct().Count()} slots, plus {gear.OtherThings.Count} other things");
        if (request.ItemId is { } wanted && gear.Items.FirstOrDefault(i => i.ItemId == wanted) is { } picked)
        {
            if (!picks.TryGetValue(gear.Directory, out var modPicks))
                picks[gear.Directory] = modPicks = [];
            modPicks[picked.Slot] = picked.ItemId;
        }

        if (!gear.HasGear && !request.Force)
        {
            // Still show what the mod is, but don't turn it on: there is nothing to try on.
            SwitchCurrent(null);
            Current = new ActiveMod
            {
                Gear           = gear,
                Collection     = Guid.Empty,
                CollectionName = string.Empty,
            };
            UpdateTurnedOff();
            plan       = null;
            shownItems = [];
            SetStatus(gear.OtherThings.Count > 0
                ? "This mod doesn't change any gear you can try on."
                : "Penumbra doesn't list anything this mod changes.");
            return;
        }

        var collection = ResolveCollection();
        if (collection is not { } coll)
        {
            SetStatus("Couldn't find your Penumbra collection (are you logged in?).", true);
            return;
        }

        // Turn the previous preview off (unless it is kept for an outfit), then this one on.
        var sameMod = Current != null && Current.Collection != Guid.Empty
         && string.Equals(Current.Gear.Directory, gear.Directory, StringComparison.OrdinalIgnoreCase)
         && Current.Collection == coll.Id;
        if (!sameMod)
        {
            SwitchCurrent(null);
            var active = new ActiveMod
            {
                Gear           = gear,
                Collection     = coll.Id,
                CollectionName = coll.Name,
                Priority       = config.PreviewPriority + ++priorityBump,
            };
            var existing = Pinned.FirstOrDefault(p => p.Gear.Directory == gear.Directory && p.Collection == coll.Id);
            if (existing == null && !SetTemporary(active))
            {
                UpdateTurnedOff();
                return;
            }

            Current = existing ?? active;
            UpdateTurnedOff();
        }

        if (request.Force || !gear.HasGear)
        {
            plan       = null;
            shownItems = [];
            if (!TryOnService.ReloadAll())
                SetStatus("Open the game's Try On window (try on any item) to see non-gear mods.", true);
            else
                SetStatus($"Showing {gear.Name} (reloaded the whole Try On character).");
            return;
        }

        StartPlan();
    }

    // ---- Dressing the Try On character ----

    private enum PlanPhase
    {
        /// <summary> Nothing tried on yet: clear the old outfit and try on every slot. </summary>
        Start,

        /// <summary> The Try On window is being closed to clear an outfit the reset flag didn't clear. </summary>
        Reopening,

        /// <summary> Checking which slots took, and trying again the ones that didn't. </summary>
        Verify,

        Done,
    }

    private sealed class SlotPlan
    {
        public required GearSlot          Slot       { get; init; }
        public required ActiveMod?        Owner      { get; init; }
        public required int               Rank       { get; init; }
        public required List<PreviewItem> Candidates { get; init; }

        public int  Index;
        public int  Tries;
        public bool Confirmed;
        public bool Failed;

        public PreviewItem Item
            => Candidates[Math.Min(Index, Candidates.Count - 1)];
    }

    private sealed class TryOnPlan
    {
        public required List<SlotPlan> Slots { get; init; }
        public required List<string>   Notes { get; init; }

        public PlanPhase Phase = PlanPhase.Start;
        public int       Frame;
        public int       PhaseFrame;
        public int       LastAttemptFrame;
        public int       SettledFrames;
        public bool      Reopened;

        /// <summary> Times the Try On view was emptied again because it still wore an earlier preview's items. </summary>
        public int Clears;
    }

    /// <summary> Work out what the Try On character should wear now, and start putting it on. </summary>
    private void StartPlan()
    {
        var notes   = new List<string>();
        var sources = new List<(ActiveMod? Owner, int Rank, List<PreviewItem> Items, Dictionary<GearSlot, uint>? Picks)>();

        // The previewed mod wins every slot; later-kept mods win over earlier ones.
        if (Current is { Collection: var c } current && c != Guid.Empty && current.Gear.HasGear)
            sources.Add((current, 0, ItemsFor(current.Gear), picks.GetValueOrDefault(current.Gear.Directory)));
        if (LoneItem is { } lone)
            sources.Add((null, 0, [lone], null));
        for (var i = Pinned.Count - 1; i >= 0; --i)
        {
            var mod = Pinned[i];
            if (mod != Current)
                sources.Add((mod, Pinned.Count - i, mod.Gear.Items, picks.GetValueOrDefault(mod.Gear.Directory)));
        }

        var raceSex = TryOnService.RaceAndSex;
        var slots   = new List<SlotPlan>();
        foreach (var (owner, rank, items, modPicks) in sources)
        {
            var modSlots = items.Select(i => i.Slot).ToHashSet();
            foreach (var group in items.GroupBy(i => i.Slot))
            {
                var pickedId = modPicks != null && modPicks.TryGetValue(group.Key, out var p) ? p : 0u;
                slots.Add(new SlotPlan
                {
                    Slot       = group.Key,
                    Owner      = owner,
                    Rank       = rank,
                    Candidates = OrderCandidates(group, pickedId, modSlots, raceSex),
                });
            }
        }

        // Resolve clashes: one item per slot, and no item that would knock out something more important.
        var kept  = new List<SlotPlan>();
        var taken = new Dictionary<GearSlot, SlotPlan>();
        foreach (var slot in slots.OrderBy(s => s.Rank).ThenBy(s => s.Slot))
        {
            if (taken.TryGetValue(slot.Slot, out var holder))
            {
                if (holder.Owner == slot.Owner && holder.Slot != slot.Slot)
                    notes.Add($"{slot.Slot} is covered by {holder.Item.Name}.");
                continue;
            }

            // Pick the first candidate that doesn't cover a slot something more important already has.
            var index = slot.Candidates.FindIndex(item => ItemRules.OtherSlotsCovered(item.ItemId, slot.Slot)
                .All(other => !taken.TryGetValue(other, out var h) || h.Owner == slot.Owner));
            if (index < 0)
                continue;

            slot.Index = index;
            kept.Add(slot);
            taken[slot.Slot] = slot;
            foreach (var other in ItemRules.OtherSlotsCovered(slot.Item.ItemId, slot.Slot))
                taken.TryAdd(other, slot);
        }

        kept.Sort((a, b) => a.Slot.CompareTo(b.Slot));
        Trace.Write($"Plan: {string.Join(", ", kept.Select(s => $"{s.Slot}={s.Item.Name} ({s.Item.ItemId}, {s.Candidates.Count} choices{(s.Owner != null && s.Owner != Current ? ", kept outfit" : "")})"))}{(notes.Count > 0 ? " | " + string.Join(" ", notes) : "")}");
        plan = new TryOnPlan
        {
            Slots = kept,
            Notes = notes,
        };
        shownItems = [];
        if (kept.Count == 0)
        {
            plan.Phase = PlanPhase.Done;
            SetStatus("None of these items can be tried on by your character.", true);
        }
        else
        {
            SetStatus(string.Empty);
        }
    }

    /// <summary> The items of the previewed mod to put on: every slot, or only one if the user turned that off. </summary>
    private List<PreviewItem> ItemsFor(ModGear gear)
    {
        if (config.TryOnEverySlot || gear.Items.Count == 0)
            return gear.Items;

        // Only one slot: the one the user last picked an item for, or the first.
        var slot = picks.TryGetValue(gear.Directory, out var modPicks) && modPicks.Count > 0
            ? modPicks.Keys.First()
            : gear.Items[0].Slot;
        return gear.Items.Where(i => i.Slot == slot).ToList();
    }

    /// <summary>
    /// Best item first: the one the user picked, then ones your character can wear that don't cover
    /// another slot the same mod changes, then the rest.
    /// </summary>
    private static List<PreviewItem> OrderCandidates(IEnumerable<PreviewItem> items, uint pickedId, HashSet<GearSlot> modSlots,
        (byte Race, byte Sex)? raceSex)
        => items.OrderBy(item =>
            {
                if (item.ItemId == pickedId)
                    return 0;

                var score = 1;
                if (raceSex is { } rs && !ItemRules.CanWear(item.ItemId, rs.Race, rs.Sex))
                    score += 10;
                if (ItemRules.OtherSlotsCovered(item.ItemId, item.Slot).Any(modSlots.Contains))
                    score += 1;
                return score;
            })
            .ThenBy(item => item.ItemId)
            .ToList();

    /// <summary> Framework tick for the current plan. </summary>
    private void Dress()
    {
        if (plan is not { } p || p.Phase == PlanPhase.Done)
            return;

        ++p.Frame;
        if (p.Frame > PlanTimeoutFrames)
        {
            Finish(p, timedOut: true);
            return;
        }

        switch (p.Phase)
        {
            case PlanPhase.Start:
                RunTryOns(p.Slots, fresh: true);
                // The game only takes the old items off when your own character is fully loaded; take them off here as well.
                var cleared = TryOnService.ClearWornItems();
                p.LastAttemptFrame = p.Frame;
                p.PhaseFrame       = p.Frame;
                p.SettledFrames    = 0;
                p.Phase            = PlanPhase.Verify;
                Trace.Write($"  after try-on{(cleared ? " (emptied the view)" : "")}: {TryOnService.DescribeState()}");
                return;
            case PlanPhase.Reopening:
                if (TryOnService.IsOpen && p.Frame - p.PhaseFrame < 60)
                    return;

                p.Phase = PlanPhase.Start;
                return;
        }

        // Verify. Wait until the game has resolved the new items and rebuilt the character from them;
        // before that, what the character wears still belongs to the previous preview.
        if (!TryOnService.IsOpen || !TryOnService.IsSettled)
        {
            p.SettledFrames = 0;
            return;
        }

        if (++p.SettledFrames < SettleFrames)
            return;

        // What the character is dressed in (the character view's slots); the tried-on list if that can't be read.
        var listed  = TryOnService.TriedOnItemIds();
        var worn    = TryOnService.WornItemIds();
        var present = worn is { Count: > 0 } ? worn : listed;
        foreach (var slot in p.Slots)
            slot.Confirmed = !slot.Failed && present.Contains(slot.Item.ItemId);
        shownItems = p.Slots.Where(s => s.Confirmed).Select(s => s.Item).ToList();
        Trace.Write($"  settled at frame {p.Frame}: {TryOnService.DescribeState()}");

        // The character still wears something this plan doesn't: empty the view and let the game dress it again.
        var stale = StaleItems(p);
        if (stale.Count > 0 && p.Clears < 3)
        {
            ++p.Clears;
            Trace.Write($"  still wearing {string.Join(", ", stale)} from before: emptying the view again (attempt {p.Clears}).");
            TryOnService.ClearWornItems();
            p.SettledFrames = 0;
            return;
        }

        // Something an earlier preview put on is still there: close and reopen the window once.
        if (!p.Reopened)
        {
            var planned  = p.Slots.Select(s => s.Item.ItemId).ToHashSet();
            var leftover = listed.Where(id => triedByUs.Contains(id) && !planned.Contains(id)).Union(stale).ToList();
            if (leftover.Count > 0)
            {
                Trace.Write($"  leftover items {string.Join(", ", leftover)}: reopening Try On.");
                Plugin.Log.Information($"Try On kept {leftover.Count} item(s) from an earlier preview; reopening it to start fresh.");
                p.Reopened   = true;
                p.Phase      = PlanPhase.Reopening;
                p.PhaseFrame = p.Frame;
                foreach (var slot in p.Slots)
                {
                    slot.Tries     = 0;
                    slot.Confirmed = false;
                }

                ignoreTryOnClosing = DateTime.UtcNow + TimeSpan.FromSeconds(5);
                TryOnService.CloseWindow();
                return;
            }
        }

        if (p.Slots.All(s => s.Confirmed || s.Failed))
        {
            Finish(p, timedOut: false);
            return;
        }

        if (p.Frame - p.LastAttemptFrame < RetryFrames)
            return;

        // Try again the slots that didn't take, moving on to another item for a slot that keeps failing.
        var retry = new List<SlotPlan>();
        foreach (var slot in p.Slots.Where(s => !s.Confirmed && !s.Failed))
        {
            if (slot.Tries >= TriesPerItem)
            {
                ++slot.Index;
                slot.Tries = 0;
                if (slot.Index >= slot.Candidates.Count)
                {
                    slot.Failed = true;
                    Trace.Write($"  giving up on {slot.Slot}: no item for it showed up.");
                    continue;
                }
            }

            retry.Add(slot);
        }

        Trace.Write($"  retrying {string.Join(", ", retry.Select(s => s.Slot))}.");
        RunTryOns(retry, fresh: false);
        p.LastAttemptFrame = p.Frame;
        p.SettledFrames    = 0;
    }

    /// <summary>
    /// Armor the Try On character wears that the plan doesn't include. With "hide other equipment" on that is anything
    /// unplanned. With it off, your own gear is expected in the other slots, so only items an earlier preview put on count,
    /// and never one that is also part of your own gear (you may well preview mods for what you are wearing).
    /// </summary>
    private List<uint> StaleItems(TryOnPlan p)
    {
        var planned   = p.Slots.Select(s => s.Item.ItemId).ToHashSet();
        var hideOther = TryOnService.HideOtherEquipment == true;
        HashSet<uint> own = hideOther ? [] : TryOnService.OwnGearItemIds();
        var stale     = new List<uint>();
        foreach (var (_, id) in TryOnService.WornArmor())
        {
            if (planned.Contains(id) || stale.Contains(id))
                continue;

            if (hideOther)
            {
                stale.Add(id);
            }
            else if (triedByUs.Contains(id))
            {
                if (!own.Contains(id))
                    stale.Add(id);
                else if (ownGearNoted.Add(id))
                    Trace.Write($"  {id} is worn as your own gear (an earlier preview also tried it on): not a leftover.");
            }
        }

        return stale;
    }

    /// <summary> Own-gear items already noted in the trace as not being leftovers, so the note is written once each. </summary>
    private readonly HashSet<uint> ownGearNoted = [];

    /// <summary>
    /// For the self-test: null if the Try On character wears exactly what the current plan says, otherwise what is wrong.
    /// </summary>
    public string? CheckWorn()
    {
        if (plan is not { } p)
            return "no plan";
        if (p.Phase != PlanPhase.Done)
            return $"still dressing ({p.Phase})";

        var problems = new List<string>();
        var worn     = TryOnService.WornArmor().Select(w => w.ItemId).ToHashSet();
        var missing  = p.Slots.Where(s => !s.Failed && s.Slot is not (GearSlot.MainHand or GearSlot.OffHand) && !worn.Contains(s.Item.ItemId))
            .Select(s => $"{s.Slot} {s.Item.Name} ({s.Item.ItemId})")
            .ToList();
        if (missing.Count > 0)
            problems.Add($"missing {string.Join(", ", missing)}");

        var stale = StaleItems(p);
        if (stale.Count > 0)
            problems.Add($"leftover {string.Join(", ", stale)}");

        return problems.Count == 0 ? null : string.Join("; ", problems);
    }

    /// <summary>
    /// Try on one item for each slot. With <paramref name="fresh"/>, the first item replaces everything tried on before.
    /// The Fitting Room's own Save/Delete Outfit setting is put back afterwards.
    /// </summary>
    private void RunTryOns(IEnumerable<SlotPlan> slots, bool fresh)
    {
        var userSetting = TryOnService.KeepTriedOnItems;
        try
        {
            foreach (var slot in slots)
                TryOnSlot(slot, ref fresh);
        }
        finally
        {
            TryOnService.KeepTriedOnItems = userSetting;
        }
    }

    /// <summary> Try on the slot's current item, moving on to the next item for that slot if the game refuses it. </summary>
    private void TryOnSlot(SlotPlan slot, ref bool fresh)
    {
        while (slot.Index < slot.Candidates.Count)
        {
            var item = slot.Item;

            // Off: the game clears the outfit before adding this item. On: the item is added to the outfit.
            TryOnService.KeepTriedOnItems = !fresh;
            chatFilter.Expect(item.ItemId);
            var ok = TryOnService.TryOn(item.ItemId);
            Trace.Write($"  TryOn {slot.Slot} {item.Name} ({item.ItemId}) {(fresh ? "fresh " : "")}-> {(ok ? "ok" : "refused")}");
            if (ok)
            {
                fresh = false;
                triedByUs.Add(item.ItemId);
                ++slot.Tries;
                return;
            }

            ++slot.Index;
            slot.Tries = 0;
        }

        slot.Failed = true;
    }

    private void Finish(TryOnPlan p, bool timedOut)
    {
        p.Phase = PlanPhase.Done;

        // Reload every slot, not only this preview's: a slot whose model didn't change would otherwise keep the
        // files of a mod that has just been turned off (the game only reloads a slot when its model changes).
        var reloaded = TryOnService.ReloadAll();
        Trace.Write($"  finished at frame {p.Frame}{(timedOut ? " (timed out)" : "")}, reloaded every slot: {reloaded}");

        var failed = p.Slots.Where(s => !s.Confirmed).ToList();
        if (timedOut && !TryOnService.IsOpen)
        {
            SetStatus("The Try On window didn't open.", true);
        }
        else if (failed.Count > 0)
        {
            SetStatus($"Couldn't put on: {string.Join(", ", failed.Select(s => s.Slot))} "
              + "(your character may not be able to wear those items).", true);
        }
        else
        {
            SetStatus(p.Notes.Count > 0 ? string.Join(" ", p.Notes) : string.Empty);
        }
    }

    // ---- Penumbra ----

    /// <summary> The collection the Try On character uses: Penumbra resolves it like your own character. </summary>
    private (Guid Id, string Name)? ResolveCollection()
    {
        var tryOnIndex = TryOnService.CharacterObjectIndex;
        if (tryOnIndex is >= 0 and < 0xFFFF && ipc.GetCollectionForObject(tryOnIndex) is { } tryOnCollection)
            return tryOnCollection;

        return ipc.GetCollectionForObject(0);
    }

    private bool SetTemporary(ActiveMod mod)
    {
        // Use the user's own option choices for this mod if they have any, otherwise the mod's defaults.
        var current = ipc.GetCurrentModSettings(mod.Collection, mod.Gear.Directory, mod.Gear.Name);
        IReadOnlyDictionary<string, IReadOnlyList<string>> options = current?.Options
                .ToDictionary(kvp => kvp.Key, kvp => (IReadOnlyList<string>)kvp.Value)
         ?? new Dictionary<string, IReadOnlyList<string>>();

        var ec = ipc.SetTemporaryModSettings(mod.Collection, mod.Gear.Directory, mod.Gear.Name, true, mod.Priority, options);
        Trace.Write($"  Penumbra: turned on \"{mod.Gear.Name}\" in {mod.CollectionName} at priority {mod.Priority}: {ec}");
        switch (ec)
        {
            case PenumbraApiEc.Success:
            case PenumbraApiEc.NothingChanged:
                return true;
            case PenumbraApiEc.TemporarySettingDisallowed:
                SetStatus("Penumbra didn't allow a temporary setting for this mod (it may be locked by another plugin).", true);
                return false;
            default:
                SetStatus($"Penumbra refused to turn the mod on ({ec}).", true);
                return false;
        }
    }

    private void RemoveTemporary(ActiveMod mod)
    {
        if (mod.Collection == Guid.Empty)
            return;

        ipc.RemoveTemporaryModSettings(mod.Collection, mod.Gear.Directory, mod.Gear.Name);
        Trace.Write($"  Penumbra: turned \"{mod.Gear.Name}\" back off");
    }

    private static readonly IReadOnlyDictionary<string, IReadOnlyList<string>> NoOptions = new Dictionary<string, IReadOnlyList<string>>();

    /// <summary> Other mods turned off (temporarily) because they change the same gear as the preview. </summary>
    private readonly List<(Guid Collection, string Directory, string Name)> turnedOff = [];

    /// <summary> Mods that change the same gear but that another plugin controls right now, so they were left as they are. </summary>
    private readonly List<string> leftAlone = [];

    /// <summary> Names of the other mods turned off while previewing, for the window. </summary>
    public IEnumerable<string> TurnedOffMods
        => turnedOff.Select(t => t.Name);

    /// <summary> Names of mods that change the same gear but couldn't be turned off (another plugin controls them). </summary>
    public IReadOnlyList<string> LeftAloneMods
        => leftAlone;

    /// <summary> A mod that changes some of the same gear as a mod being shown. </summary>
    /// <param name="HeldByOther"> Another plugin has a temporary setting on it; Gear Preview doesn't override those. </param>
    internal readonly record struct Conflict(string Name, int Priority, bool HeldByOther);

    /// <summary> The mods whose gear is on show: the previewed mod and the mods kept on for an outfit. </summary>
    private IEnumerable<ActiveMod> ModsOnShow()
    {
        if (Current is { } current && current.Collection != Guid.Empty)
            yield return current;
        foreach (var mod in Pinned)
        {
            if (mod != Current)
                yield return mod;
        }
    }

    /// <summary>
    /// Turn off the user's enabled mods that change any of the same gear as the mods on show (the previewed one and the ones
    /// kept for an outfit), so they show alone and not mixed with files another mod changes (textures, materials, other
    /// models of the same item). Mods turned off earlier that nothing on show needs off any more are turned back on.
    /// Mods another plugin has a temporary setting on are never touched; they are listed instead.
    /// </summary>
    private void UpdateTurnedOff()
    {
        leftAlone.Clear();
        var wanted = new Dictionary<Guid, Dictionary<string, Conflict>>();
        if (TurnOffConflictingMods)
        {
            var settingsCache = new Dictionary<Guid, Dictionary<string, (bool Enabled, int Priority, bool Temporary)>?>();
            foreach (var mod in ModsOnShow())
            {
                if (!settingsCache.TryGetValue(mod.Collection, out var settings))
                    settingsCache[mod.Collection] = settings = ipc.GetAllModSettings(mod.Collection);
                if (!wanted.TryGetValue(mod.Collection, out var forCollection))
                    wanted[mod.Collection] = forCollection = new Dictionary<string, Conflict>(StringComparer.OrdinalIgnoreCase);
                foreach (var (directory, conflict) in FindConflicts(mod.Collection, mod.Gear, settings))
                    forCollection.TryAdd(directory, conflict);
            }
        }

        // Turn back on what is no longer in the way. A mod that is now previewed or kept has our "on" setting instead.
        foreach (var off in turnedOff.ToList())
        {
            if (wanted.TryGetValue(off.Collection, out var forCollection) && forCollection.TryGetValue(off.Directory, out var still)
             && !still.HeldByOther)
                continue;

            turnedOff.Remove(off);
            if (IsInUse(off.Directory))
                continue;

            ipc.RemoveTemporaryModSettings(off.Collection, off.Directory, off.Name);
            Trace.Write($"  Penumbra: turned \"{off.Name}\" back on");
        }

        foreach (var (collection, conflicts) in wanted)
        {
            foreach (var (directory, conflict) in conflicts)
            {
                if (conflict.HeldByOther)
                {
                    leftAlone.Add(conflict.Name);
                    Trace.Write($"  Penumbra: left \"{conflict.Name}\" alone (another plugin has a temporary setting on it)");
                    continue;
                }

                if (IsTurnedOffByUs(collection, directory))
                    continue;

                var ec = ipc.SetTemporaryModSettings(collection, directory, conflict.Name, false, conflict.Priority, NoOptions);
                Trace.Write($"  Penumbra: turned off \"{conflict.Name}\" while previewing (it changes the same gear): {ec}");
                if (ec is PenumbraApiEc.Success or PenumbraApiEc.NothingChanged)
                    turnedOff.Add((collection, directory, conflict.Name));
                else
                    leftAlone.Add(conflict.Name);
            }
        }
    }

    /// <summary> The preview has turned this mod off for now in this collection (it changes the same gear as the previewed one). </summary>
    public bool IsTurnedOffByUs(Guid collection, string directory)
        => turnedOff.Any(t => t.Collection == collection && string.Equals(t.Directory, directory, StringComparison.OrdinalIgnoreCase));

    /// <summary> The mods in a collection that are on and change any of the same gear as this mod (not counting mods in use here). </summary>
    public Dictionary<string, Conflict> FindConflicts(Guid collection, ModGear gear)
        => FindConflicts(collection, gear, ipc.GetAllModSettings(collection));

    private Dictionary<string, Conflict> FindConflicts(Guid collection, ModGear gear,
        Dictionary<string, (bool Enabled, int Priority, bool Temporary)>? settings)
    {
        var result = new Dictionary<string, Conflict>(StringComparer.OrdinalIgnoreCase);
        if (gear.ItemKeys.Count == 0 || settings == null)
            return result;

        // A mod Gear Preview turned off itself still counts: it is only off because of us.
        var on = settings.Where(kvp => (kvp.Value.Enabled || IsTurnedOffByUs(collection, kvp.Key))
         && !string.Equals(kvp.Key, gear.Directory, StringComparison.OrdinalIgnoreCase) && !IsInUse(kvp.Key)).Select(kvp => kvp.Key);
        foreach (var directory in catalog.ModsChangingAny(on, gear.ItemKeys))
        {
            var setting = settings[directory];
            result[directory] = new Conflict(catalog.NameOf(directory) ?? directory, setting.Priority,
                setting.Temporary && !IsTurnedOffByUs(collection, directory));
        }

        return result;
    }

    /// <summary> The collection previews use right now (the one Penumbra uses for the Try On character, or for you). </summary>
    public (Guid Id, string Name)? PreviewCollection
        => ipc.Available ? ResolveCollection() : null;

    /// <summary> True if this mod is the one previewed or one kept on for an outfit. </summary>
    private bool IsInUse(string directory)
        => Current != null && string.Equals(Current.Gear.Directory, directory, StringComparison.OrdinalIgnoreCase) || IsPinned(directory);

    /// <summary> Replace the current preview, turning the old one off unless it is kept on. </summary>
    private void SwitchCurrent(ActiveMod? next)
    {
        if (Current != null && !Pinned.Contains(Current))
            RemoveTemporary(Current);
        Current = next;
    }

    private void EndAll(string message)
    {
        Trace.Write($"End: {message}");
        var collections = new HashSet<Guid>();
        if (Current != null && Current.Collection != Guid.Empty)
            collections.Add(Current.Collection);
        foreach (var p in Pinned)
            collections.Add(p.Collection);
        foreach (var off in turnedOff)
            collections.Add(off.Collection);

        // Remove everything carrying our lock key, which also catches anything left over.
        foreach (var c in collections)
            ipc.RemoveAllTemporaryModSettings(c);

        if (savedHideOther is { } hideOther)
        {
            TryOnService.SetHideOtherEquipment(hideOther);
            savedHideOther = null;
        }

        if (appliedPose != 0)
        {
            TryOnService.SetPose(0);
            appliedPose = 0;
        }

        turnedOff.Clear();
        leftAlone.Clear();
        Current  = null;
        LoneItem = null;
        Pinned.Clear();
        plan         = null;
        shownItems   = [];
        priorityBump = 0;
        RestoreNativeWindow();
        SetStatus(message);
    }

    /// <summary> Called at startup: clear temporary settings a previous session of this plugin may have left. </summary>
    public void CleanUpLeftovers()
    {
        if (!ipc.Available)
            return;

        if (ipc.GetCollectionForObject(0) is { } coll)
            ipc.RemoveAllTemporaryModSettings(coll.Id);
    }

    // ---- The game's Try On window ----

    /// <summary>
    /// While previewing, turn on the Fitting Room's "hide other equipment" if the user wants only the mod's gear shown,
    /// remembering their own setting so <see cref="EndAll"/> can put it back.
    /// </summary>
    private void ApplyHideOtherGear()
    {
        if (!IsActive || TryOnService.HideOtherEquipment is not { } current)
            return;

        if (HideOtherGear)
        {
            savedHideOther ??= current;
            if (!current)
            {
                Trace.Write("Hiding your own gear in the slots the preview doesn't use.");
                TryOnService.SetHideOtherEquipment(true);
            }
        }
        else if (savedHideOther is { } original)
        {
            TryOnService.SetHideOtherEquipment(original);
            savedHideOther = null;
        }
    }

    private void WatchTryOnWindow()
    {
        var open = TryOnService.IsOpen;
        if (open)
        {
            tryOnWasOpen     = true;
            tryOnClosedSince = DateTime.MaxValue;
            return;
        }

        if (!tryOnWasOpen || !IsActive || DateTime.UtcNow < ignoreTryOnClosing)
            return;

        // The user closed the Try On window: the preview is over.
        if (tryOnClosedSince == DateTime.MaxValue)
        {
            tryOnClosedSince = DateTime.UtcNow;
        }
        else if (DateTime.UtcNow - tryOnClosedSince > TimeSpan.FromSeconds(1))
        {
            tryOnWasOpen     = false;
            tryOnClosedSince = DateTime.MaxValue;
            EndAll("The Try On window was closed, so the preview ended.");
        }
    }

    /// <summary> Called by the plugin when Penumbra's window closes. </summary>
    public void OnPenumbraWindowClosed()
    {
        if (config.EndWhenPenumbraCloses && IsActive)
            endRequested = true;
    }

    private const short ParkedPosition = -8000;

    private void UpdateNativeWindowParking()
    {
        var parked     = config.ParkedTryOnX.HasValue;
        var wantHidden = config.HideGameTryOnWindow && config.ShowPreviewWindow && IsActive;
        if (wantHidden && !parked)
        {
            if (TryOnService.GetNativeWindowPosition() is { } pos && TryOnService.SetNativeWindowPosition(ParkedPosition, ParkedPosition))
            {
                config.ParkedTryOnX = pos.X;
                config.ParkedTryOnY = pos.Y;
                config.Save();
            }
        }
        else if (wantHidden)
        {
            // The window was reopened somewhere else: move it away again.
            if (TryOnService.IsOpen && !TryOnService.IsNativeWindowAt(ParkedPosition, ParkedPosition))
                TryOnService.SetNativeWindowPosition(ParkedPosition, ParkedPosition);
        }
        else if (parked)
        {
            RestoreNativeWindow();
        }
    }

    private void RestoreNativeWindow()
    {
        if (config.ParkedTryOnX is not { } x || config.ParkedTryOnY is not { } y)
            return;

        // Only forget the old position once it has actually been put back.
        if (TryOnService.SetNativeWindowPosition(x, y))
        {
            config.ParkedTryOnX = null;
            config.ParkedTryOnY = null;
            config.Save();
        }
    }

    private void OnPenumbraDisposed()
    {
        // Penumbra drops temporary settings itself when it unloads.
        Current  = null;
        LoneItem = null;
        Pinned.Clear();
        turnedOff.Clear();
        leftAlone.Clear();
        plan       = null;
        shownItems = [];
    }

    private void SetStatus(string message, bool error = false)
    {
        Status        = message;
        StatusIsError = error;
        if (error && message.Length > 0)
            Plugin.Log.Information(message);
    }

    public void Dispose()
    {
        ipc.PenumbraDisposed -= OnPenumbraDisposed;
        chatFilter.Dispose();
        if (IsActive && ipc.Available)
            EndAll(string.Empty);
        else
            RestoreNativeWindow();
    }
}
