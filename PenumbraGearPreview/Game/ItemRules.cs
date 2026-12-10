using System;
using System.Collections.Generic;
using Lumina.Excel.Sheets;
using PenumbraGearPreview.Preview;

namespace PenumbraGearPreview.Game;

/// <summary> Facts about items from the game's own item sheet: who can wear them, and which slots they cover. </summary>
internal static class ItemRules
{
    private static readonly Dictionary<uint, GearSlot[]> CoveredCache = [];

    /// <summary> Whether a character of this race (1 = Hyur ... 8 = Viera) and sex (0 = male, 1 = female) can wear the item. </summary>
    public static bool CanWear(uint itemId, byte race, byte sex)
    {
        try
        {
            var row = Plugin.Data.GetExcelSheet<Item>().GetRowOrDefault(itemId);
            if (row is not { } item)
                return true;

            // 0 is no restriction, 1 is "all races".
            if (item.EquipRestriction.RowId <= 1 || !item.EquipRestriction.IsValid)
                return true;

            var rule  = item.EquipRestriction.Value;
            var sexOk = sex == 0 ? rule.Male : rule.Female;
            var raceOk = race switch
            {
                1 => rule.Hyur,
                2 => rule.Elezen,
                3 => rule.Lalafell,
                4 => rule.Miqote,
                5 => rule.Roegadyn,
                6 => rule.AuRa,
                7 => rule.Hrothgar,
                8 => rule.Viera,
                _ => true,
            };
            return sexOk && raceOk;
        }
        catch (Exception ex)
        {
            Plugin.Log.Debug(ex, $"Could not read the restriction of item {itemId}.");
            return true;
        }
    }

    /// <summary>
    /// Slots other than its own that the item takes up, like a robe that also covers the legs.
    /// Trying on something for one of those slots would take this item off again.
    /// </summary>
    public static IReadOnlyList<GearSlot> OtherSlotsCovered(uint itemId, GearSlot ownSlot)
    {
        if (!CoveredCache.TryGetValue(itemId, out var all))
        {
            all = ReadCovered(itemId);
            CoveredCache[itemId] = all;
        }

        if (all.Length == 0)
            return all;

        var result = new List<GearSlot>(all.Length);
        foreach (var slot in all)
        {
            if (slot != ownSlot)
                result.Add(slot);
        }

        return result;
    }

    /// <summary> Name, slot and icon of an item that only its id is known of, or null if it is not gear. </summary>
    public static PreviewItem? Describe(uint itemId)
    {
        try
        {
            var row = Plugin.Data.GetExcelSheet<Item>().GetRowOrDefault(itemId);
            if (row is not { } item || !item.EquipSlotCategory.IsValid)
                return null;

            var c = item.EquipSlotCategory.Value;
            GearSlot? slot = c.Head > 0 ? GearSlot.Head
                : c.Body > 0           ? GearSlot.Body
                : c.Gloves > 0         ? GearSlot.Hands
                : c.Legs > 0           ? GearSlot.Legs
                : c.Feet > 0           ? GearSlot.Feet
                : c.Ears > 0           ? GearSlot.Ears
                : c.Neck > 0           ? GearSlot.Neck
                : c.Wrists > 0         ? GearSlot.Wrists
                : c.FingerL > 0 || c.FingerR > 0 ? GearSlot.Finger
                : c.MainHand > 0       ? GearSlot.MainHand
                : c.OffHand > 0        ? GearSlot.OffHand
                : null;
            if (slot is not { } s)
                return null;

            return new PreviewItem(itemId, item.Name.ExtractText(), s, item.Icon, s.ToString());
        }
        catch (Exception ex)
        {
            Plugin.Log.Debug(ex, $"Could not read item {itemId}.");
            return null;
        }
    }

    private static GearSlot[] ReadCovered(uint itemId)
    {
        try
        {
            var row = Plugin.Data.GetExcelSheet<Item>().GetRowOrDefault(itemId);
            if (row is not { } item || !item.EquipSlotCategory.IsValid)
                return [];

            var c      = item.EquipSlotCategory.Value;
            var result = new List<GearSlot>();
            if (c.Head != 0) result.Add(GearSlot.Head);
            if (c.Body != 0) result.Add(GearSlot.Body);
            if (c.Gloves != 0) result.Add(GearSlot.Hands);
            if (c.Legs != 0) result.Add(GearSlot.Legs);
            if (c.Feet != 0) result.Add(GearSlot.Feet);
            if (c.Ears != 0) result.Add(GearSlot.Ears);
            if (c.Neck != 0) result.Add(GearSlot.Neck);
            if (c.Wrists != 0) result.Add(GearSlot.Wrists);
            if (c.FingerL != 0 || c.FingerR != 0) result.Add(GearSlot.Finger);
            if (c.MainHand != 0) result.Add(GearSlot.MainHand);
            if (c.OffHand != 0) result.Add(GearSlot.OffHand);
            return result.ToArray();
        }
        catch (Exception ex)
        {
            Plugin.Log.Debug(ex, $"Could not read the slots of item {itemId}.");
            return [];
        }
    }
}
