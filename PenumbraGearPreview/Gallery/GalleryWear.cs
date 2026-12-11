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
internal sealed class GalleryWear(PenumbraIpc penumbra, GlamourerIpc glamourer, GalleryCatalog gallery)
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
    {
        if (penumbra.GetCollectionForObject(0) is not { } collection)
            return "Couldn't find your character's Penumbra collection, so nothing was put on.";

        var notes = new List<string>();
        if (penumbra.GetCurrentModSettings(collection.Id, card.Directory, card.ModName) is not { Enabled: true })
        {
            var ec = penumbra.SetModEnabled(collection.Id, card.Directory, card.ModName, true);
            if (ec is not (PenumbraApiEc.Success or PenumbraApiEc.NothingChanged))
                return $"Couldn't turn {card.ModName} on in {collection.Name} ({ec}), so nothing was put on.";

            notes.Add($"Turned {card.ModName} on in {collection.Name}.");
            gallery.Refresh(forceSettings: true);
        }

        var worn   = new List<string>();
        var failed = new List<string>();
        foreach (var (itemId, name, slot) in ItemsOf(card))
        {
            if (glamourer.SetItem(0, slot, itemId) is { } why)
                failed.Add($"{name}: {why}");
            else
                worn.Add(name);
        }

        Trace.Write($"Wear {card.Directory} ({card.Slot?.ToString() ?? "all"}): worn [{string.Join(", ", worn)}], failed [{string.Join("; ", failed)}].");
        var standing = gallery.StandingOf(card);
        if (worn.Count > 0 && standing.OverriddenBy.Count > 0)
            notes.Add($"{string.Join(", ", standing.OverriddenBy.Take(3).Select(o => o.Name))} has a higher priority for this, so its version shows instead.");

        var head = worn.Count > 0 ? $"Now wearing {string.Join(", ", worn)} from {card.ModName}." : $"Nothing from {card.ModName} was put on.";
        if (failed.Count > 0)
            head += $" Couldn't put on {string.Join("; ", failed)}.";
        return string.Join(" ", notes.Prepend(head));
    }
}
