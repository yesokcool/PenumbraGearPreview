using System;
using System.Collections.Generic;
using System.Numerics;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Graphics.Kernel;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using PenumbraGearPreview.Preview;

namespace PenumbraGearPreview.Game;

/// <summary>
/// Everything that touches the game's own Try On ("fitting room") window.
/// Penumbra treats the Try On character as you, so it wears your collection's mods.
/// Call these on the framework thread.
/// </summary>
internal static unsafe class TryOnService
{
    private const string AddonName = "Tryon";

    private static AgentTryon* Agent
        => AgentTryon.Instance();

    public static bool IsOpen
    {
        get
        {
            var agent = Agent;
            return agent != null && agent->IsAddonShown();
        }
    }

    /// <summary> The Try On character, once it has loaded. </summary>
    public static Character* Character
    {
        get
        {
            var agent = Agent;
            if (agent == null || !agent->IsAddonShown() || !agent->CharaView.CharacterLoaded)
                return null;

            return agent->CharaView.GetCharacter();
        }
    }

    /// <summary>
    /// The Try On character whether or not the game counts it as loaded. The game clears its "loaded" flag when a slot is
    /// reloaded and only sets it again on its next rebuild, so animation and camera changes must not wait for it.
    /// </summary>
    private static Character* AnyCharacter
    {
        get
        {
            var agent = Agent;
            if (agent == null || !agent->IsAddonShown())
                return null;

            var chara = agent->CharaView.GetCharacter();
            return chara != null && chara->GameObject.DrawObject != null ? chara : null;
        }
    }

    /// <summary> Whether the Try On character has loaded. </summary>
    public static bool HasCharacter
        => Character != null;

    /// <summary> Object index of the Try On character, or -1. </summary>
    public static int CharacterObjectIndex
    {
        get
        {
            var chara = Character;
            return chara == null ? -1 : chara->GameObject.ObjectIndex;
        }
    }

    /// <summary> The texture the Try On window shows its character in. </summary>
    public static Texture* Texture
    {
        get
        {
            var agent = Agent;
            if (agent == null || !agent->IsAddonShown())
                return null;

            return agent->Texture;
        }
    }

    /// <summary> Put an item on the Try On character. Opens the Try On window if needed. </summary>
    public static bool TryOn(uint itemId)
    {
        try
        {
            return AgentTryon.TryOn(0, itemId, 0, 0, 0, false);
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning(ex, $"Try On failed for item {itemId}.");
            return false;
        }
    }

    /// <summary>
    /// The Fitting Room's own "Save/Delete Outfit" setting. While it is off, the game clears every tried-on item
    /// before adding the next one (AgentTryon function at 0x140C7CCA0 calls the clear at 0x140C7CF90);
    /// while it is on, items are added to the outfit. Callers set it around their own try-ons and put it back after.
    /// </summary>
    public static bool KeepTriedOnItems
    {
        get
        {
            var agent = Agent;
            return agent != null && agent->SaveDeleteOutfit;
        }
        set
        {
            var agent = Agent;
            if (agent != null)
                agent->SaveDeleteOutfit = value;
        }
    }

    /// <summary>
    /// True once the game has finished putting the tried-on items on the character: new items are resolved
    /// (TryOnItemsChanged) and the character has been rebuilt from them (DoUpdate).
    /// </summary>
    public static bool IsSettled
    {
        get
        {
            var agent = Agent;
            return agent != null && agent->IsAddonShown() && agent->CharaView.CharacterLoaded
             && !agent->TryOnItemsChanged && !agent->GearItemsChanged && !agent->CharaView.DoUpdate;
        }
    }

    /// <summary>
    /// The game has nothing left to do for the Try On character: no item list changes or rebuild pending, and its models
    /// and their files have finished loading. Unlike <see cref="IsSettled"/> this doesn't need the game's "loaded" flag,
    /// which stays off after a slot is reloaded.
    /// </summary>
    public static bool IsIdleAndLoaded
    {
        get
        {
            var agent = Agent;
            if (agent == null || !agent->IsAddonShown() || agent->TryOnItemsChanged || agent->GearItemsChanged || agent->CharaView.DoUpdate)
                return false;

            return ModelLoadBits is { Models: 0, Files: 0 };
        }
    }

    /// <summary>
    /// The Fitting Room's "hide other equipment" switch: when on, slots without a tried-on item are left empty
    /// instead of showing your own gear. Null when the window is closed.
    /// </summary>
    public static bool? HideOtherEquipment
    {
        get
        {
            var agent = Agent;
            return agent == null || !agent->IsAddonShown() ? null : agent->CharaView.HideOtherEquipment;
        }
    }

    /// <summary> Change the "hide other equipment" switch and rebuild the character with it. </summary>
    public static void SetHideOtherEquipment(bool hide)
    {
        var agent = Agent;
        if (agent == null || agent->CharaView.HideOtherEquipment == hide)
            return;

        // The switch lives on the agent, which stays around while the window is closed, so it can be put back then too.
        agent->CharaView.HideOtherEquipment = hide;
        if (agent->IsAddonShown())
            agent->CharaView.DoUpdate = true;
    }

    /// <summary> For the self-test: set the agent's DisplayGear flag and have it reload your gear and rebuild. </summary>
    public static bool SetDisplayGear(bool display, out bool before)
    {
        before = false;
        var agent = Agent;
        if (agent == null || !agent->IsAddonShown())
            return false;

        before                         = agent->DisplayGear;
        agent->DisplayGear             = display;
        agent->GearItemsChanged        = true;
        agent->CharaView.DoUpdate      = true;
        return true;
    }

    /// <summary> Ask the game to rebuild the Try On character from its item lists. </summary>
    public static void RequestRebuild()
    {
        var agent = Agent;
        if (agent != null && agent->IsAddonShown())
            agent->CharaView.DoUpdate = true;
    }

    /// <summary>
    /// Take every item off the Try On character and have the game dress it again from its lists.
    /// </summary>
    /// <remarks>
    /// The game's own rebuild (TryonCharaView.Update, 0x140C7B5F0) only takes the old items off when your own character
    /// is fully loaded (a check on Control_LocalPlayer's virtual function 33). While your character reloads its gear, which
    /// a mod change can cause, the new items are added on top of the old ones, so slots the new mod doesn't change keep the
    /// previous preview's gear. Doing the reset here, the way the game does it, covers that case.
    /// </remarks>
    public static bool ClearWornItems()
    {
        var agent = Agent;
        if (agent == null || !agent->IsAddonShown())
            return false;

        // UnequipGear also writes the company crest bits; keep the current ones.
        var crest = agent->CharaView.CharaView.FreeCompanyCrestBitfield;
        agent->CharaView.UnequipGear(false, true);
        agent->CharaView.CharaView.FreeCompanyCrestBitfield = crest;
        agent->CharaView.DoUpdate                           = true;
        return true;
    }

    /// <summary> Armor items the Try On character wears, as (slot index, item id); weapons and the soul crystal left out. </summary>
    public static List<(int Slot, uint ItemId)> WornArmor()
    {
        var result = new List<(int, uint)>();
        var agent  = Agent;
        if (agent == null || !agent->IsAddonShown())
            return result;

        foreach (ref readonly var item in agent->CharaView.Items)
        {
            // Slot indexes: 0 main hand, 1 off hand, 2 head ... 12 left ring, 13 soul crystal; 14 marks an empty entry.
            if (item.SlotId is < 2 or > 12 || item.ItemId == 0)
                continue;

            result.Add((item.SlotId, (item.GlamourItemId != 0 ? item.GlamourItemId : item.ItemId) % 1_000_000));
        }

        return result;
    }

    /// <summary> Item ids the Try On character is actually dressed in (the character view's own slots), or null if unreadable. </summary>
    public static HashSet<uint>? WornItemIds()
    {
        var agent = Agent;
        if (agent == null || !agent->IsAddonShown())
            return null;

        var result = new HashSet<uint>();
        foreach (ref readonly var item in agent->CharaView.Items)
        {
            if (item.ItemId != 0)
                result.Add(item.ItemId % 1_000_000);
            if (item.GlamourItemId != 0)
                result.Add(item.GlamourItemId % 1_000_000);
        }

        return result;
    }

    /// <summary>
    /// Item ids of your own gear, as the Try On window keeps it (base and glamour ids). With "hide other equipment" off,
    /// the game dresses the Try On character in these in every slot nothing is tried on in.
    /// </summary>
    public static HashSet<uint> OwnGearItemIds()
    {
        var result = new HashSet<uint>();
        var agent  = Agent;
        if (agent == null)
            return result;

        foreach (ref readonly var item in agent->GearItems)
        {
            if (item.Id != 0)
                result.Add(item.Id % 1_000_000);
            if (item.GlamourId != 0)
                result.Add(item.GlamourId % 1_000_000);
        }

        return result;
    }

    /// <summary> Everything about the Try On window's state that matters for previews, for the trace file. </summary>
    public static string DescribeState()
    {
        var agent = Agent;
        if (agent == null)
            return "no agent";
        if (!agent->IsAddonShown())
            return "Try On closed";

        var sb = new System.Text.StringBuilder();
        sb.Append($"changed={agent->TryOnItemsChanged} gearChanged={agent->GearItemsChanged} doUpdate={agent->CharaView.DoUpdate} ")
          .Append($"keep={agent->SaveDeleteOutfit} displayGear={agent->DisplayGear} hideOther={agent->CharaView.HideOtherEquipment} loaded={agent->CharaView.CharacterLoaded}");
        sb.Append(" | list:");
        foreach (ref readonly var item in agent->TryOnItems)
        {
            if (item.Id != 0)
                sb.Append($" {item.EquipSlotCategory}:{item.Id}{(item.GlamourId != 0 ? $"/{item.GlamourId}" : "")}");
        }

        sb.Append(" | own:");
        foreach (ref readonly var item in agent->GearItems)
        {
            if (item.Id != 0)
                sb.Append($" {item.EquipSlotCategory}:{item.Id}{(item.GlamourId != 0 ? $"/{item.GlamourId}" : "")}");
        }

        sb.Append(" | worn:");
        var i = 0;
        foreach (ref readonly var item in agent->CharaView.Items)
        {
            if (item.ItemId != 0 || item.GlamourItemId != 0)
                sb.Append($" {i}:{item.ItemId}{(item.GlamourItemId != 0 ? $"/{item.GlamourItemId}" : "")}");
            ++i;
        }

        var chara = Character;
        if (chara != null)
        {
            sb.Append(" | models:");
            foreach (var slot in ArmorSlots)
            {
                var model = chara->DrawData.Equipment(slot);
                sb.Append($" {slot}={model.Id}.{model.Variant}");
            }
        }

        return sb.ToString();
    }

    private static readonly DrawDataContainer.EquipmentSlot[] ArmorSlots =
    [
        DrawDataContainer.EquipmentSlot.Head,
        DrawDataContainer.EquipmentSlot.Body,
        DrawDataContainer.EquipmentSlot.Hands,
        DrawDataContainer.EquipmentSlot.Legs,
        DrawDataContainer.EquipmentSlot.Feet,
        DrawDataContainer.EquipmentSlot.Ears,
        DrawDataContainer.EquipmentSlot.Neck,
        DrawDataContainer.EquipmentSlot.Wrists,
        DrawDataContainer.EquipmentSlot.RFinger,
        DrawDataContainer.EquipmentSlot.LFinger,
    ];

    /// <summary> Ids of every item the Try On window shows as tried on (not your own gear). </summary>
    public static HashSet<uint> TriedOnItemIds()
    {
        var result = new HashSet<uint>();
        var agent  = Agent;
        if (agent == null || !agent->IsAddonShown())
            return result;

        foreach (ref readonly var item in agent->TryOnItems)
        {
            if (item.Id != 0)
                result.Add(item.Id % 1_000_000);
            if (item.GlamourId != 0)
                result.Add(item.GlamourId % 1_000_000);
        }

        return result;
    }

    /// <summary> Race (1 = Hyur ... 8 = Viera) and sex (0 = male, 1 = female) of the Try On character, or of you. </summary>
    public static (byte Race, byte Sex)? RaceAndSex
    {
        get
        {
            var chara = Character;
            if (chara == null)
                chara = (Character*)Control.GetLocalPlayer();
            if (chara == null || chara->DrawData.CustomizeData.Race == 0)
                return null;

            return (chara->DrawData.CustomizeData.Race, chara->DrawData.CustomizeData.Sex);
        }
    }

    /// <summary> Close the game's Try On window. </summary>
    public static void CloseWindow()
    {
        var agent = Agent;
        if (agent != null && agent->IsAddonShown())
            agent->Hide();
    }

    /// <summary> ActionTimeline row "normal/idle": what a character does when nothing else is playing. </summary>
    private const ushort NormalIdle = 3;

    private static nint   poseCharacter;
    private static ushort poseApplied;

    /// <summary>
    /// Make the Try On character play this looping animation instead of its idle (0 = the game's own idle).
    /// Cheap to call every frame: it only acts when the pose or the character changed.
    /// </summary>
    public static void SetPose(ushort timelineId)
    {
        var chara = AnyCharacter;
        if (chara == null)
            return;

        ref var timeline = ref chara->Timeline;
        if ((nint)chara != poseCharacter)
        {
            // A new Try On character (the window was opened again): it starts on the game's idle.
            poseCharacter = (nint)chara;
            poseApplied   = 0;
        }

        if (poseApplied == timelineId && timeline.BaseOverride == timelineId)
            return;

        // The override alone only takes over once the current loop ends; playing it switches right away.
        timeline.BaseOverride = timelineId;
        timeline.TimelineSequencer.PlayTimeline(timelineId != 0 ? timelineId : NormalIdle, null);
        poseApplied = timelineId;
    }

    /// <summary> The Try On character's animation state, for the trace file. </summary>
    public static string DescribePose()
    {
        var chara = AnyCharacter;
        if (chara == null)
            return "no character";

        ref var timeline = ref chara->Timeline;
        return $"baseOverride={timeline.BaseOverride} slot0={timeline.TimelineSequencer.GetSlotTimeline(0)} "
          + $"slot1={timeline.TimelineSequencer.GetSlotTimeline(1)}";
    }

    /// <summary> Make the Try On character load a slot's model again, so Penumbra's current files are used. </summary>
    public static bool ReloadSlot(GearSlot slot)
    {
        var chara = Character;
        if (chara == null)
            return false;

        switch (slot)
        {
            case GearSlot.Head:   ReloadArmor(chara, DrawDataContainer.EquipmentSlot.Head); break;
            case GearSlot.Body:   ReloadArmor(chara, DrawDataContainer.EquipmentSlot.Body); break;
            case GearSlot.Hands:  ReloadArmor(chara, DrawDataContainer.EquipmentSlot.Hands); break;
            case GearSlot.Legs:   ReloadArmor(chara, DrawDataContainer.EquipmentSlot.Legs); break;
            case GearSlot.Feet:   ReloadArmor(chara, DrawDataContainer.EquipmentSlot.Feet); break;
            case GearSlot.Ears:   ReloadArmor(chara, DrawDataContainer.EquipmentSlot.Ears); break;
            case GearSlot.Neck:   ReloadArmor(chara, DrawDataContainer.EquipmentSlot.Neck); break;
            case GearSlot.Wrists: ReloadArmor(chara, DrawDataContainer.EquipmentSlot.Wrists); break;
            case GearSlot.Finger:
                ReloadArmor(chara, DrawDataContainer.EquipmentSlot.RFinger);
                ReloadArmor(chara, DrawDataContainer.EquipmentSlot.LFinger);
                break;
            case GearSlot.MainHand: ReloadWeapon(chara, DrawDataContainer.WeaponSlot.MainHand); break;
            case GearSlot.OffHand:  ReloadWeapon(chara, DrawDataContainer.WeaponSlot.OffHand); break;
        }

        return true;
    }

    /// <summary> Reload every gear slot (used for mods that are not gear, like skin or body mods). </summary>
    public static bool ReloadAll()
    {
        if (Character == null)
            return false;

        foreach (var slot in Enum.GetValues<GearSlot>())
            ReloadSlot(slot);
        return true;
    }

    private static void ReloadArmor(Character* chara, DrawDataContainer.EquipmentSlot slot)
    {
        var model = chara->DrawData.Equipment(slot);
        chara->DrawData.LoadEquipment(slot, &model, true);
    }

    private static void ReloadWeapon(Character* chara, DrawDataContainer.WeaponSlot slot)
    {
        var model = chara->DrawData.Weapon(slot).ModelId;
        if (model.Id == 0)
            return;

        // Same arguments Glamourer uses: redraw even if unchanged, and don't touch the game object's stored data.
        chara->DrawData.LoadWeapon(slot, model, 1, 0, 1, 0, false);
    }

    /// <summary> Spin / tilt the Try On camera. </summary>
    public static void RotateCamera(float yaw, float pitch)
    {
        var agent = Agent;
        if (agent == null || !agent->IsAddonShown())
            return;

        agent->CharaView.CharaView.SetCameraYawAndPitch(yaw, pitch);
    }

    public static void ZoomCamera(float delta)
    {
        var agent = Agent;
        if (agent == null || !agent->IsAddonShown())
            return;

        agent->CharaView.CharaView.SetCameraDistance(delta);
    }

    /// <summary> Where the Try On camera is and what it looks at, or null while the window is closed. </summary>
    public static (Vector3 Position, Vector3 LookAt)? CameraState
    {
        get
        {
            var agent = Agent;
            if (agent == null || !agent->IsAddonShown() || agent->CharaView.CharaView.Camera == null)
                return null;

            var camera = agent->CharaView.CharaView.Camera;
            return (camera->Position, camera->LookAtVector);
        }
    }

    /// <summary>
    /// How the Try On view is turned and zoomed right now, read from the game so turning or zooming in the game's own
    /// window counts too, or null while the window is closed. Turning spins the character (0 = facing the camera);
    /// zooming changes the camera's field of view, which shows as the projection's vertical scale.
    /// </summary>
    public static (float Rotation, float Zoom)? ViewPose
    {
        get
        {
            var chara = AnyCharacter;
            var agent = Agent;
            if (chara == null || agent == null)
                return null;

            var camera = agent->CharaView.CharaView.Camera;
            if (camera == null || camera->RenderCamera == null)
                return null;

            return (chara->GameObject.Rotation, camera->RenderCamera->ProjectionMatrix.M22);
        }
    }

    /// <summary> Put the Try On camera (and character) back where the window starts them. </summary>
    public static bool ResetCamera()
    {
        var agent = Agent;
        if (agent == null || !agent->IsAddonShown())
            return false;

        agent->CharaView.CharaView.ResetPositions();
        return true;
    }

    /// <summary> The draw object's per-slot model loading bits, for working out when the character has finished loading. </summary>
    public static (uint Models, uint Files)? ModelLoadBits
    {
        get
        {
            var chara = AnyCharacter;
            if (chara == null)
                return null;

            var draw = (FFXIVClientStructs.FFXIV.Client.Graphics.Scene.CharacterBase*)chara->GameObject.DrawObject;
            return (draw->HasModelInSlotLoaded, draw->HasModelFilesInSlotLoaded);
        }
    }

    /// <summary> Size and format of the Try On render, for the trace file. </summary>
    public static string DescribeTexture()
    {
        var tex = Texture;
        return tex == null
            ? "no texture"
            : $"{tex->ActualWidth}x{tex->ActualHeight} (allocated {tex->AllocatedWidth}x{tex->AllocatedHeight}) format {tex->TextureFormat} flags {tex->Flags}";
    }

    private static AtkUnitBase* Addon
    {
        get
        {
            var manager = RaptureAtkUnitManager.Instance();
            return manager == null ? null : manager->GetAddonByName(AddonName);
        }
    }

    /// <summary> Position of the game's Try On window, if it is open. </summary>
    public static (short X, short Y)? GetNativeWindowPosition()
    {
        var addon = Addon;
        return addon == null || !addon->IsVisible ? null : (addon->X, addon->Y);
    }

    /// <summary> Whether the game's Try On window is open at this position. </summary>
    public static bool IsNativeWindowAt(short x, short y)
        => GetNativeWindowPosition() is { } pos && pos.X == x && pos.Y == y;

    /// <summary> Move the game's Try On window, if it is open. </summary>
    public static bool SetNativeWindowPosition(short x, short y)
    {
        var addon = Addon;
        if (addon == null || !addon->IsVisible)
            return false;

        addon->SetPosition(x, y);
        return true;
    }
}
