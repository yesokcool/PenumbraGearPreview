using System;
using System.Collections.Generic;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using PenumbraGearPreview.Preview;

namespace PenumbraGearPreview.Ipc;

/// <summary> Glamourer's "put this item on" call. Label and types match Glamourer.Api 1.7 (Glamourer.SetItem.V3). </summary>
internal sealed class GlamourerIpc
{
    // ApplyFlag.Once: like a change made in Glamourer's own window, not forced on like automation.
    private const ulong ApplyOnce = 1;

    // No dyes, the way the gallery pictures show the item.
    private static readonly IReadOnlyList<byte> NoDyes = [0, 0];

    private readonly ICallGateSubscriber<int, byte, ulong, IReadOnlyList<byte>, uint, ulong, int> setItem;

    public GlamourerIpc(IDalamudPluginInterface pi)
        => setItem = pi.GetIpcSubscriber<int, byte, ulong, IReadOnlyList<byte>, uint, ulong, int>("Glamourer.SetItem.V3");

    /// <summary> Glamourer is loaded and offers the call. </summary>
    public bool Available
    {
        get
        {
            try
            {
                return setItem.HasFunction;
            }
            catch
            {
                return false;
            }
        }
    }

    /// <summary> Puts an item on a game object (0 = your character). Null when it worked, else why not. </summary>
    public string? SetItem(int objectIndex, GearSlot slot, uint itemId)
    {
        try
        {
            return setItem.InvokeFunc(objectIndex, ApiSlot(slot), itemId, NoDyes, 0, ApplyOnce) switch
            {
                0 or 1 => null, // Success, NothingDone (already wearing it)
                2      => "your character isn't there",
                3      => "your character isn't a normal character right now",
                5      => slot is GearSlot.MainHand or GearSlot.OffHand
                    ? "it's a weapon your current class can't hold"
                    : "Glamourer doesn't accept that item there",
                6      => "another plugin has locked your look",
                var ec => $"Glamourer answered {ec}",
            };
        }
        catch (Exception ex)
        {
            Plugin.Log.Debug(ex, $"Glamourer SetItem failed for item {itemId}.");
            return "Glamourer couldn't be reached";
        }
    }

    // Glamourer.Api ApiEquipSlot values.
    private static byte ApiSlot(GearSlot slot)
        => slot switch
        {
            GearSlot.MainHand => 1,
            GearSlot.OffHand  => 2,
            GearSlot.Head     => 3,
            GearSlot.Body     => 4,
            GearSlot.Hands    => 5,
            GearSlot.Legs     => 7,
            GearSlot.Feet     => 8,
            GearSlot.Ears     => 9,
            GearSlot.Neck     => 10,
            GearSlot.Wrists   => 11,
            GearSlot.Finger   => 12, // right ring
            _                 => 0,
        };
}
