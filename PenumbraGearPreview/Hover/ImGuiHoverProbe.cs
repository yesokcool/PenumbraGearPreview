using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using Dalamud.Bindings.ImGui;
using PenumbraGearPreview.Preview;

namespace PenumbraGearPreview.Hover;

/// <summary>
/// Finds out which mod row the mouse is over in Penumbra's mod list, without touching Penumbra.
/// <para>
/// All Dalamud plugins draw into one shared ImGui context. Penumbra draws each mod row as a tree leaf
/// labelled with the mod's name, inside PushID(node id) and PushID(mod index). ImGui remembers the ID of
/// the hovered item, but an ID is only a hash. ImGui's built-in ID Stack Tool can recover the ID stack
/// of the hovered item, so this class keeps that tool's query running (without its window) while the
/// mouse is over Penumbra. From the stack, the mod index is the int whose hash turns the grandparent ID
/// into the parent ID; the mod's name then has to hash the parent ID into the hovered ID.
/// </para>
/// </summary>
internal sealed unsafe class ImGuiHoverProbe
{
    private readonly ModCatalog catalog;

    // Hovered ImGui ID -> resolved mod index (or -1 if it is not a mod row). Cleared when the mod list changes.
    private readonly Dictionary<uint, int> resolved = new();
    private int catalogGeneration = -1;

    private nint lastRoot;
    private int  lastRootRead;

    public ImGuiHoverProbe(ModCatalog catalog)
        => this.catalog = catalog;

    /// <summary> Name of the root window under the mouse, for diagnostics. </summary>
    public string HoveredRootWindow { get; private set; } = string.Empty;

    /// <summary> True if the probe has resolved at least one mod row, so it is known to work with this Penumbra version. </summary>
    public bool EverMatched { get; private set; }

    /// <summary> The root window (Penumbra's main window) of the last matched mod row. </summary>
    public nint MatchedRootWindow { get; private set; }

    /// <summary> Diagnostics: the last stack the probe looked at. </summary>
    public string LastStackInfo { get; private set; } = string.Empty;

    /// <summary> Must be called inside the ImGui frame. Returns the hovered mod row, if any. </summary>
    public (string Directory, string Name)? Sample()
    {
        var ctx = ImGui.GetCurrentContext();
        if (ctx.IsNull)
            return null;

        var window = ctx.HoveredWindow;
        if (window.IsNull)
        {
            // Forget the window too, so its name is read again as soon as the mouse is back on it.
            HoveredRootWindow = string.Empty;
            lastRoot          = 0;
            return null;
        }

        // The name is read again only when the mouse moves to another window (or now and then: titles can change),
        // not every frame.
        var root = window.RootWindow;
        if ((nint)root.Handle != lastRoot || ctx.FrameCount - lastRootRead > 60)
        {
            lastRoot          = (nint)root.Handle;
            lastRootRead      = ctx.FrameCount;
            HoveredRootWindow = root.IsNull ? string.Empty : ReadName(root.Name);
        }
        if (!HoveredRootWindow.Contains("Penumbra", StringComparison.OrdinalIgnoreCase))
            return null;

        // Keep ImGui's ID Stack Tool query alive for the next frame, as if its window were open.
        ref var tool = ref ctx.DebugStackTool;
        tool.LastActiveFrame = ctx.FrameCount;

        var hoveredId = ctx.HoveredIdPreviousFrame;
        if (hoveredId == 0)
            return null;

        if (catalogGeneration != catalog.Generation)
        {
            resolved.Clear();
            catalogGeneration = catalog.Generation;
        }

        var mods = catalog.Mods;
        if (resolved.TryGetValue(hoveredId, out var known))
            return known >= 0 && known < mods.Count ? mods[known] : null;

        // The tool fills Results for the ID it is querying, one frame after we ask.
        if (tool.QueryId != hoveredId)
            return null;

        var results = tool.Results;
        var count   = results.Size;
        if (count < 3 || results.Data == null)
            return null;

        var self   = results.Data[count - 1].ID;
        var parent = results.Data[count - 2].ID;
        var grand  = results.Data[count - 3].ID;
        if (self != hoveredId)
            return null;

        var index = FindIndex(grand, parent, mods);
        if (index < 0 && catalog.Mods.Count > 0)
        {
            // Maybe a mod was added and our list is out of date.
            catalog.Refresh(true);
            mods  = catalog.Mods;
            index = FindIndex(grand, parent, mods);
        }

        LastStackInfo = $"depth {count}, self {self:X8}, parent {parent:X8}, grand {grand:X8}, index {index}";

        if (index >= 0)
        {
            // Strong check: the row label is the mod name. If Penumbra ever draws something else as the label,
            // the index match alone is still a 32-bit hash match, so accept it but note it once.
            var nameHash = ImGuiP.ImHashStr(mods[index].Name, parent);
            if (nameHash != self)
                Plugin.Log.Verbose($"Hovered row matched mod index {index} ({mods[index].Name}) but its label hash differs.");
            EverMatched       = true;
            MatchedRootWindow = (nint)root.Handle;
        }

        resolved[hoveredId] = index;
        return index >= 0 ? mods[index] : null;
    }

    private static int FindIndex(uint grand, uint parent, IReadOnlyList<(string Directory, string Name)> mods)
    {
        Span<byte> bytes = stackalloc byte[4];
        for (var i = 0; i < mods.Count; ++i)
        {
            MemoryMarshal.Write(bytes, in i);
            if (ImGuiP.ImHashData(bytes, grand) == parent)
                return i;
        }

        return -1;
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
