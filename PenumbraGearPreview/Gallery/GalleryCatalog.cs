using System;
using System.Collections.Generic;
using System.Linq;
using PenumbraGearPreview.Ipc;
using PenumbraGearPreview.Preview;

namespace PenumbraGearPreview.Gallery;

/// <summary> One tile in the gallery: a mod's items in one slot (or the whole mod, when <see cref="Slot"/> is null). </summary>
internal sealed class GalleryCard
{
    public required ModGear           Gear       { get; init; }
    public required GearSlot?         Slot       { get; init; }
    public required List<PreviewItem> Items      { get; init; }
    public required string            SearchText { get; init; }

    public string Directory
        => Gear.Directory;

    public string ModName
        => Gear.Name;

    public PreviewItem Main
        => Items[0];

    /// <summary> The picture shown for this card, if the gallery has one. </summary>
    public GalleryShot? Shot { get; set; }

    /// <summary> Starred as a favorite in the gallery. </summary>
    public bool Starred { get; set; }

    /// <summary> An item of this card is starred in Glamourer (only mentioned in the card's tooltip). </summary>
    public bool GlamourerFavorite { get; set; }


    /// <summary> What the gallery's own favorites remember it by: the mod, or the mod and slot for one piece. </summary>
    public string StarKey
        => Slot is { } slot ? $"{Directory}|{slot}" : Directory;
}

/// <summary> How a mod stands in the collection, outside previews. </summary>
internal sealed class ModStanding
{
    public bool Known   { get; init; }

    /// <summary> The user has settings of their own for the mod in the collection (not just Penumbra's defaults). </summary>
    public bool HasSettings { get; init; }

    public bool Enabled { get; init; }
    public int  Priority { get; init; }

    /// <summary> Enabled mods with a higher priority that change some of the same items: they win in game. </summary>
    public List<(string Name, int Priority)> OverriddenBy { get; } = [];

    /// <summary> Enabled mods with the same priority that change some of the same items: either may win. </summary>
    public List<string> Ties { get; } = [];

    /// <summary> Enabled mods with a lower priority that change some of the same items: this mod wins. </summary>
    public List<string> Beats { get; } = [];

    public string Options { get; init; } = string.Empty;
}

/// <summary> Builds the gallery's cards from Penumbra's mods and the pictures taken, and works out each mod's standing. </summary>
internal sealed class GalleryCatalog
{
    private readonly ModCatalog         catalog;
    private readonly PenumbraIpc        ipc;
    private readonly PreviewController  controller;
    private readonly GalleryStore       store;
    private readonly GlamourerFavorites favorites;
    private readonly GalleryCapture     capture;
    private readonly Configuration      config;
    private readonly HashSet<string>    stars;

    private IReadOnlyList<ModGear>? builtFrom;
    private int                     builtStoreVersion = -1;
    private int                     builtFavoritesVersion = -1;

    private Dictionary<string, (bool Enabled, int Priority, Dictionary<string, List<string>> Options)>? settings;
    private DateTime settingsTime = DateTime.MinValue;
    private readonly Dictionary<(string, GearSlot?), ModStanding> standings = [];
    private readonly Dictionary<string, (DateTime Checked, DateTime Stamp)> stamps = new(StringComparer.OrdinalIgnoreCase);

    /// <summary> How many mod folders may still be read this frame (see <see cref="OutdatedReason"/>). </summary>
    private int stampBudget;

    private const int StampChecksPerFrame = 2;

    public GalleryCatalog(ModCatalog catalog, PenumbraIpc ipc, PreviewController controller, GalleryStore store,
        GlamourerFavorites favorites, GalleryCapture capture, Configuration config)
    {
        this.catalog    = catalog;
        this.ipc        = ipc;
        this.controller = controller;
        this.store      = store;
        this.favorites  = favorites;
        this.capture    = capture;
        this.config     = config;
        stars           = new HashSet<string>(config.GalleryFavorites, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary> Whole-mod cards, one per gear mod. </summary>
    public List<GalleryCard> ModCards { get; private set; } = [];

    /// <summary> Cards per slot. </summary>
    public Dictionary<GearSlot, List<GalleryCard>> SlotCards { get; private set; } = [];

    /// <summary> The Favorites tab: every card starred in the gallery (whole mods and pieces). Glamourer's stars aren't listed. </summary>
    public List<GalleryCard> FavoriteCards { get; private set; } = [];

    /// <summary> A mod's whole-mod card (slot null) or its card for one slot, if the gallery has it. </summary>
    public GalleryCard? CardFor(string directory, GearSlot? slot)
        => (slot is { } s ? SlotCards.GetValueOrDefault(s) ?? [] : ModCards)
            .FirstOrDefault(c => c.Directory.Equals(directory, StringComparison.OrdinalIgnoreCase));

    /// <summary> Star a card as a favorite, or take its star off. Saved straight away. </summary>
    public void SetStarred(GalleryCard card, bool starred)
    {
        if (starred ? !stars.Add(card.StarKey) : !stars.Remove(card.StarKey))
            return;

        // Every card with the same key (the list may have been rebuilt since this one was drawn).
        foreach (var other in ModCards.Concat(SlotCards.Values.SelectMany(l => l)).Where(c => c.StarKey.Equals(card.StarKey, StringComparison.OrdinalIgnoreCase)))
            other.Starred = starred;
        card.Starred = starred;

        config.GalleryFavorites = stars.Order(StringComparer.OrdinalIgnoreCase).ToList();
        config.Save();
        CollectFavorites();
        ++Version;
    }

    private void CollectFavorites()
        => FavoriteCards = ModCards.Concat(SlotCards.Values.SelectMany(l => l)).Where(c => c.Starred).ToList();

    /// <summary> Bumped whenever the cards are rebuilt or their pictures / favorites change. </summary>
    public int Version { get; private set; }

    public string CollectionName { get; private set; } = string.Empty;

    /// <summary> Rebuild what changed. Cheap when nothing did; call it every frame the gallery is drawn. </summary>
    public void Refresh(bool forceSettings = false)
    {
        stampBudget = StampChecksPerFrame;
        if (!ipc.Available)
            return;

        // Glamourer's favorites file is only read when the gallery is set to use it.
        if (config.GalleryShowGlamourerFavorites)
            favorites.Refresh();
        var gear = catalog.AllGear();
        if (!ReferenceEquals(gear, builtFrom))
        {
            Build(gear);
            builtFrom             = gear;
            builtStoreVersion     = -1;
            builtFavoritesVersion = -1;
            standings.Clear();
        }

        if (builtStoreVersion != store.Version || builtFavoritesVersion != favorites.Version)
        {
            builtStoreVersion     = store.Version;
            builtFavoritesVersion = favorites.Version;
            foreach (var card in ModCards.Concat(SlotCards.Values.SelectMany(l => l)))
            {
                card.Shot              = PickShot(card);
                card.GlamourerFavorite = card.Items.Any(i => favorites.Items.Contains(i.ItemId));
                card.Starred           = stars.Contains(card.StarKey);
            }

            CollectFavorites();
            ++Version;
        }

        // Settings change outside our view (Penumbra's window, other plugins), so read them again every few seconds.
        if (forceSettings || DateTime.UtcNow - settingsTime > TimeSpan.FromSeconds(3))
        {
            settingsTime = DateTime.UtcNow;
            var collection = controller.PreviewCollection ?? ipc.GetCollectionForObject(0);
            CollectionName = collection?.Name ?? string.Empty;
            var fresh = collection is { } c ? ipc.GetUserModSettings(c.Id) : null;
            if (!SameSettings(settings, fresh))
            {
                settings = fresh;
                standings.Clear();
                ++Version;
            }
        }
    }

    private void Build(IReadOnlyList<ModGear> gear)
    {
        var mods  = new List<GalleryCard>();
        var slots = new Dictionary<GearSlot, List<GalleryCard>>();
        foreach (var mod in gear)
        {
            var modSearch = mod.Name.ToLowerInvariant();
            mods.Add(new GalleryCard
            {
                Gear       = mod,
                Slot       = null,
                Items      = mod.DefaultSelection().ToList(),
                SearchText = modSearch + "\n" + string.Join("\n", mod.Items.Select(i => i.Name.ToLowerInvariant())),
            });

            foreach (var group in mod.Items.GroupBy(i => i.Slot))
            {
                if (!slots.TryGetValue(group.Key, out var list))
                    slots[group.Key] = list = [];
                var items = group.ToList();
                list.Add(new GalleryCard
                {
                    Gear       = mod,
                    Slot       = group.Key,
                    Items      = items,
                    SearchText = modSearch + "\n" + string.Join("\n", items.Select(i => i.Name.ToLowerInvariant())),
                });
            }
        }

        ModCards  = mods;
        SlotCards = slots;
        ++Version;
    }

    /// <summary> The best picture for a card: one showing its main item, else any showing its slot, newest first. </summary>
    private GalleryShot? PickShot(GalleryCard card)
    {
        var shots = store.ShotsFor(card.Directory);
        if (shots.Count == 0)
            return null;

        if (card.Slot is not { } slot)
        {
            var defaults = card.Items.Select(i => i.ItemId).ToHashSet();
            return shots.OrderByDescending(s => s.Items.Count(i => defaults.Contains(i.ItemId))).ThenByDescending(s => s.TakenUtc).First();
        }

        return shots.Where(s => s.Shows(card.Main.ItemId)).MaxBy(s => s.TakenUtc)
         ?? shots.Where(s => s.ShowsSlot(slot)).MaxBy(s => s.TakenUtc);
    }

    /// <summary> How this card's mod stands against the user's other enabled mods for the card's items. </summary>
    public ModStanding StandingOf(GalleryCard card)
    {
        var key = (card.Directory, card.Slot);
        if (standings.TryGetValue(key, out var cached))
            return cached;

        var own    = default((bool Enabled, int Priority, Dictionary<string, List<string>> Options));
        var hasOwn = settings != null && settings.TryGetValue(card.Directory, out own);
        var standing = new ModStanding
        {
            Known       = settings != null,
            HasSettings = hasOwn,
            Enabled  = own.Enabled,
            Priority = own.Priority,
            Options  = PenumbraIpc.OptionsKey(own.Options),
        };

        if (settings != null)
        {
            var index  = catalog.ModsByItemKey();
            var others = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var items  = card.Slot == null ? card.Gear.Items : card.Items;
            foreach (var item in items)
            {
                if (card.Gear.KeyOfItem.TryGetValue(item.ItemId, out var itemKey) && index.TryGetValue(itemKey, out var mods))
                    others.UnionWith(mods);
            }

            others.Remove(card.Directory);
            foreach (var other in others)
            {
                if (!settings.TryGetValue(other, out var o) || !o.Enabled)
                    continue;

                var name = catalog.NameOf(other) ?? other;
                if (o.Priority > own.Priority)
                    standing.OverriddenBy.Add((name, o.Priority));
                else if (o.Priority == own.Priority)
                    standing.Ties.Add(name);
                else
                    standing.Beats.Add(name);
            }

            standing.OverriddenBy.Sort((a, b) => b.Priority.CompareTo(a.Priority));
            standing.Ties.Sort(StringComparer.OrdinalIgnoreCase);
            standing.Beats.Sort(StringComparer.OrdinalIgnoreCase);
        }

        standings[key] = standing;
        return standing;
    }

    /// <summary> Why the card's picture may no longer match the mod (null if it still does). Checks the mod's files now and then. </summary>
    public string? OutdatedReason(GalleryCard card, ModStanding standing, bool checkNow = false)
    {
        if (card.Shot is not { } shot)
            return null;

        // Reading a mod's folder is a disk access: only a couple per frame, so opening the gallery (or every visible card
        // expiring in the same minute) doesn't stall one frame. Until a card's turn comes, its last result (or none) stands.
        var now   = DateTime.UtcNow;
        var known = stamps.TryGetValue(card.Directory, out var stamp);
        if ((!known || now - stamp.Checked > TimeSpan.FromSeconds(60)) && (checkNow || stampBudget > 0))
        {
            --stampBudget;
            stamps[card.Directory] = stamp = (now, capture.ModStamp(card.Directory));
            known = true;
        }

        if (known && stamp.Stamp != DateTime.MinValue && stamp.Stamp != shot.ModStampUtc)
            return "The mod changed since this picture was taken.";
        // Only against the user's own choices: a mod they never set up has none to differ from. Pictures from before
        // options were recorded in full (no options saved) can't be compared either.
        if (standing.HasSettings && shot.Options.Length > 0 && standing.Options != shot.Options)
            return "The mod's options changed since this picture was taken.";
        return null;
    }

    /// <summary> Forget the mod-file checks, so pictures are compared with the mods again. </summary>
    public void ForgetStamps()
        => stamps.Clear();

    private static bool SameSettings(Dictionary<string, (bool Enabled, int Priority, Dictionary<string, List<string>> Options)>? a,
        Dictionary<string, (bool Enabled, int Priority, Dictionary<string, List<string>> Options)>? b)
    {
        if (a == null || b == null)
            return a == b;
        if (a.Count != b.Count)
            return false;

        foreach (var (dir, x) in a)
        {
            if (!b.TryGetValue(dir, out var y) || x.Enabled != y.Enabled || x.Priority != y.Priority
             || PenumbraIpc.OptionsKey(x.Options) != PenumbraIpc.OptionsKey(y.Options))
                return false;
        }

        return true;
    }
}
