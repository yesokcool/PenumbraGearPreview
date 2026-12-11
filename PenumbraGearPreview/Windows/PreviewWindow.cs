using System;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Windowing;
using PenumbraGearPreview.Gallery;
using PenumbraGearPreview.Game;
using PenumbraGearPreview.Preview;

namespace PenumbraGearPreview.Windows;

/// <summary>
/// Shows the Try On character wearing the previewed mod, plus what the mod changes.
/// The window can be resized freely; the picture fills whatever space the details panel leaves.
/// </summary>
internal sealed unsafe class PreviewWindow : Window
{
    private readonly PreviewController controller;
    private readonly Configuration     config;
    private readonly Action            openSettings;
    private readonly Action            openGallery;
    private readonly GalleryCapture    capture;
    private readonly Ipc.PenumbraIpc   ipc;
    private readonly GalleryWear       wear;

    private static readonly Vector4 Dim    = new(0.65f, 0.65f, 0.65f, 1f);
    private static readonly Vector4 Good   = new(0.55f, 0.85f, 0.55f, 1f);
    private static readonly Vector4 Bad    = new(0.95f, 0.45f, 0.40f, 1f);
    private static readonly Vector4 Kept   = new(0.95f, 0.80f, 0.35f, 1f);

    private bool loggedTexture;

    /// <summary> Where the window and the character picture were last drawn, in screen pixels (for the self-test's snapshots). </summary>
    internal static (Vector2 Pos, Vector2 Size) LastWindowRect, LastPictureRect;

    public PreviewWindow(PreviewController controller, GalleryCapture capture, Configuration config, Ipc.PenumbraIpc ipc, GalleryWear wear,
        Action openSettings, Action openGallery)
        : base("Gear Preview###GearPreviewWindow",
            ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse)
    {
        this.controller   = controller;
        this.config       = config;
        this.openSettings = openSettings;
        this.openGallery  = openGallery;
        this.capture      = capture;
        this.ipc          = ipc;
        this.wear         = wear;
        RespectCloseHotkey = false;

        Size          = new Vector2(760, 640);
        SizeCondition = ImGuiCond.FirstUseEver;
        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(240, 240),
            MaximumSize = new Vector2(float.MaxValue, float.MaxValue),
        };
    }

    /// <summary> Closing the window with its X ends the preview. </summary>
    public override void OnClose()
    {
        if (controller.IsActive)
            controller.RequestEnd();
    }

    public override void Draw()
    {
        LastWindowRect = (ImGui.GetWindowPos(), ImGui.GetWindowSize());
        DrawHeader();

        var scale   = ImGuiHelpers.GlobalScale;
        var avail   = ImGui.GetContentRegionAvail();
        var spacing = ImGui.GetStyle().ItemSpacing;
        if (!config.ShowDetailsPanel)
        {
            DrawPictureChild(avail);
            return;
        }

        // Side by side when there is room, otherwise the details go under the picture.
        if (avail.X >= 480 * scale)
        {
            var panel = Math.Clamp(avail.X * 0.38f, 230 * scale, 380 * scale);
            DrawPictureChild(new Vector2(avail.X - panel - spacing.X, avail.Y));
            ImGui.SameLine();
            DrawDetailsChild(new Vector2(panel, avail.Y));
        }
        else
        {
            var pictureHeight = MathF.Max(avail.Y * 0.6f, 120 * scale);
            DrawPictureChild(new Vector2(avail.X, pictureHeight));
            DrawDetailsChild(new Vector2(avail.X, MathF.Max(avail.Y - pictureHeight - spacing.Y, 60 * scale)));
        }
    }

    private void DrawHeader()
    {
        var current = controller.Current;
        if (current != null)
        {
            ImGui.TextUnformatted(current.Gear.Name);
            if (current.CollectionName.Length > 0)
            {
                ImGui.SameLine();
                ImGui.TextColored(Dim, $"(on temporarily in {current.CollectionName})");
            }
        }
        else if (controller.LoneItem is { } lone)
        {
            ImGui.TextUnformatted(lone.Name);
            ImGui.SameLine();
            ImGui.TextColored(Dim, "(with your current mods)");
        }
        else if (controller.Pinned.Count > 0)
        {
            ImGui.TextUnformatted("Outfit");
        }
        else
        {
            ImGui.TextColored(Dim, "Hover a gear mod in Penumbra to preview it.");
        }

        // A small toggle for the details panel, on the right of the header line.
        var label = config.ShowDetailsPanel ? "Hide details" : "Show details";
        var width = ImGui.CalcTextSize(label).X + ImGui.GetStyle().FramePadding.X * 2;
        ImGui.SameLine(MathF.Max(ImGui.GetCursorPosX(), ImGui.GetWindowContentRegionMax().X - width));
        if (ImGui.SmallButton(label))
        {
            config.ShowDetailsPanel = !config.ShowDetailsPanel;
            config.Save();
        }
    }

    // ---- Picture ----

    private void DrawPictureChild(Vector2 size)
    {
        if (ImGui.BeginChild("##picture", size, false, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse))
            DrawCharacter(ImGui.GetContentRegionAvail());
        ImGui.EndChild();
    }

    private void DrawCharacter(Vector2 region)
    {
        var drawList = ImGui.GetWindowDrawList();
        var origin   = ImGui.GetCursorScreenPos();
        var tex      = TryOnService.Texture;
        if (tex == null || tex->D3D11ShaderResourceView == null || tex->ActualWidth == 0 || tex->ActualHeight == 0)
        {
            drawList.AddRectFilled(origin, origin + region, 0xFF201A18, 6f);
            var text = controller.IsActive ? "Waiting for the Try On window..." : "Nothing is being previewed.";
            var ts   = ImGui.CalcTextSize(text);
            drawList.AddText(origin + (region - ts) / 2, 0xFFAAAAAA, text);
            ImGui.Dummy(region);
            return;
        }

        if (!loggedTexture)
        {
            loggedTexture = true;
            Plugin.Log.Debug($"Try On texture: {tex->ActualWidth}x{tex->ActualHeight}, allocated {tex->AllocatedWidth}x{tex->AllocatedHeight}.");
        }

        var uv0 = new Vector2(Math.Clamp(config.CropLeft, 0f, 1f),  Math.Clamp(config.CropTop, 0f, 1f));
        var uv1 = new Vector2(Math.Clamp(config.CropRight, 0f, 1f), Math.Clamp(config.CropBottom, 0f, 1f));
        if (uv1.X <= uv0.X || uv1.Y <= uv0.Y)
        {
            uv0 = Vector2.Zero;
            uv1 = Vector2.One;
        }

        // Fit the picture into the space, keeping its shape, centred.
        var aspect  = tex->ActualWidth * (uv1.X - uv0.X) / (tex->ActualHeight * (uv1.Y - uv0.Y));
        var imgSize = region.X / region.Y > aspect
            ? new Vector2(region.Y * aspect, region.Y)
            : new Vector2(region.X, region.X / aspect);
        var topLeft = origin + (region - imgSize) / 2;
        LastPictureRect = (topLeft, imgSize);

        drawList.AddRectFilled(origin, origin + region, 0xFF201A18, 6f);
        drawList.AddImage(new ImTextureID(tex->D3D11ShaderResourceView), topLeft, topLeft + imgSize, uv0, uv1);

        // The whole area works as a handle: drag to turn the character, scroll to zoom.
        // The game's view takes pixels and wheel steps as they come (it turns 0.01 radian per unit and zooms about 6.5%
        // per unit by itself, measured in game), so pass them through unscaled, like the game's own Try On window.
        ImGui.InvisibleButton("##character", region);
        if (ImGui.IsItemActive() && ImGui.IsMouseDragging(ImGuiMouseButton.Left, 0f))
        {
            var delta = ImGui.GetIO().MouseDelta;
            controller.AddCameraInput(delta.X, delta.Y, 0f);
        }

        if (ImGui.IsItemHovered())
        {
            var wheel = ImGui.GetIO().MouseWheel;
            if (wheel != 0)
                controller.AddCameraInput(0f, 0f, -wheel);
            if (!ImGui.IsItemActive())
                ImGui.SetTooltip("Drag to turn, scroll to zoom.");
        }

        if (controller.IsDressing)
            drawList.AddText(origin + new Vector2(8, 6), 0xFFCCCCCC, "Putting on items...");
    }

    // ---- Details ----

    private void DrawDetailsChild(Vector2 size)
    {
        if (ImGui.BeginChild("##details", size, false))
        {
            var current = controller.Current;
            DrawItems(current);
            DrawOutfit(current);
            DrawPose();
            DrawButtons();

            if (controller.Status.Length > 0)
            {
                ImGui.Spacing();
                ImGui.PushTextWrapPos(0f);
                ImGui.TextColored(controller.StatusIsError ? Bad : Dim, controller.Status);
                ImGui.PopTextWrapPos();
            }

            DrawGalleryStatus();
        }

        ImGui.EndChild();
    }

    private void DrawGalleryStatus()
    {
        if (capture.Status.Length == 0 && !controller.ViewTurned)
            return;

        ImGui.Spacing();
        if (capture.Status.Length > 0)
        {
            ImGui.PushTextWrapPos(0f);
            ImGui.TextColored(capture.StatusKind switch
            {
                StatusKind.Good    => Good,
                StatusKind.Warning => Kept,
                _                  => Dim,
            }, capture.Status);
            ImGui.PopTextWrapPos();
        }

        if (!controller.ViewTurned)
            return;

        if (ImGui.SmallButton("Reset view"))
            controller.ResetView();
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Turn the character back to face the camera at the starting zoom.\nGallery pictures are only taken from that view, so they all match.");
    }

    private void DrawItems(ActiveMod? current)
    {
        if (current == null)
            return;

        var gear = current.Gear;
        if (gear.Items.Count > 0)
        {
            ImGui.PushTextWrapPos(0f);
            ImGui.TextColored(Dim, gear.Items.Count == 1
                ? "Changes this item:"
                : $"Changes {gear.Items.Count} items:");
            ImGui.PopTextWrapPos();

            var lineH    = ImGui.GetTextLineHeight() + 4;
            var canWear  = wear.Available && !controller.GalleryScanRunning;
            var equipW   = canWear ? ImGui.CalcTextSize("Equip").X + ImGui.GetStyle().FramePadding.X * 2 + ImGui.GetStyle().ItemSpacing.X : 0;
            foreach (var group in gear.Items.GroupBy(i => i.Slot))
            {
                ImGui.Spacing();
                ImGui.TextColored(Dim, SlotName(group.Key));
                foreach (var item in group)
                {
                    var shown = controller.ShownItems.Contains(item);
                    if (item.IconId > 0)
                    {
                        var icon = Plugin.Textures.GetFromGameIcon(new GameIconLookup(item.IconId)).GetWrapOrEmpty();
                        ImGui.Image(icon.Handle, new Vector2(lineH, lineH));
                        ImGui.SameLine();
                    }

                    if (shown)
                        ImGui.PushStyleColor(ImGuiCol.Text, Good);
                    // The name fills the row up to the Equip button.
                    if (ImGui.Selectable($"{item.Name}##{item.ItemId}", shown, ImGuiSelectableFlags.None,
                            new Vector2(MathF.Max(ImGui.GetContentRegionAvail().X - equipW, 1), 0)))
                        controller.RequestItem(gear.Directory, gear.Name, item.ItemId, PreviewSource.Window);
                    if (shown)
                        ImGui.PopStyleColor();

                    if (ImGui.IsItemHovered())
                        ImGui.SetTooltip($"{item.TypeName}, item {item.ItemId}\n{(shown ? "Shown in the preview now." : "Click to show this one in the preview.")}");

                    if (!canWear)
                        continue;

                    ImGui.SameLine();
                    if (ImGui.SmallButton($"Equip##{item.ItemId}"))
                        Plugin.Chat.Print(wear.Wear(gear, item), "Gear Preview");
                    if (ImGui.IsItemHovered())
                        ImGui.SetTooltip($"Put {item.Name} on your character with Glamourer, and turn {gear.Name} on in your collection if it's off.");
                }
            }
        }

        if (gear.OtherThings.Count > 0)
        {
            ImGui.Spacing();
            var shownOther = string.Join(", ", gear.OtherThings.Take(6));
            if (gear.OtherThings.Count > 6)
                shownOther += $", +{gear.OtherThings.Count - 6} more";
            ImGui.TextColored(Dim, gear.Items.Count > 0 ? "Also changes:" : "Changes:");
            ImGui.PushTextWrapPos(0f);
            ImGui.TextUnformatted(shownOther);
            ImGui.PopTextWrapPos();
        }

        if (!gear.HasGear)
        {
            if (ImGui.Button("Preview anyway"))
                controller.RequestForced(gear.Directory, gear.Name);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(
                    "Turn the mod on temporarily and reload every slot of the Try On character.\n"
                  + "Works for body/skin texture mods; face and hair changes may not show.\n"
                  + "The Try On window has to be open (try anything on first).");
        }
    }

    private void DrawOutfit(ActiveMod? current)
    {
        ImGui.Spacing();
        ImGui.Separator();

        if (controller.Pinned.Count > 0)
        {
            ImGui.TextColored(Kept, "Outfit: kept on while you preview others");
            foreach (var mod in controller.Pinned.ToList())
            {
                if (ImGui.SmallButton($"x##unpin{mod.Gear.Directory}"))
                    controller.Unpin(mod.Gear.Directory);
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("Stop keeping this mod on.");
                ImGui.SameLine();
                ImGui.TextUnformatted(mod.Gear.Name);
            }

            if (ImGui.SmallButton("Clear outfit"))
                controller.UnpinAll();
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Stop keeping all of these on. The next mod you preview starts from scratch again.");
        }

        if (current is { Collection: var c } && c != Guid.Empty && current.Gear.HasGear && !controller.IsPinned(current.Gear.Directory))
        {
            if (ImGui.Button(controller.Pinned.Count > 0 ? "Add to outfit" : "Start an outfit with this"))
                controller.Pin();
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(
                    "Keep this mod on while you preview other mods, to put together an outfit.\n"
                  + "Without this, every mod you preview starts from scratch.\n"
                  + "Still temporary: nothing is saved.");
        }
    }

    private void DrawPose()
    {
        ImGui.Spacing();
        // While the gallery takes pictures it uses its own pose and settings (yours stay as they are), so show those, locked.
        var scanning = controller.GalleryScanRunning;
        ImGui.BeginDisabled(scanning);
        ImGui.SetNextItemWidth(MathF.Max(ImGui.GetContentRegionAvail().X - ImGui.CalcTextSize("Pose").X - ImGui.GetStyle().ItemInnerSpacing.X, 80));
        if (ImGui.BeginCombo("Pose", Poses.NameOf(controller.Pose)))
        {
            foreach (var pose in Poses.All)
            {
                if (ImGui.Selectable($"{pose.Name}##{pose.TimelineId}", pose.TimelineId == config.PoseTimelineId))
                {
                    config.PoseTimelineId = pose.TimelineId;
                    config.Save();
                }
            }

            ImGui.EndCombo();
        }

        ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip(scanning ? ScanLockedTip : "What the Try On character does while you look. Experimental.");
    }

    private const string ScanLockedTip = "The gallery is taking pictures: it uses the default pose, only the mod's gear and only this mod\n"
      + "until it's done. Your own settings are kept for afterwards.";

    private void DrawButtons()
    {
        var scanning = controller.GalleryScanRunning;
        ImGui.BeginDisabled(scanning);
        var hideOther = controller.HideOtherGear;
        if (ImGui.Checkbox("Only show the mod's gear", ref hideOther))
        {
            config.HideOtherGear = hideOther;
            config.Save();
        }

        ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip(scanning
                ? ScanLockedTip
                : "Leave the slots the mod doesn't change empty, instead of showing your own gear there.\n"
              + "Uses the Fitting Room's own \"hide other equipment\"; your setting is put back when the preview ends.");

        ImGui.BeginDisabled(scanning);
        var turnOff = controller.TurnOffConflictingMods;
        if (ImGui.Checkbox("Only show this mod", ref turnOff))
        {
            config.TurnOffConflictingMods = turnOff;
            config.Save();
            controller.RequestConflictUpdate();
        }

        ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip(scanning
                ? ScanLockedTip
                : "Turn off your other enabled mods that change the same gear while previewing (also for mods kept\n"
              + "for an outfit), so their files don't mix into the preview. They are turned back on when you preview\n"
              + "something else. Mods another plugin has a temporary setting on (Glamourer, for example) are left alone.");

        var turnedOff = controller.TurnedOffMods.ToList();
        if (turnedOff.Count > 0)
        {
            ImGui.PushTextWrapPos(0);
            ImGui.TextDisabled($"Turned off for now: {string.Join(", ", turnedOff)}");
            ImGui.PopTextWrapPos();
        }

        if (controller.LeftAloneMods.Count > 0)
        {
            ImGui.PushTextWrapPos(0);
            ImGui.TextColored(Kept, $"Left on, another plugin controls them (may mix in): {string.Join(", ", controller.LeftAloneMods)}");
            ImGui.PopTextWrapPos();
        }

        ImGui.Spacing();
        if (ImGui.Button("Refresh"))
            controller.RequestRefresh();
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Dress the character again from scratch and reload every slot.");

        SameLineIfFits("End preview");
        if (ImGui.Button("End preview"))
            controller.RequestEnd();
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Turn every previewed mod back to how it was.");

        if (controller.Current is { } current)
        {
            SameLineIfFits("Open in Penumbra");
            if (ImGui.Button("Open in Penumbra"))
                ipc.OpenMod(current.Gear.Directory, current.Gear.Name);
        }

        SameLineIfFits("Gallery");
        if (ImGui.Button("Gallery"))
            openGallery();
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Browse your gear mods by slot, with the pictures taken while previewing.");

        SameLineIfFits("Settings");
        if (ImGui.Button("Settings"))
            openSettings();
    }

    /// <summary> Put the next button on the same line as the last one if it fits there, else on a new line. </summary>
    private static void SameLineIfFits(string label)
    {
        var style   = ImGui.GetStyle();
        var width   = ImGui.CalcTextSize(label).X + style.FramePadding.X * 2;
        var lastEnd = ImGui.GetItemRectMax().X - ImGui.GetWindowPos().X;
        if (lastEnd + style.ItemSpacing.X + width <= ImGui.GetWindowContentRegionMax().X)
            ImGui.SameLine();
    }

    private static string SlotName(GearSlot slot)
        => slot switch
        {
            GearSlot.MainHand => "Main hand",
            GearSlot.OffHand  => "Off hand",
            GearSlot.Finger   => "Rings",
            _                 => slot.ToString(),
        };
}
