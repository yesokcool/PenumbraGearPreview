using System.Collections.Generic;
using Dalamud.Configuration;

namespace PenumbraGearPreview;

public enum ModifierRequirement
{
    None,
    Shift,
    Ctrl,
    Alt,
}

public sealed class Configuration : IPluginConfiguration
{
    public int Version { get; set; } = 1;

    public bool Enabled { get; set; } = true;

    /// <summary> Preview the mod under the mouse in Penumbra's mod list. </summary>
    public bool PreviewOnHover { get; set; } = true;

    /// <summary> Preview the mod that is selected (clicked) in Penumbra. </summary>
    public bool PreviewOnSelect { get; set; } = true;

    /// <summary> Preview a single item when hovering it in Penumbra's Changed Items lists. </summary>
    public bool PreviewOnChangedItemHover { get; set; } = true;

    /// <summary> How long the mouse has to rest on a mod before it is previewed. </summary>
    public int HoverDelayMs { get; set; } = 300;

    /// <summary> Only preview on hover while this key is held. </summary>
    public ModifierRequirement HoverModifier { get; set; } = ModifierRequirement.None;

    /// <summary> Try on one item per slot the mod changes (a full outfit), instead of only the first item. </summary>
    public bool TryOnEverySlot { get; set; } = true;

    /// <summary> Show the Try On render inside Gear Preview's own window. </summary>
    public bool ShowPreviewWindow { get; set; } = true;

    /// <summary> While previewing, leave the slots the mod doesn't change empty instead of showing your own gear there. </summary>
    public bool HideOtherGear { get; set; } = true;

    /// <summary> While previewing, turn off your other enabled mods that change the same gear, so only the previewed mod shows. </summary>
    public bool TurnOffConflictingMods { get; set; } = true;

    /// <summary> Move the game's own Try On window off-screen while Gear Preview shows it. </summary>
    public bool HideGameTryOnWindow { get; set; } = false;

    /// <summary> Show the item list and buttons beside the picture in the preview window. </summary>
    public bool ShowDetailsPanel { get; set; } = true;

    /// <summary> Looping animation (ActionTimeline row) the Try On character plays; 0 is the game's own idle. </summary>
    public ushort PoseTimelineId { get; set; } = 0;

    /// <summary> Crop of the Try On texture that is shown, as fractions of its size. </summary>
    public float CropLeft { get; set; } = 0f;
    public float CropTop { get; set; } = 0f;
    public float CropRight { get; set; } = 1f;
    public float CropBottom { get; set; } = 1f;

    /// <summary> End the preview (and turn the mod back off) when Penumbra's window closes. </summary>
    public bool EndWhenPenumbraCloses { get; set; } = true;

    /// <summary> Priority given to the previewed mod, so it wins conflicts with your other mods. </summary>
    public int PreviewPriority { get; set; } = 1_000_000;

    /// <summary> Take a picture for the gallery when a preview has finished dressing, if the gallery doesn't have it yet. </summary>
    public bool GalleryAutoCapture { get; set; } = true;

    /// <summary> How long the character has to stay loaded before its picture is taken, so its textures have arrived. </summary>
    public int GalleryPictureDelayMs { get; set; } = 600;

    /// <summary> In a slot's tab, show the part of the picture where that slot is. </summary>
    public bool GalleryZoomToSlot { get; set; } = true;

    /// <summary> Card size for tabs that have none of their own in <see cref="GalleryCardWidths"/> (and the only size before v0.7). </summary>
    public float GalleryCardWidth { get; set; } = 150f;

    /// <summary> Card size per gallery tab: "Mods", "Favorites", or a slot's name. </summary>
    public Dictionary<string, float> GalleryCardWidths { get; set; } = [];

    /// <summary> Use items starred in Glamourer in the gallery: a "Glamourer favorites" filter and a line in a card's tooltip. Off by default. </summary>
    public bool GalleryShowGlamourerFavorites { get; set; }

    /// <summary> The gallery's "Glamourer favorites" filter (only shown with <see cref="GalleryShowGlamourerFavorites"/>). </summary>
    public bool GalleryGlamourerFavoritesOnly { get; set; }

    /// <summary> Gallery cards starred as favorites: a mod's directory for a whole mod, "directory|slot" for one piece. </summary>
    public List<string> GalleryFavorites { get; set; } = [];

    public bool GalleryEnabledOnly { get; set; }

    public bool GalleryWithPicturesOnly { get; set; }

    /// <summary>
    /// Where the game's Try On window was before Gear Preview moved it off-screen. Saved so the window
    /// can be put back even after a crash or restart.
    /// </summary>
    public short? ParkedTryOnX { get; set; }
    public short? ParkedTryOnY { get; set; }

    public void Save()
        => Plugin.PluginInterface.SavePluginConfig(this);
}
