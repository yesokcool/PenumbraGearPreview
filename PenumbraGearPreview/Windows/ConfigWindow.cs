using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
using PenumbraGearPreview.Hover;
using PenumbraGearPreview.Ipc;
using PenumbraGearPreview.Preview;

namespace PenumbraGearPreview.Windows;

internal sealed class ConfigWindow : Window
{
    private readonly Configuration     config;
    private readonly PenumbraIpc       ipc;
    private readonly HoverTracker      tracker;
    private readonly PreviewController controller;
    private readonly Action            showPreview;
    private readonly Action            showGallery;

    private static readonly Vector4 Dim = new(0.65f, 0.65f, 0.65f, 1f);

    public ConfigWindow(Configuration config, PenumbraIpc ipc, HoverTracker tracker, PreviewController controller, Action showPreview,
        Action showGallery)
        : base("Gear Preview Settings###GearPreviewSettings")
    {
        this.config      = config;
        this.ipc         = ipc;
        this.tracker     = tracker;
        this.controller  = controller;
        this.showPreview = showPreview;
        this.showGallery = showGallery;
        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(420, 300),
            MaximumSize = new Vector2(900, 1200),
        };
    }

    public override void Draw()
    {
        var changed = false;

        var enabled = config.Enabled;
        if (ImGui.Checkbox("Enabled", ref enabled))
        {
            config.Enabled = enabled;
            changed        = true;
            if (!enabled)
                controller.RequestEnd();
        }

        ImGui.Separator();
        ImGui.TextColored(Dim, "What starts a preview");

        var hover = config.PreviewOnHover;
        if (ImGui.Checkbox("Hovering a mod in Penumbra's mod list", ref hover))
        {
            config.PreviewOnHover = hover;
            changed               = true;
        }

        var select = config.PreviewOnSelect;
        if (ImGui.Checkbox("Selecting (clicking) a mod", ref select))
        {
            config.PreviewOnSelect = select;
            changed                = true;
        }

        var item = config.PreviewOnChangedItemHover;
        if (ImGui.Checkbox("Hovering an item in a Changed Items list", ref item))
        {
            config.PreviewOnChangedItemHover = item;
            changed                          = true;
        }

        var delay = config.HoverDelayMs;
        ImGui.SetNextItemWidth(200);
        if (ImGui.SliderInt("Hover delay (ms)", ref delay, 0, 1500))
        {
            config.HoverDelayMs = delay;
            changed             = true;
        }

        ImGui.SetNextItemWidth(200);
        if (ImGui.BeginCombo("Only while holding", config.HoverModifier.ToString()))
        {
            foreach (var m in Enum.GetValues<ModifierRequirement>())
            {
                if (ImGui.Selectable(m == ModifierRequirement.None ? "None (always)" : m.ToString(), m == config.HoverModifier))
                {
                    config.HoverModifier = m;
                    changed              = true;
                }
            }

            ImGui.EndCombo();
        }

        ImGui.Separator();
        ImGui.TextColored(Dim, "Preview");

        var everySlot = config.TryOnEverySlot;
        if (ImGui.Checkbox("Try on every slot the mod changes (turn off to only try on one item)", ref everySlot))
        {
            config.TryOnEverySlot = everySlot;
            changed               = true;
        }

        var hideOther = config.HideOtherGear;
        if (ImGui.Checkbox("Only show the mod's gear (leave other slots empty instead of showing your own gear)", ref hideOther))
        {
            config.HideOtherGear = hideOther;
            changed              = true;
        }

        var turnOff = config.TurnOffConflictingMods;
        if (ImGui.Checkbox("Turn off my other mods that change the same gear while previewing", ref turnOff))
        {
            config.TurnOffConflictingMods = turnOff;
            changed                       = true;
            controller.RequestConflictUpdate();
        }

        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Otherwise an enabled mod that changes the same item can mix its files into the preview.\n"
              + "Only temporary: they are turned back on as soon as you preview something else or the preview ends.");

        var showWindow = config.ShowPreviewWindow;
        if (ImGui.Checkbox("Show the character in Gear Preview's own window", ref showWindow))
        {
            config.ShowPreviewWindow = showWindow;
            changed                  = true;
        }

        if (!config.ShowPreviewWindow)
            ImGui.BeginDisabled();
        var hide = config.HideGameTryOnWindow;
        if (ImGui.Checkbox("Move the game's Try On window off-screen while previewing", ref hide))
        {
            config.HideGameTryOnWindow = hide;
            changed                    = true;
        }

        if (!config.ShowPreviewWindow)
            ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip("The game's Try On window has to stay open for the picture to update, so it is moved out of sight instead of closed.\nIt is put back when the preview ends.");

        ImGui.TextColored(Dim, "Resize the Gear Preview window by dragging its edges; the picture scales with it.");

        if (ImGui.TreeNode("Picture crop"))
        {
            var l = config.CropLeft;
            var t = config.CropTop;
            var r = config.CropRight;
            var b = config.CropBottom;
            ImGui.SetNextItemWidth(200);
            changed |= ImGui.SliderFloat("Left", ref l, 0f, 0.9f);
            ImGui.SetNextItemWidth(200);
            changed |= ImGui.SliderFloat("Top", ref t, 0f, 0.9f);
            ImGui.SetNextItemWidth(200);
            changed |= ImGui.SliderFloat("Right", ref r, 0.1f, 1f);
            ImGui.SetNextItemWidth(200);
            changed |= ImGui.SliderFloat("Bottom", ref b, 0.1f, 1f);
            (config.CropLeft, config.CropTop, config.CropRight, config.CropBottom) = (l, t, r, b);
            if (ImGui.Button("Reset crop"))
            {
                (config.CropLeft, config.CropTop, config.CropRight, config.CropBottom) = (0f, 0f, 1f, 1f);
                changed = true;
            }

            ImGui.TreePop();
        }

        var endWithPenumbra = config.EndWhenPenumbraCloses;
        if (ImGui.Checkbox("End the preview when Penumbra's window closes", ref endWithPenumbra))
        {
            config.EndWhenPenumbraCloses = endWithPenumbra;
            changed                      = true;
        }

        if (ImGui.Button("Open preview window"))
            showPreview();
        ImGui.SameLine();
        if (ImGui.Button("End preview now"))
            controller.RequestEnd();

        ImGui.Separator();
        ImGui.TextColored(Dim, "Gallery");

        var autoCapture = config.GalleryAutoCapture;
        if (ImGui.Checkbox("Take a picture for the gallery whenever a preview has loaded", ref autoCapture))
        {
            config.GalleryAutoCapture = autoCapture;
            changed                   = true;
        }

        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Only when the gallery doesn't have an up-to-date picture of it yet. Pictures are taken from the Try On render\n"
              + "itself (no screenshot), with only the mod's gear shown, in the default pose and view, so they all match.");

        var pictureDelay = config.GalleryPictureDelayMs;
        ImGui.SetNextItemWidth(200);
        if (ImGui.SliderInt("Wait before the picture (ms)", ref pictureDelay, 0, 3000))
        {
            config.GalleryPictureDelayMs = pictureDelay;
            changed                      = true;
        }

        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("How long the character has to sit fully loaded before its picture is taken.\nRaise it if pictures show blurry or missing textures.");

        var glamourerStars = config.GalleryShowGlamourerFavorites;
        if (ImGui.Checkbox("Glamourer favorites in the gallery", ref glamourerStars))
        {
            config.GalleryShowGlamourerFavorites = glamourerStars;
            changed                              = true;
        }

        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Adds a \"Glamourer favorites\" filter to the gallery, for items you starred in Glamourer.");

        if (ImGui.Button("Open gallery"))
            showGallery();

        ImGui.Separator();
        if (ImGui.CollapsingHeader("Status"))
        {
            ImGui.TextUnformatted(ipc.Available
                ? $"Penumbra API {ipc.Version.Breaking}.{ipc.Version.Features}: connected"
                : "Penumbra: not available");
            ImGui.TextUnformatted($"Penumbra window open: {tracker.PenumbraWindowOpen}");
            ImGui.TextUnformatted($"Hover detection working: {(tracker.Probe.EverMatched ? "yes" : "not seen yet (hover a mod)")}");
            ImGui.TextUnformatted($"Window under mouse: {tracker.Probe.HoveredRootWindow}");
            ImGui.TextUnformatted($"Hovered mod: {(tracker.HoveredMod is { } m ? m.Name : "-")}");
            ImGui.TextColored(Dim, tracker.Probe.LastStackInfo);
        }

        if (changed)
            config.Save();
    }
}
