using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Windowing;
using PenumbraGearPreview.Gallery;
using PenumbraGearPreview.Ipc;
using PenumbraGearPreview.Preview;

namespace PenumbraGearPreview.Windows;

/// <summary>
/// Browse every gear mod by slot, with the pictures taken while previewing. Click a card to preview it live.
/// Badges say when a mod is off, overridden in game by another mod, starred in Glamourer, or when its picture is out of date.
/// </summary>
internal sealed class GalleryWindow : Window
{
    private enum SortOrder
    {
        ModName,
        ItemName,
        NewestPicture,
    }

    private static readonly Vector4 Dim     = new(0.65f, 0.65f, 0.65f, 1f);
    private static readonly Vector4 Warn    = new(0.98f, 0.62f, 0.25f, 1f);
    private static readonly Vector4 Caution = new(0.95f, 0.85f, 0.35f, 1f);
    private static readonly Vector4 Good    = new(0.55f, 0.85f, 0.55f, 1f);
    private static readonly Vector4 Gold    = new(1.00f, 0.82f, 0.25f, 1f);
    private static readonly Vector4 GlamourerGold = new(0.80f, 0.70f, 0.45f, 0.85f);
    private static readonly Vector4 DimFaint      = new(0.65f, 0.65f, 0.65f, 0.55f);

    private const uint CardBack      = 0xFF2A2522;
    private const uint CardBackHover = 0xFF3C3530;
    private const uint PictureBack   = 0xFF1C1816;

    /// <summary>
    /// Part of the full-body picture each slot zooms to: centre (X across, Y down) and height, as fractions of the picture.
    /// Measured on the pictures (576×960, character facing the camera). Rings go on the character's right hand, which is
    /// on the picture's left; gloves and bracelets need both hands and the forearms.
    /// </summary>
    private static readonly Dictionary<GearSlot, (float X, float Y, float Height)> Zones = new()
    {
        [GearSlot.Head]   = (0.50f, 0.17f, 0.26f),
        [GearSlot.Ears]   = (0.50f, 0.17f, 0.20f),
        [GearSlot.Neck]   = (0.50f, 0.24f, 0.22f),
        [GearSlot.Body]   = (0.50f, 0.41f, 0.44f),
        [GearSlot.Hands]  = (0.47f, 0.50f, 0.46f),
        [GearSlot.Wrists] = (0.47f, 0.45f, 0.50f),
        [GearSlot.Finger] = (0.245f, 0.535f, 0.17f),
        [GearSlot.Legs]   = (0.50f, 0.64f, 0.56f),
        [GearSlot.Feet]   = (0.50f, 0.84f, 0.36f),
    };

    private static readonly GearSlot[] SlotOrder =
    [
        GearSlot.Head, GearSlot.Body, GearSlot.Hands, GearSlot.Legs, GearSlot.Feet,
        GearSlot.Ears, GearSlot.Neck, GearSlot.Wrists, GearSlot.Finger, GearSlot.MainHand, GearSlot.OffHand,
    ];

    private readonly GalleryCatalog    gallery;
    private readonly GalleryCapture    capture;
    private readonly GalleryStore      store;
    private readonly PreviewController controller;
    private readonly PenumbraIpc       ipc;
    private readonly Configuration     config;
    private readonly GalleryWear       wear;
    private readonly Action            showPreview;

    private string    search = string.Empty;
    private GearSlot? tab;
    private bool      favoritesTab;
    private SortOrder sort = SortOrder.ModName;

    private List<GalleryCard> view = [];
    private string            viewKey = string.Empty;

    // The listed mods without a picture, for "Take missing pictures" (see DrawPictureBar).
    private List<(string Directory, string ModName)> missing = [];
    private int                                      skipped;
    private (string ViewKey, int StoreVersion)        missingFor;
    private DateTime                                 missingCounted;

    // Card names cut to fit, by text, width and font size (measuring them every frame was most of a card's drawing).
    private readonly Dictionary<(string Text, int Width, float Font), string> ellipsized = [];

    /// <summary> Where the window was last drawn, in screen pixels (for the self-test's snapshots). </summary>
    internal static (Vector2 Pos, Vector2 Size) LastWindowRect;

    /// <summary> For the self-test: switch tab (null = whole mods, or the favorites) and search. </summary>
    internal void SetView(GearSlot? slot, string text, bool favorites = false)
    {
        tab          = favorites ? null : slot;
        favoritesTab = favorites;
        search       = text;
        tabRequested = true;
    }

    /// <summary> For the self-test: the cards the grid shows now. </summary>
    internal IReadOnlyList<GalleryCard> ViewCards
        => view;

    /// <summary> Which tab's card size applies: "Mods", "Favorites", or the slot's name. </summary>
    internal string SizeKey
        => favoritesTab ? "Favorites" : tab?.ToString() ?? "Mods";

    /// <summary> The open tab's card size (unscaled), or the shared one if the tab has none of its own yet. </summary>
    internal float CardWidth
        => config.GalleryCardWidths.TryGetValue(SizeKey, out var width) ? width : config.GalleryCardWidth;

    private bool tabRequested;

    public GalleryWindow(GalleryCatalog gallery, GalleryCapture capture, GalleryStore store, PreviewController controller, PenumbraIpc ipc,
        Configuration config, GalleryWear wear, Action showPreview)
        : base("Gear Gallery###GearPreviewGallery")
    {
        this.gallery     = gallery;
        this.capture     = capture;
        this.store       = store;
        this.controller  = controller;
        this.ipc         = ipc;
        this.config      = config;
        this.wear        = wear;
        this.showPreview = showPreview;

        Size          = new Vector2(980, 720);
        SizeCondition = ImGuiCond.FirstUseEver;
        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(420, 320),
            MaximumSize = new Vector2(float.MaxValue, float.MaxValue),
        };
    }

    public override void OnOpen()
        => gallery.Refresh(forceSettings: true);

    public override void Draw()
    {
        LastWindowRect = (ImGui.GetWindowPos(), ImGui.GetWindowSize());
        if (!ipc.Available)
        {
            ImGui.TextColored(Dim, "Penumbra is not loaded.");
            return;
        }

        gallery.Refresh();
        DrawToolbar();
        DrawTabs();
        UpdateView();
        DrawPictureBar();
        DrawGrid();
    }

    // ---- Top ----

    private void DrawToolbar()
    {
        var scale = ImGuiHelpers.GlobalScale;
        ImGui.SetNextItemWidth(220 * scale);
        ImGui.InputTextWithHint("##search", "Search mods and items", ref search, 128);

        // Items starred in Glamourer: only with the setting on (they're starred for their unmodded look, not for a mod).
        if (config.GalleryShowGlamourerFavorites)
        {
            ImGui.SameLine();
            var glamourerOnly = config.GalleryGlamourerFavoritesOnly;
            if (ImGui.Checkbox("Glamourer favorites", ref glamourerOnly))
            {
                config.GalleryGlamourerFavoritesOnly = glamourerOnly;
                config.Save();
            }

            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Only items starred in Glamourer.");
        }

        ImGui.SameLine();
        var enabledOnly = config.GalleryEnabledOnly;
        if (ImGui.Checkbox("Enabled mods", ref enabledOnly))
        {
            config.GalleryEnabledOnly = enabledOnly;
            config.Save();
        }

        if (ImGui.IsItemHovered())
            ImGui.SetTooltip($"Only mods that are on in {(gallery.CollectionName.Length > 0 ? gallery.CollectionName : "your collection")}.");

        ImGui.SameLine();
        var withPictures = config.GalleryWithPicturesOnly;
        if (ImGui.Checkbox("With pictures", ref withPictures))
        {
            config.GalleryWithPicturesOnly = withPictures;
            config.Save();
        }

        ImGui.SameLine();
        var zoom = config.GalleryZoomToSlot;
        if (ImGui.Checkbox("Zoom to slot", ref zoom))
        {
            config.GalleryZoomToSlot = zoom;
            config.Save();
        }

        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("In a slot's tab, show the part of the picture where that slot is, instead of the whole character.");

        ImGui.SameLine();
        ImGui.SetNextItemWidth(120 * scale);
        if (ImGui.BeginCombo("##sort", sort switch
            {
                SortOrder.ItemName      => "Item name",
                SortOrder.NewestPicture => "Newest picture",
                _                       => "Mod name",
            }))
        {
            if (ImGui.Selectable("Mod name", sort == SortOrder.ModName))
                sort = SortOrder.ModName;
            if (ImGui.Selectable("Item name", sort == SortOrder.ItemName))
                sort = SortOrder.ItemName;
            if (ImGui.Selectable("Newest picture", sort == SortOrder.NewestPicture))
                sort = SortOrder.NewestPicture;
            ImGui.EndCombo();
        }

        ImGui.SameLine();
        ImGui.SetNextItemWidth(150 * scale);
        // Up to the window's width, past the pictures' own resolution if need be (they're scaled up).
        var widest = MathF.Max(320, MathF.Floor((ImGui.GetWindowWidth() - ImGui.GetStyle().WindowPadding.X * 2 - ImGui.GetStyle().ScrollbarSize) / scale));
        // Each tab keeps its own size (feet small, whole mods big...).
        var width  = CardWidth;
        if (ImGui.SliderFloat("##size", ref width, 90, widest, "Preview size %.0f"))
            config.GalleryCardWidths[SizeKey] = width;
        // Saved once the slider is let go, not every frame while dragging.
        if (ImGui.IsItemDeactivatedAfterEdit())
            config.Save();
    }

    private void DrawTabs()
    {
        if (!ImGui.BeginTabBar("##slots"))
            return;

        var flags = tabRequested && tab == null && !favoritesTab ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None;
        if (ImGui.BeginTabItem($"Whole mods ({gallery.ModCards.Count})###tabMods", flags))
        {
            if (!tabRequested)
            {
                tab          = null;
                favoritesTab = false;
            }

            ImGui.EndTabItem();
        }

        flags = tabRequested && favoritesTab ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None;
        if (ImGui.BeginTabItem($"Favorites ({gallery.FavoriteCards.Count})###tabFavorites", flags))
        {
            if (!tabRequested)
            {
                tab          = null;
                favoritesTab = true;
            }

            ImGui.EndTabItem();
        }

        foreach (var slot in SlotOrder)
        {
            if (!gallery.SlotCards.TryGetValue(slot, out var cards) || cards.Count == 0)
                continue;

            flags = tabRequested && tab == slot && !favoritesTab ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None;
            if (ImGui.BeginTabItem($"{SlotName(slot)} ({cards.Count})###tab{slot}", flags))
            {
                if (!tabRequested)
                {
                    tab          = slot;
                    favoritesTab = false;
                }

                ImGui.EndTabItem();
            }
        }

        tabRequested = false;
        ImGui.EndTabBar();
    }

    /// <summary> The "Glamourer favorites" filter is ticked and shown (the setting for Glamourer's stars is on). </summary>
    private bool GlamourerFilterOn
        => config.GalleryShowGlamourerFavorites && config.GalleryGlamourerFavoritesOnly;

    /// <summary> The cards to show: the tab's, filtered and sorted. Rebuilt only when something it depends on changed. </summary>
    private void UpdateView()
    {
        var key = $"{tab}|{favoritesTab}|{search}|{GlamourerFilterOn}|{config.GalleryEnabledOnly}|{config.GalleryWithPicturesOnly}|{sort}|{gallery.Version}";
        if (key == viewKey)
            return;

        viewKey = key;
        IEnumerable<GalleryCard> cards = favoritesTab ? gallery.FavoriteCards
            : tab is { } slot                         ? gallery.SlotCards.GetValueOrDefault(slot) ?? []
                                                        : gallery.ModCards;

        var text = search.Trim().ToLowerInvariant();
        if (text.Length > 0)
            cards = cards.Where(c => c.SearchText.Contains(text, StringComparison.Ordinal));
        if (GlamourerFilterOn)
            cards = cards.Where(c => c.GlamourerFavorite);
        if (config.GalleryEnabledOnly)
            cards = cards.Where(c => gallery.StandingOf(c).Enabled);
        if (config.GalleryWithPicturesOnly)
            cards = cards.Where(c => c.Shot != null);

        view = sort switch
        {
            SortOrder.ItemName => cards.OrderBy(c => c.Main.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(c => c.ModName, StringComparer.OrdinalIgnoreCase).ToList(),
            SortOrder.NewestPicture => cards.OrderByDescending(c => c.Shot?.TakenUtc ?? DateTime.MinValue)
                .ThenBy(c => c.ModName, StringComparer.OrdinalIgnoreCase).ToList(),
            _ => cards.OrderBy(c => c.ModName, StringComparer.OrdinalIgnoreCase).ToList(),
        };
    }

    /// <summary> Picture counts and the "take missing pictures" controls, or the progress while that runs. </summary>
    private void DrawPictureBar()
    {
        if (capture.Scanning)
        {
            var fraction = capture.ScanTotal == 0 ? 0f : capture.ScanDone / (float)capture.ScanTotal;
            var label    = $"{capture.ScanDone} / {capture.ScanTotal}{(capture.ScanCurrentName is { } name ? $"  {name}" : "")}";
            var buttons  = ImGui.CalcTextSize("Resume").X + ImGui.CalcTextSize("Stop").X + ImGui.GetStyle().FramePadding.X * 4
              + ImGui.GetStyle().ItemSpacing.X * 2;
            ImGui.ProgressBar(fraction, new Vector2(ImGui.GetContentRegionAvail().X - buttons, 0), label);
            ImGui.SameLine();
            if (ImGui.Button(capture.ScanPaused ? "Resume" : "Pause"))
                capture.PauseScan(!capture.ScanPaused);
            ImGui.SameLine();
            if (ImGui.Button("Stop"))
                capture.StopScan();

            if (capture.ScanMessage.Length > 0)
                ImGui.TextColored(capture.ScanPaused ? Caution : Dim, capture.ScanMessage);
            else
                ImGui.TextColored(Dim, $"{capture.ScanTaken} taken, {capture.ScanFailed} skipped.");
            return;
        }

        // Counted again only when the list or the pictures change, or once a second (mods can be marked as skipped).
        var now = DateTime.UtcNow;
        if (missingFor != (viewKey, store.Version) || now - missingCounted > TimeSpan.FromSeconds(1))
        {
            var withoutPicture = view.Where(c => store.ShotsFor(c.Directory).Count == 0).Select(c => (c.Directory, c.ModName))
                .DistinctBy(m => m.Directory, StringComparer.OrdinalIgnoreCase).ToList();
            missing        = withoutPicture.Where(m => capture.SkipReason(m.Directory) == null).ToList();
            skipped        = withoutPicture.Count - missing.Count;
            missingFor     = (viewKey, store.Version);
            missingCounted = now;
        }

        ImGui.BeginDisabled(missing.Count == 0);
        if (ImGui.Button($"Take missing pictures ({missing.Count})"))
            capture.StartScan(missing);
        ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip("Preview each listed mod that has no picture yet, one after another, and take its picture (a second or two each).\n"
              + "Uses the Try On window; hovering in Penumbra is paused until it is done. You can pause or stop it any time."
              + (skipped > 0
                    ? $"\n\nLeaves out {skipped} mod{(skipped == 1 ? "" : "s")} that couldn't be pictured earlier (hover their cards to see why).\n"
                  + "Right-click one and take a new picture to try it again."
                    : ""));

        ImGui.SameLine();
        ImGui.TextColored(Dim, $"{view.Count} shown | {store.Count} pictures of {store.ModCount} mods"
          + $"{(gallery.CollectionName.Length > 0 ? $" | standing in {gallery.CollectionName}" : "")}");
        if (capture.ScanMessage.Length > 0)
        {
            ImGui.SameLine();
            ImGui.TextColored(Dim, $"| {capture.ScanMessage}");
        }
    }

    // ---- Cards ----

    private void DrawGrid()
    {
        using var child = ImRaiiChild("##grid");
        if (!child)
            return;

        if (view.Count == 0)
        {
            ImGui.TextColored(Dim, gallery.ModCards.Count == 0                 ? "No gear mods found."
                : favoritesTab && gallery.FavoriteCards.Count == 0 ? "No favorites yet."
                                                                     : "Nothing matches.");
            return;
        }

        var scale     = ImGuiHelpers.GlobalScale;
        var spacing   = ImGui.GetStyle().ItemSpacing.X;
        var avail     = ImGui.GetContentRegionAvail().X;
        // Never wider than the window, so a big size set in a wide window still fits after the window is made narrower.
        var cardW     = MathF.Min(MathF.Round(CardWidth * scale), MathF.Max(MathF.Floor(avail), 90 * scale));
        var pictureH  = MathF.Round(cardW * 4 / 3);
        var cardH     = pictureH + ImGui.GetTextLineHeight() * 2 + 10 * scale;
        var columns   = Math.Max(1, (int)((avail + spacing) / (cardW + spacing)));
        var rows      = (view.Count + columns - 1) / columns;
        var rowH      = cardH + spacing;
        // Screen positions, not GetCursorStartPos + SetCursorPos: GetCursorStartPos already has the scroll taken off and
        // SetCursorPos takes it off again, which drew every card a whole scroll-height too high (nothing shown once scrolled).
        var start     = ImGui.GetCursorScreenPos();
        var scrollY   = ImGui.GetScrollY();
        var firstRow  = Math.Max(0, (int)(scrollY / rowH) - 1);
        var lastRow   = Math.Min(rows - 1, (int)((scrollY + ImGui.GetWindowHeight()) / rowH) + 1);

        for (var row = firstRow; row <= lastRow; ++row)
        {
            for (var col = 0; col < columns; ++col)
            {
                var index = row * columns + col;
                if (index >= view.Count)
                    break;

                ImGui.SetCursorScreenPos(start + new Vector2(col * (cardW + spacing), row * rowH));
                DrawCard(view[index], cardW, pictureH, cardH);
            }
        }

        // Start loading the pictures a screen above and below, so they're ready when scrolled to.
        var ahead = lastRow - firstRow + 1;
        for (var index = Math.Max(0, (firstRow - ahead) * columns); index < Math.Min(view.Count, (lastRow + 1 + ahead) * columns); ++index)
            if ((index < firstRow * columns || index >= (lastRow + 1) * columns) && view[index].Shot is { } shot)
                Plugin.Textures.GetFromFileAbsolute(store.PathOf(shot)).TryGetWrap(out _, out _);

        // Make the scroll area as tall as every row, drawn or not.
        ImGui.SetCursorScreenPos(start + new Vector2(0, rows * rowH));
        ImGui.Dummy(new Vector2(1, 1));
    }

    private void DrawCard(GalleryCard card, float cardW, float pictureH, float cardH)
    {
        var scale    = ImGuiHelpers.GlobalScale;
        var pos      = ImGui.GetCursorScreenPos();
        var drawList = ImGui.GetWindowDrawList();
        // IDs from the card itself, not its place in the list: the list can be rebuilt while its menu is open.
        using var id = new IdScope($"{card.Directory}|{card.Slot}|{card.Main.ItemId}");
        ImGui.InvisibleButton("##card", new Vector2(cardW, cardH));
        var hovered = ImGui.IsItemHovered();
        var star    = StarRect(pos);
        var onStar  = hovered && ImGui.IsMouseHoveringRect(star.Min, star.Max);
        if (ImGui.IsItemClicked(ImGuiMouseButton.Left))
        {
            if (onStar)
                gallery.SetStarred(card, !card.Starred);
            else
                Preview(card);
        }

        DrawContextMenu(card);

        drawList.AddRectFilled(pos, pos + new Vector2(cardW, cardH), hovered ? CardBackHover : CardBack, 6 * scale);

        // Picture.
        var picMin = pos;
        var picMax = pos + new Vector2(cardW, pictureH);
        drawList.AddRectFilled(picMin, picMax, PictureBack, 6 * scale, ImDrawFlags.RoundCornersTop);
        IDalamudTextureWrap? wrap = null;
        if (card.Shot is { } shot
         && Plugin.Textures.GetFromFileAbsolute(store.PathOf(shot)).TryGetWrap(out var loaded, out _) && loaded != null)
        {
            wrap = loaded;
            var zoom = config.GalleryZoomToSlot && card.Slot is { } slot && Zones.ContainsKey(slot);
            var (min, max, uv0, uv1) = Place(card.Slot, zoom, picMin, picMax, loaded.Width, loaded.Height);
            drawList.AddImageRounded(loaded.Handle, min, max, uv0, uv1, 0xFFFFFFFF, 6 * scale, ImDrawFlags.RoundCornersTop);
        }
        else
        {
            var text = card.Shot != null                      ? "Loading..."
                : capture.SkipReason(card.Directory) != null ? "Couldn't be pictured"
                                                               : "No picture yet";
            var size = ImGui.CalcTextSize(text);
            drawList.AddText((picMin + picMax - size) / 2, 0xFF8A8A8A, text);
        }

        // Badges.
        var standing = gallery.StandingOf(card);
        var outdated = gallery.OutdatedReason(card, standing);
        // The star: gold when starred, grey while hovering an unstarred card (Glamourer's own stars aren't shown here).
        var starColor = card.Starred ? Gold
            : hovered                ? DimFaint
                                       : (Vector4?)null;
        if (starColor is { } color)
        {
            var corner0 = star.Min;
            Badge(drawList, ref corner0, FontAwesomeIcon.Star, onStar && !card.Starred ? Gold : color, true);
        }

        var corner = new Vector2(picMax.X - 5 * scale, picMin.Y + 5 * scale);
        if (standing.Known && !standing.Enabled)
            TextBadge(drawList, ref corner, "OFF", Dim);
        else if (standing.OverriddenBy.Count > 0)
            Badge(drawList, ref corner, FontAwesomeIcon.ExclamationTriangle, Warn, false);
        else if (standing.Ties.Count > 0)
            Badge(drawList, ref corner, FontAwesomeIcon.ExclamationTriangle, Caution, false);
        if (outdated != null)
            Badge(drawList, ref corner, FontAwesomeIcon.SyncAlt, Caution, false);
        if (card.Shot is { MixedWith.Count: > 0 })
            Badge(drawList, ref corner, FontAwesomeIcon.Clone, Caution, false);

        // Names.
        var textX    = pos.X + 6 * scale;
        var textW    = cardW - 12 * scale;
        var line1    = card.Slot != null ? card.Main.Name + (card.Items.Count > 1 ? $" +{card.Items.Count - 1}" : "") : card.ModName;
        var line2    = card.Slot != null ? card.ModName : SlotSummary(card.Gear);
        var lineY    = pos.Y + pictureH + 4 * scale;
        drawList.AddText(new Vector2(textX, lineY), standing.Known && !standing.Enabled ? 0xFFB0B0B0 : 0xFFFFFFFF, Ellipsize(line1, textW));
        drawList.AddText(new Vector2(textX, lineY + ImGui.GetTextLineHeight()), 0xFF9A9A9A, Ellipsize(line2, textW));

        if (onStar)
            ImGui.SetTooltip(card.Starred ? "Remove from favorites" : "Add to favorites");
        else if (hovered)
            DrawTooltip(card, standing, outdated, wrap);
    }

    /// <summary> Where a card's star sits (its top-left corner), so a click there stars the card instead of previewing it. </summary>
    private static (Vector2 Min, Vector2 Max) StarRect(Vector2 cardPos)
    {
        ImGui.PushFont(UiBuilder.IconFont);
        var size = ImGui.CalcTextSize(FontAwesomeIcon.Star.ToIconString());
        ImGui.PopFont();
        var min = cardPos + new Vector2(5, 5) * ImGuiHelpers.GlobalScale;
        return (min, min + size + new Vector2(4, 3) * ImGuiHelpers.GlobalScale * 2);
    }

    /// <summary> Where to draw a picture in the box, and which part of it: the slot's zone, or the whole picture fitted in. </summary>
    private static (Vector2 Min, Vector2 Max, Vector2 Uv0, Vector2 Uv1) Place(GearSlot? slot, bool zoom, Vector2 boxMin, Vector2 boxMax,
        int width, int height)
    {
        var box = boxMax - boxMin;
        if (!zoom || slot is not { } s || !Zones.TryGetValue(s, out var zone) || width <= 0 || height <= 0)
        {
            // Whole picture, fitted inside the box.
            var aspect = width / (float)Math.Max(height, 1);
            var size   = box.X / box.Y > aspect ? new Vector2(box.Y * aspect, box.Y) : new Vector2(box.X, box.X / aspect);
            var min    = boxMin + (box - size) / 2;
            return (min, min + size, Vector2.Zero, Vector2.One);
        }

        // The slot's zone, cut to the box's shape.
        var cropH = zone.Height * height;
        var cropW = cropH * box.X / box.Y;
        if (cropW > width)
        {
            cropW = width;
            cropH = cropW * box.Y / box.X;
        }

        var x0 = Math.Clamp(zone.X * width - cropW / 2, 0, Math.Max(0, width - cropW));
        var y0 = Math.Clamp(zone.Y * height - cropH / 2, 0, Math.Max(0, height - cropH));
        return (boxMin, boxMax, new Vector2(x0 / width, y0 / height), new Vector2((x0 + cropW) / width, (y0 + cropH) / height));
    }

    private static void Badge(ImDrawListPtr drawList, ref Vector2 corner, FontAwesomeIcon icon, Vector4 color, bool leftToRight)
    {
        ImGui.PushFont(UiBuilder.IconFont);
        var text = icon.ToIconString();
        var size = ImGui.CalcTextSize(text);
        var pad  = new Vector2(4, 3) * ImGuiHelpers.GlobalScale;
        var min  = leftToRight ? corner : corner - new Vector2(size.X + pad.X * 2, 0);
        drawList.AddRectFilled(min, min + size + pad * 2, 0xC0101010, 4 * ImGuiHelpers.GlobalScale);
        drawList.AddText(min + pad, ImGui.GetColorU32(color), text);
        ImGui.PopFont();
        corner.X += (leftToRight ? 1 : -1) * (size.X + pad.X * 2 + 3 * ImGuiHelpers.GlobalScale);
    }

    private static void TextBadge(ImDrawListPtr drawList, ref Vector2 corner, string text, Vector4 color)
    {
        var size = ImGui.CalcTextSize(text);
        var pad  = new Vector2(4, 1) * ImGuiHelpers.GlobalScale;
        var min  = corner - new Vector2(size.X + pad.X * 2, 0);
        drawList.AddRectFilled(min, min + size + pad * 2, 0xC0101010, 4 * ImGuiHelpers.GlobalScale);
        drawList.AddText(min + pad, ImGui.GetColorU32(color), text);
        corner.X -= size.X + pad.X * 2 + 3 * ImGuiHelpers.GlobalScale;
    }

    private void DrawTooltip(GalleryCard card, ModStanding standing, string? outdated, IDalamudTextureWrap? wrap)
    {
        ImGui.BeginTooltip();
        ImGui.PushTextWrapPos(ImGui.GetFontSize() * 28);
        ImGui.TextUnformatted(card.ModName);
        var items = card.Slot != null ? card.Items : card.Gear.Items;
        foreach (var group in items.GroupBy(i => i.Slot).Take(6))
        {
            var names = group.Select(i => i.Name).Distinct().ToList();
            ImGui.TextColored(Dim, $"{SlotName(group.Key)}: {string.Join(", ", names.Take(4))}{(names.Count > 4 ? $" +{names.Count - 4} more" : "")}");
        }

        ImGui.Spacing();
        var where = gallery.CollectionName.Length > 0 ? gallery.CollectionName : "your collection";
        if (!standing.Known)
            ImGui.TextColored(Dim, "Couldn't read your Penumbra settings.");
        else if (!standing.Enabled)
            ImGui.TextColored(Dim, $"Off in {where}: it doesn't show in game.");
        else
            ImGui.TextColored(Good, $"On in {where} (priority {standing.Priority}).");

        if (standing.OverriddenBy.Count > 0)
            ImGui.TextColored(Warn, (standing.Enabled ? "Overridden in game by: " : "Would be overridden by: ")
              + string.Join(", ", standing.OverriddenBy.Take(5).Select(o => $"{o.Name} (priority {o.Priority})"))
              + (standing.OverriddenBy.Count > 5 ? $" +{standing.OverriddenBy.Count - 5} more" : "")
              + ". The picture shows this mod on its own.");
        if (standing.Ties.Count > 0)
            ImGui.TextColored(Caution, $"Same priority as {string.Join(", ", standing.Ties.Take(5))}: either may show in game.");
        if (standing.Beats.Count > 0)
            ImGui.TextColored(Dim, $"Wins over: {string.Join(", ", standing.Beats.Take(5))}{(standing.Beats.Count > 5 ? $" +{standing.Beats.Count - 5} more" : "")}");
        if (card.Starred)
            ImGui.TextColored(Gold, "In your favorites.");
        if (config.GalleryShowGlamourerFavorites && card.GlamourerFavorite)
            ImGui.TextColored(GlamourerGold, "Starred in Glamourer.");

        ImGui.Spacing();
        if (card.Shot is { } shot)
        {
            ImGui.TextColored(Dim, $"Picture taken {shot.TakenUtc.ToLocalTime():g}.");
            if (shot.MixedWith.Count > 0)
                ImGui.TextColored(Caution, $"May also show files from: {string.Join(", ", shot.MixedWith)}.");
            if (outdated != null)
                ImGui.TextColored(Caution, outdated + " Right-click to take a new one.");
            if (card.Slot != null && !shot.Shows(card.Main.ItemId))
                ImGui.TextColored(Dim, $"The picture shows {string.Join(", ", shot.Items.Where(i => i.Slot == card.Slot).Select(i => i.Name))}.");
            if (shot.Items.Any(i => i.Slot is GearSlot.MainHand or GearSlot.OffHand))
                ImGui.TextColored(Dim, "Weapons are pictured sheathed, so they may not show. Click to preview and turn the view.");
        }
        else if (capture.SkipReason(card.Directory) is { } why)
        {
            ImGui.TextColored(Caution, $"Taking its picture failed: {why}. Right-click and take a new picture to try again.");
        }
        else
        {
            ImGui.TextColored(Dim, "No picture yet: preview it (click here or hover it in Penumbra), or use Take missing pictures.");
        }

        ImGui.TextColored(Dim, "Click to preview. Right-click for more.");
        ImGui.PopTextWrapPos();

        // The whole picture, when the card shows only part of it.
        if (wrap != null && card.Slot != null && config.GalleryZoomToSlot)
        {
            var height = 300 * ImGuiHelpers.GlobalScale;
            ImGui.Image(wrap.Handle, new Vector2(height * wrap.Width / Math.Max(wrap.Height, 1), height));
        }

        ImGui.EndTooltip();
    }

    private void DrawContextMenu(GalleryCard card)
    {
        if (!ImGui.BeginPopupContextItem("##menu"))
            return;

        ImGui.TextColored(Dim, card.ModName);
        ImGui.Separator();
        if (ImGui.Selectable("Preview"))
            Preview(card);
        if (wear.Available && !capture.Scanning && ImGui.Selectable("Equip"))
            Plugin.Chat.Print(wear.Wear(card), "Gear Preview");
        if (ImGui.Selectable(card.Starred ? "Remove from favorites" : "Add to favorites"))
            gallery.SetStarred(card, !card.Starred);
        if (ImGui.Selectable("Take a new picture"))
        {
            capture.RequestRetake(card.Directory);
            gallery.ForgetStamps();
            Preview(card);
        }

        if (store.ShotsFor(card.Directory).Count > 0 && ImGui.Selectable("Delete this mod's pictures"))
            store.RemoveAll(card.Directory);
        if (ImGui.Selectable("Open in Penumbra"))
            ipc.OpenMod(card.Directory, card.ModName);
        if (ImGui.Selectable("Copy mod name"))
            ImGui.SetClipboardText(card.ModName);
        ImGui.EndPopup();
    }

    private void Preview(GalleryCard card)
    {
        if (capture.Scanning)
            return;

        if (card.Slot != null)
            controller.RequestItem(card.Directory, card.ModName, card.Main.ItemId, PreviewSource.Gallery);
        else
            controller.RequestMod(card.Directory, card.ModName, PreviewSource.Gallery);
        showPreview();
    }

    private static string SlotSummary(ModGear gear)
    {
        var slots = gear.Items.Select(i => i.Slot).Distinct().Select(SlotName).ToList();
        return string.Join(", ", slots);
    }

    internal static string SlotName(GearSlot slot)
        => slot switch
        {
            GearSlot.MainHand => "Main hand",
            GearSlot.OffHand  => "Off hand",
            GearSlot.Finger   => "Rings",
            _                 => slot.ToString(),
        };

    /// <summary> Cut text to fit a width, ending in an ellipsis. Remembered, since the same names are drawn every frame. </summary>
    private string Ellipsize(string text, float width)
    {
        var key = (text, (int)width, ImGui.GetFontSize());
        if (ellipsized.TryGetValue(key, out var cut))
            return cut;

        if (ellipsized.Count > 5000)
            ellipsized.Clear();
        return ellipsized[key] = Cut(text, width);
    }

    private static string Cut(string text, float width)
    {
        if (ImGui.CalcTextSize(text).X <= width)
            return text;

        int lo = 0, hi = text.Length;
        while (lo < hi)
        {
            var mid = (lo + hi + 1) / 2;
            if (ImGui.CalcTextSize(text[..mid] + "...").X <= width)
                lo = mid;
            else
                hi = mid - 1;
        }

        return text[..lo].TrimEnd() + "...";
    }

    /// <summary> A child window that is always ended, whatever BeginChild returned. </summary>
    private static ChildScope ImRaiiChild(string id)
        => new(ImGui.BeginChild(id, Vector2.Zero, false));

    /// <summary> An ImGui ID scope that is always popped. </summary>
    private readonly struct IdScope : IDisposable
    {
        public IdScope(string id)
            => ImGui.PushID(id);

        public void Dispose()
            => ImGui.PopID();
    }

    private readonly struct ChildScope(bool visible) : IDisposable
    {
        private readonly bool visible = visible;

        public static implicit operator bool(ChildScope scope)
            => scope.visible;

        public void Dispose()
            => ImGui.EndChild();
    }
}
