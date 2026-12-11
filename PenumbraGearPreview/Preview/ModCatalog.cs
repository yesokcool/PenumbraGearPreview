using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using PenumbraGearPreview.Ipc;

namespace PenumbraGearPreview.Preview;

internal enum GearSlot
{
    Head,
    Body,
    Hands,
    Legs,
    Feet,
    Ears,
    Neck,
    Wrists,
    Finger,
    MainHand,
    OffHand,
}

/// <summary> One real game item that a mod changes and that can be tried on. </summary>
internal sealed record PreviewItem(uint ItemId, string Name, GearSlot Slot, uint IconId, string TypeName);

/// <summary> What a mod changes, as far as previewing is concerned. </summary>
internal sealed class ModGear
{
    public required string            Directory   { get; init; }
    public required string            Name        { get; init; }
    public required List<PreviewItem> Items       { get; init; }
    public required List<string>      OtherThings { get; init; }

    /// <summary> Penumbra's changed-item names for <see cref="Items"/>, to find other mods that change the same gear. </summary>
    public required HashSet<string> ItemKeys { get; init; }

    /// <summary> Penumbra's changed-item name for each item (base-body items left out), by item id. </summary>
    public required Dictionary<uint, string> KeyOfItem { get; init; }

    public bool HasGear
        => Items.Count > 0;

    /// <summary> The items to try on by default: the first item for each slot the mod changes. </summary>
    public IEnumerable<PreviewItem> DefaultSelection()
        => Items.GroupBy(i => i.Slot).OrderBy(g => g.Key).Select(g => g.First());
}

/// <summary> Caches Penumbra's mod list and what each mod changes. </summary>
internal sealed class ModCatalog
{
    private static readonly TimeSpan GearCacheLifetime = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan MinRefreshGap     = TimeSpan.FromSeconds(2);

    private readonly PenumbraIpc ipc;

    private List<(string Directory, string Name)> mods = [];
    private Dictionary<string, int>               indexByDirectory = new(StringComparer.OrdinalIgnoreCase);
    private DateTime                              lastRefresh      = DateTime.MinValue;
    private bool                                  dirty            = true;

    private readonly Dictionary<string, (DateTime Time, ModGear Gear)> gearCache = new(StringComparer.OrdinalIgnoreCase);

    public ModCatalog(PenumbraIpc ipc)
    {
        this.ipc            =  ipc;
        ipc.ModListChanged      += Invalidate;
        ipc.PenumbraInitialized += Invalidate;
        // Let go of Penumbra's objects and types when it unloads.
        ipc.PenumbraDisposed    += Invalidate;
    }

    /// <summary> Bumped every time the mod list is reloaded. </summary>
    public int Generation { get; private set; }

    public void Invalidate()
    {
        dirty = true;
        gearCache.Clear();
        allChanged = null;
        allGear    = null;
        modsByKey  = null;
        Accessors.Clear();
    }

    /// <summary> Penumbra reloaded its mods: the live view and everything built from it are stale. </summary>
    private void DropView()
    {
        allChanged = null;
        allGear    = null;
        modsByKey  = null;
    }

    /// <summary> Mods in Penumbra's internal index order. </summary>
    public IReadOnlyList<(string Directory, string Name)> Mods
    {
        get
        {
            Refresh(false);
            return mods;
        }
    }

    /// <summary> Reload the mod list if it is marked dirty, or if <paramref name="ifStale"/> and the last reload is a while ago. </summary>
    public void Refresh(bool ifStale)
    {
        var now = DateTime.UtcNow;
        if (!dirty && !(ifStale && now - lastRefresh > MinRefreshGap))
            return;

        if (!ipc.Available)
            return;

        var fresh = ipc.GetModList();
        lastRefresh = now;
        dirty       = false;
        if (fresh.SequenceEqual(mods))
            return;

        mods             = fresh;
        indexByDirectory = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < mods.Count; ++i)
            indexByDirectory.TryAdd(mods[i].Directory, i);
        ++Generation;
    }

    public string? NameOf(string directory)
    {
        Refresh(false);
        return indexByDirectory.TryGetValue(directory, out var idx) ? mods[idx].Name : null;
    }

    public ModGear GetGear(string directory, string name)
    {
        var now = DateTime.UtcNow;
        if (gearCache.TryGetValue(directory, out var cached) && now - cached.Time < GearCacheLifetime)
            return cached.Gear;

        var gear = Build(directory, name, ipc.GetChangedItems(directory, name));
        gearCache[directory] = (now, gear);
        return gear;
    }

    private IReadOnlyDictionary<string, IReadOnlyDictionary<string, object?>>? allChanged;

    /// <summary> The mods among <paramref name="directories"/> that change any of these items (by Penumbra's item names). </summary>
    public List<string> ModsChangingAny(IEnumerable<string> directories, IReadOnlyCollection<string> itemKeys)
    {
        var result = new List<string>();
        if (itemKeys.Count == 0)
            return result;

        for (var attempt = 0; attempt < 2; ++attempt)
        {
            try
            {
                allChanged ??= ipc.GetAllChangedItems();
                if (allChanged == null)
                    return result;

                foreach (var directory in directories)
                {
                    // Only mods that change nothing but gear: body, skin and other character mods are never turned off.
                    if (allChanged.TryGetValue(directory, out var changed) && itemKeys.Any(changed.ContainsKey)
                     && changed.Values.All(value => value?.GetType().Name == "EquipItem" && !IsBaseBody(value)))
                        result.Add(directory);
                }

                return result;
            }
            catch (ObjectDisposedException)
            {
                // Penumbra reloaded its mods since we fetched the view; fetch it again.
                DropView();
                result.Clear();
            }
        }

        return result;
    }

    private (int Generation, List<ModGear> Gear)? allGear;
    private (int Generation, Dictionary<string, List<string>> Index)? modsByKey;

    private static readonly TimeSpan ContentCheckGap = TimeSpan.FromSeconds(5);
    private DateTime contentChecked = DateTime.MinValue;
    private int      contentSignature;

    /// <summary>
    /// Every mod that changes gear that can be tried on, in Penumbra's index order. Cached until the mods change; the same
    /// list comes back until then, so callers can tell a rebuild by the reference.
    /// </summary>
    public IReadOnlyList<ModGear> AllGear()
    {
        Refresh(false);
        if (allChanged != null && allGear is { } cached && cached.Generation == Generation && !ContentChanged())
            return cached.Gear;

        for (var attempt = 0; attempt < 2; ++attempt)
        {
            try
            {
                allChanged ??= ipc.GetAllChangedItems();
                if (allChanged == null)
                    return [];

                var list = new List<ModGear>();
                foreach (var (directory, name) in mods)
                {
                    if (!allChanged.TryGetValue(directory, out var changed) || !changed.Values.Any(v => v?.GetType().Name == "EquipItem"))
                        continue;

                    var gear = Build(directory, name, changed);
                    if (gear.HasGear)
                        list.Add(gear);
                }

                allGear          = (Generation, list);
                contentSignature = ContentSignature(allChanged);
                contentChecked   = DateTime.UtcNow;
                return list;
            }
            catch (ObjectDisposedException)
            {
                DropView();
            }
        }

        return [];
    }

    /// <summary>
    /// Penumbra says nothing when a mod's own files change (edited or reloaded in its window), only when mods are added,
    /// removed or moved, so every few seconds compare what each mod changes with what the lists were built from.
    /// When it differs, everything built from it is dropped.
    /// </summary>
    private bool ContentChanged()
    {
        var now = DateTime.UtcNow;
        if (now - contentChecked < ContentCheckGap)
            return false;

        contentChecked = now;
        try
        {
            var fresh = ipc.GetAllChangedItems();
            if (fresh == null || ContentSignature(fresh) == contentSignature)
                return false;

            Trace.Write("A mod's contents changed: reading what the mods change again.");
            gearCache.Clear();
            allChanged = fresh;
            allGear    = null;
            modsByKey  = null;
            return true;
        }
        catch (ObjectDisposedException)
        {
            DropView();
            return true;
        }
    }

    /// <summary> For the self-test: how long the every-few-seconds content check takes, in milliseconds. </summary>
    internal double TimeContentCheck()
    {
        var sw    = System.Diagnostics.Stopwatch.StartNew();
        var fresh = ipc.GetAllChangedItems();
        if (fresh != null)
            ContentSignature(fresh);
        return sw.Elapsed.TotalMilliseconds;
    }

    /// <summary> A hash of which items every listed mod changes. </summary>
    private int ContentSignature(IReadOnlyDictionary<string, IReadOnlyDictionary<string, object?>> view)
    {
        var hash = new HashCode();
        foreach (var (directory, _) in mods)
        {
            if (!view.TryGetValue(directory, out var changed))
                continue;

            hash.Add(directory, StringComparer.OrdinalIgnoreCase);
            hash.Add(changed.Count);
            foreach (var key in changed.Keys)
                hash.Add(key, StringComparer.Ordinal);
        }

        return hash.ToHashCode();
    }

    /// <summary>
    /// For every gear item any mod changes (by Penumbra's item name, base-body items left out), the mods that change it.
    /// Cached until the mods change.
    /// </summary>
    public IReadOnlyDictionary<string, List<string>> ModsByItemKey()
    {
        Refresh(false);
        if (allChanged != null && modsByKey is { } cached && cached.Generation == Generation)
            return cached.Index;

        for (var attempt = 0; attempt < 2; ++attempt)
        {
            try
            {
                allChanged ??= ipc.GetAllChangedItems();
                if (allChanged == null)
                    return new Dictionary<string, List<string>>();

                var index = new Dictionary<string, List<string>>(StringComparer.Ordinal);
                foreach (var (directory, changed) in allChanged)
                {
                    foreach (var (key, value) in changed)
                    {
                        if (value == null || value.GetType().Name != "EquipItem" || IsBaseBody(value))
                            continue;

                        if (!index.TryGetValue(key, out var list))
                            index[key] = list = [];
                        list.Add(directory);
                    }
                }

                modsByKey = (Generation, index);
                return index;
            }
            catch (ObjectDisposedException)
            {
                DropView();
            }
        }

        return new Dictionary<string, List<string>>();
    }

    /// <summary> For the self-test: the items of <paramref name="itemKeys"/> that another mod also changes, with their ids. </summary>
    public IEnumerable<string> SharedKeys(string directory, IReadOnlyCollection<string> itemKeys)
    {
        allChanged ??= ipc.GetAllChangedItems();
        if (allChanged == null || !allChanged.TryGetValue(directory, out var changed))
            yield break;

        foreach (var key in itemKeys)
        {
            if (!changed.TryGetValue(key, out var value))
                continue;

            yield return value != null && TryReadItem(value, out var item)
                ? $"{key} #{item.ItemId} {item.TypeName} model {Member(value, "ModelString")} primary {ToUInt(Member(value, "PrimaryId"))}"
                : key;
        }
    }

    /// <summary> Quick check whether a mod changes any equipment item, without reading the items. </summary>
    public bool ChangesEquipment(string directory)
    {
        for (var attempt = 0; attempt < 2; ++attempt)
        {
            try
            {
                allChanged ??= ipc.GetAllChangedItems();
                return allChanged != null && allChanged.TryGetValue(directory, out var changed)
                 && changed.Values.Any(value => value?.GetType().Name == "EquipItem");
            }
            catch (ObjectDisposedException)
            {
                DropView();
            }
        }

        return false;
    }

    private static ModGear Build(string directory, string name, IEnumerable<KeyValuePair<string, object?>> changedItems)
    {
        var items  = new List<PreviewItem>();
        var other  = new List<string>();
        var seen   = new HashSet<uint>();
        var keys   = new HashSet<string>(StringComparer.Ordinal);
        var keyOf  = new Dictionary<uint, string>();
        foreach (var (key, value) in changedItems)
        {
            if (value != null && TryReadItem(value, out var item))
            {
                if (seen.Add(item.ItemId))
                    items.Add(item);
                if (!IsBaseBody(value))
                {
                    keys.Add(key);
                    keyOf.TryAdd(item.ItemId, key);
                }
            }
            else
            {
                other.Add(key);
            }
        }

        items.Sort((a, b) => a.Slot != b.Slot ? a.Slot.CompareTo(b.Slot) : a.ItemId.CompareTo(b.ItemId));
        other.Sort(StringComparer.OrdinalIgnoreCase);
        return new ModGear
        {
            Directory   = directory,
            Name        = name,
            Items       = items,
            OtherThings = other,
            ItemKeys    = keys,
            KeyOfItem   = keyOf,
        };
    }

    /// <summary>
    /// Penumbra hands its own Penumbra.GameData.Structs.EquipItem structs through IPC.
    /// We can't reference that type (it lives in Penumbra's load context), so read it by member name.
    /// </summary>
    private static bool TryReadItem(object value, out PreviewItem item)
    {
        item = null!;
        try
        {
            var type = value.GetType();
            if (type.Name != "EquipItem")
                return false;

            var itemId   = ToUInt(Member(value, "ItemId"));
            var typeName = Member(value, "Type")?.ToString() ?? string.Empty;
            var itemName = Member(value, "Name") as string ?? string.Empty;
            var iconId   = ToUInt(Member(value, "IconId"));
            if (itemId == 0 || !TryMapSlot(typeName, out var slot))
                return false;

            item = new PreviewItem(itemId, itemName, slot, iconId, typeName);
            return true;
        }
        catch (Exception ex)
        {
            Plugin.Log.Debug(ex, "Could not read a changed item from Penumbra.");
            return false;
        }
    }

    /// <summary>
    /// True for armor that is the bare body: model 0 (smallclothes), 279 (the "Emperor's New" items) or 9903 (NPC smallclothes).
    /// Every body mod changes these, so they say nothing about two gear mods clashing.
    /// </summary>
    private static bool IsBaseBody(object value)
    {
        try
        {
            if (value.GetType().Name != "EquipItem")
                return false;

            var type = Member(value, "Type")?.ToString() ?? string.Empty;
            if (type is not ("Head" or "Body" or "Hands" or "Legs" or "Feet" or "Ears" or "Neck" or "Wrists" or "Finger"))
                return false;

            return ToUInt(Member(value, "PrimaryId")) is 0 or 279 or 9903;
        }
        catch
        {
            return false;
        }
    }

    private const BindingFlags MemberFlags = BindingFlags.Public | BindingFlags.Instance;

    /// <summary>
    /// How to read each member of Penumbra's types, found once per type and name: looking members up by name was most of
    /// the time spent reading every mod's items. Cleared when Penumbra reloads, so its old types can be unloaded.
    /// </summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(Type Type, string Name), Func<object, object?>?> Accessors = new();

    private static object? Member(object obj, string name)
    {
        var getter = Accessors.GetOrAdd((obj.GetType(), name), static key =>
            key.Type.GetField(key.Name, MemberFlags) is { } field ? field.GetValue
          : key.Type.GetProperty(key.Name, MemberFlags) is { } prop && prop.GetIndexParameters().Length == 0 ? prop.GetValue
          : null);
        return getter?.Invoke(obj);
    }

    /// <summary> Unwraps Penumbra's small id structs (ItemId, IconId, ...) down to their number. </summary>
    private static uint ToUInt(object? value, int depth = 0)
        => value switch
        {
            null       => 0,
            uint u     => u,
            int i      => (uint)i,
            ushort us  => us,
            short s    => (uint)s,
            byte b     => b,
            ulong ul   => (uint)ul,
            Enum e     => Convert.ToUInt32(e),
            _ when depth < 3 => ToUInt(Member(value, "Id"), depth + 1),
            _          => 0,
        };

    private static bool TryMapSlot(string fullEquipType, out GearSlot slot)
    {
        switch (fullEquipType)
        {
            case "Head":   slot = GearSlot.Head; return true;
            case "Body":   slot = GearSlot.Body; return true;
            case "Hands":  slot = GearSlot.Hands; return true;
            case "Legs":   slot = GearSlot.Legs; return true;
            case "Feet":   slot = GearSlot.Feet; return true;
            case "Ears":   slot = GearSlot.Ears; return true;
            case "Neck":   slot = GearSlot.Neck; return true;
            case "Wrists": slot = GearSlot.Wrists; return true;
            case "Finger": slot = GearSlot.Finger; return true;
            // Facewear can't be tried on, and the rest are not real slots.
            case "":
            case "Unknown":
            case "UnknownMainhand":
            case "Glasses":
                slot = default;
                return false;
        }

        // Everything else is a weapon or tool type.
        slot = fullEquipType.EndsWith("Off", StringComparison.Ordinal) || fullEquipType is "Shield" or "CardHolder"
            ? GearSlot.OffHand
            : GearSlot.MainHand;
        return true;
    }
}
