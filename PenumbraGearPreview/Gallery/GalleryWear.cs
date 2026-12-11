using System.Collections.Generic;
using System.Linq;
using Penumbra.Api.Enums;
using PenumbraGearPreview.Ipc;
using PenumbraGearPreview.Preview;

namespace PenumbraGearPreview.Gallery;

/// <summary>
/// Puts a gallery card's gear on your own character: turns the mod on in your character's Penumbra collection
/// (for good, like ticking it in Penumbra) and has Glamourer put the items on, undyed, as the pictures show them.
/// </summary>
internal sealed class GalleryWear(PenumbraIpc penumbra, GlamourerIpc glamourer, GalleryCatalog gallery, PreviewController controller)
{
    public bool Available
        => penumbra.Available && glamourer.Available;

    /// <summary> The items a card puts on: the card's own item, or for a whole-mod card one item per slot, the ones its picture shows. </summary>
    public static List<(uint ItemId, string Name, GearSlot Slot)> ItemsOf(GalleryCard card)
    {
        if (card.Slot != null)
            return [(card.Main.ItemId, card.Main.Name, card.Main.Slot)];

        if (card.Shot is { Items.Count: > 0 } shot)
            return shot.Items.GroupBy(i => i.Slot).Select(g => (g.First().ItemId, g.First().Name, g.Key)).ToList();

        return card.Gear.Items.GroupBy(i => i.Slot).Select(g => (g.First().ItemId, g.First().Name, g.Key)).ToList();
    }

    /// <summary> Wears the card's gear. Returns what happened, for the chat. </summary>
    public string Wear(GalleryCard card)
        => Wear(card.Gear, card.Slot, ItemsOf(card));

    /// <summary> Wears one item of a mod (from the preview window's item list). Returns what happened, for the chat. </summary>
    public string Wear(ModGear gear, PreviewItem item)
        => Wear(gear, item.Slot, [(item.ItemId, item.Name, item.Slot)]);

    /// <summary>
    /// Wears items of a mod; <paramref name="slot"/> is the slot they're for, or null for the whole mod (which decides
    /// whose priority is compared for the "shows instead" note). Returns what happened, for the chat.
    /// </summary>
    private string Wear(ModGear gear, GearSlot? slot, IReadOnlyList<(uint ItemId, string Name, GearSlot Slot)> items)
    {
        if (penumbra.GetCollectionForObject(0) is not { } collection)
            return "Couldn't find your character's Penumbra collection, so nothing was put on.";

        // Its own settings, not a preview's temporary ones: those go when the preview ends.
        var notes = new List<string>();
        if (penumbra.GetCurrentModSettings(collection.Id, gear.Directory, gear.Name) is not { Enabled: true })
        {
            var ec = penumbra.SetModEnabled(collection.Id, gear.Directory, gear.Name, true);
            if (ec is not (PenumbraApiEc.Success or PenumbraApiEc.NothingChanged))
                return $"Couldn't turn {gear.Name} on in {collection.Name} ({ec}), so nothing was put on.";

            if (ec == PenumbraApiEc.Success)
                notes.Add($"Turned {gear.Name} on in {collection.Name}.");
        }

        var worn   = new List<string>();
        var failed = new List<string>();
        foreach (var (itemId, name, itemSlot) in items)
        {
            if (glamourer.SetItem(0, itemSlot, itemId) is { } why)
                failed.Add($"{name}: {why}");
            else
                worn.Add(name);
        }

        Trace.Write($"Wear {gear.Directory} ({slot?.ToString() ?? "all"}): worn [{string.Join(", ", worn)}], failed [{string.Join("; ", failed)}].");
        gallery.Refresh(forceSettings: true);
        if (worn.Count > 0 && gallery.CardFor(gear.Directory, slot) is { } card && gallery.StandingOf(card) is { OverriddenBy.Count: > 0 } standing)
        {
            var winners = standing.OverriddenBy.Take(3).Select(o => o.Name).ToList();
            notes.Add(winners.Count == 1
                ? $"{winners[0]} has a higher priority for this, so its version shows instead."
                : $"{string.Join(", ", winners)} have a higher priority for this, so one of theirs shows instead.");
        }

        // The running preview turned this mod off for now (it changes the same gear as the previewed mod).
        if (worn.Count > 0 && controller.IsTurnedOffByUs(collection.Id, gear.Directory))
            notes.Add("It shows modded once the preview ends.");

        var head = worn.Count > 0 ? $"Now wearing {string.Join(", ", worn)} from {gear.Name}." : $"Nothing from {gear.Name} was put on.";
        if (failed.Count > 0)
            head += $" Couldn't put on {string.Join("; ", failed)}.";
        return string.Join(" ", notes.Prepend(head));
    }
}
