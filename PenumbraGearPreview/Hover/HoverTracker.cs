using System;
using System.Linq;
using System.Text;
using Dalamud.Bindings.ImGui;
using Penumbra.Api.Enums;
using PenumbraGearPreview.Ipc;
using PenumbraGearPreview.Preview;

namespace PenumbraGearPreview.Hover;

/// <summary>
/// Watches Penumbra's UI each frame (hovered mod row, selected mod, hovered changed item, window open)
/// and turns that into preview requests, with a short hover delay so sweeping the mouse over the list is cheap.
/// </summary>
internal sealed unsafe class HoverTracker : IDisposable
{
    private readonly PenumbraIpc       ipc;
    private readonly ModCatalog        catalog;
    private readonly PreviewController controller;
    private readonly Configuration     config;
    private readonly ImGuiHoverProbe   probe;

    // Selected mod, from Penumbra's PreSettingsTabBarDraw event.
    private string? selectedDirectory;
    private int     selectedFrame = -100;
    private string? lastSelectionHandled;

    // Hovered changed item, from Penumbra's ChangedItemTooltip event.
    private uint hoveredItemId;
    private int  hoveredItemFrame = -100;

    // Hover debounce.
    private string   candidateKey = string.Empty;
    private DateTime candidateSince;
    private string   lastRequestedKey = string.Empty;

    // Penumbra main window tracking.
    private ImGuiWindow* penumbraWindow;
    private bool         penumbraWasOpen;
    private int          penumbraClosedFrames;
    private DateTime     nextWindowSearch = DateTime.MinValue;

    private int frame;

    public HoverTracker(PenumbraIpc ipc, ModCatalog catalog, PreviewController controller, Configuration config)
    {
        this.ipc        = ipc;
        this.catalog    = catalog;
        this.controller = controller;
        this.config     = config;
        probe           = new ImGuiHoverProbe(catalog);

        ipc.SelectedModDrawn    += OnSelectedModDrawn;
        ipc.ChangedItemHovered  += OnChangedItemHovered;
        ipc.PenumbraDisposed    += OnPenumbraDisposed;
    }

    public ImGuiHoverProbe Probe
        => probe;

    /// <summary> The mod row under the mouse right now, if any. </summary>
    public (string Directory, string Name)? HoveredMod { get; private set; }

    public bool PenumbraWindowOpen
        => penumbraWasOpen;

    public void Dispose()
    {
        ipc.SelectedModDrawn   -= OnSelectedModDrawn;
        ipc.ChangedItemHovered -= OnChangedItemHovered;
        ipc.PenumbraDisposed   -= OnPenumbraDisposed;
    }

    private void OnSelectedModDrawn(string directory)
    {
        var now = ImGui.GetFrameCount();
        // First draw after the panel appeared (Penumbra just opened): remember it, but don't preview.
        if (now - selectedFrame > 10)
            lastSelectionHandled = directory;

        selectedDirectory = directory;
        selectedFrame     = now;
    }

    private void OnChangedItemHovered(ChangedItemType type, uint id)
    {
        if (type is not (ChangedItemType.Item or ChangedItemType.ItemOffhand) || id == 0)
            return;

        hoveredItemId    = id;
        hoveredItemFrame = ImGui.GetFrameCount();
    }

    private void OnPenumbraDisposed()
    {
        penumbraWindow  = null;
        penumbraWasOpen = false;
        HoveredMod      = null;
    }

    /// <summary> Call once per frame from UiBuilder.Draw. </summary>
    public void Draw()
    {
        frame = ImGui.GetFrameCount();
        if (!config.Enabled || !ipc.Available)
        {
            HoveredMod = null;
            return;
        }

        TrackPenumbraWindow();

        HoveredMod = probe.Sample();

        var modifierHeld = config.HoverModifier switch
        {
            ModifierRequirement.Shift => ImGui.GetIO().KeyShift,
            ModifierRequirement.Ctrl  => ImGui.GetIO().KeyCtrl,
            ModifierRequirement.Alt   => ImGui.GetIO().KeyAlt,
            _                         => true,
        };

        // 1. Hovered mod row, or hovered changed item: previewed after a short rest.
        string     key  = string.Empty;
        Action?    fire = null;
        if (config.PreviewOnHover && modifierHeld && HoveredMod is { } mod)
        {
            key  = "M:" + mod.Directory;
            fire = () => controller.RequestMod(mod.Directory, mod.Name, PreviewSource.Hover);
        }
        else if (config.PreviewOnChangedItemHover && modifierHeld && frame - hoveredItemFrame <= 1)
        {
            var itemId   = hoveredItemId;
            var modDir   = string.Empty;
            var modName  = string.Empty;
            // In a mod's own Changed Items tab, the item belongs to the selected mod.
            if (frame - selectedFrame <= 1 && selectedDirectory != null && catalog.NameOf(selectedDirectory) is { } selName
             && catalog.GetGear(selectedDirectory, selName).Items.Any(i => i.ItemId == itemId))
            {
                modDir  = selectedDirectory;
                modName = selName;
            }

            key  = $"I:{modDir}:{itemId}";
            fire = () => controller.RequestItem(modDir, modName, itemId, PreviewSource.ChangedItem);
        }

        var now = DateTime.UtcNow;
        if (key != candidateKey)
        {
            candidateKey   = key;
            candidateSince = now;
        }

        if (fire != null && key != lastRequestedKey && (now - candidateSince).TotalMilliseconds >= config.HoverDelayMs)
        {
            lastRequestedKey = key;
            Trace.Write($"Hover settled on {key}{(key.StartsWith("M:", StringComparison.Ordinal) && controller.IsShowing(key[2..]) ? " (already showing)" : "")}");
            if (!(key.StartsWith("M:", StringComparison.Ordinal) && controller.IsShowing(key[2..])))
                fire();
        }

        // Moving off a row allows hovering the same row again later to re-preview it.
        if (fire == null)
            lastRequestedKey = string.Empty;

        // 2. Selection change (a click in the mod list): previewed right away.
        if (config.PreviewOnSelect && frame - selectedFrame <= 1 && selectedDirectory != null && selectedDirectory != lastSelectionHandled)
        {
            lastSelectionHandled = selectedDirectory;
            if (!controller.IsShowing(selectedDirectory) && catalog.NameOf(selectedDirectory) is { } name)
            {
                Trace.Write($"Selected in Penumbra: {name}");
                controller.RequestMod(selectedDirectory, name, PreviewSource.Selection);
                lastRequestedKey = "M:" + selectedDirectory;
            }
        }
    }

    /// <summary> Notice Penumbra's main window closing, so the preview can end with it. </summary>
    private void TrackPenumbraWindow()
    {
        var ctx = ImGui.GetCurrentContext();
        if (ctx.IsNull)
            return;

        // Best source: the root window of a mod row the probe has matched. Before that, look the window up by name.
        if (probe.MatchedRootWindow != 0)
        {
            penumbraWindow = (ImGuiWindow*)probe.MatchedRootWindow;
        }
        else if (penumbraWindow == null && DateTime.UtcNow >= nextWindowSearch)
        {
            nextWindowSearch = DateTime.UtcNow.AddSeconds(1);
            var windows = ctx.Windows;
            for (var i = 0; i < windows.Size; ++i)
            {
                var w = windows.Data[i];
                if (w.IsNull || (w.Flags & ImGuiWindowFlags.ChildWindow) != 0)
                    continue;

                if (ReadName(w.Name).Contains("###PenumbraConfigWindow", StringComparison.Ordinal))
                {
                    penumbraWindow = w.Handle;
                    break;
                }
            }
        }

        if (penumbraWindow == null)
            return;

        var open = penumbraWindow->WasActive != 0 || penumbraWindow->Active != 0;
        if (open)
        {
            penumbraWasOpen      = true;
            penumbraClosedFrames = 0;
            return;
        }

        if (penumbraWasOpen && ++penumbraClosedFrames > 5)
        {
            penumbraWasOpen = false;
            controller.OnPenumbraWindowClosed();
        }
    }

    private static string ReadName(byte* name)
    {
        if (name == null)
            return string.Empty;

        var length = 0;
        while (length < 512 && name[length] != 0)
            ++length;
        return Encoding.UTF8.GetString(name, length);
    }
}
