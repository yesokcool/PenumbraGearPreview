using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace PenumbraGearPreview.Gallery;

/// <summary>
/// The items starred as favorites in Glamourer, read (never written) from Glamourer's own favorites.json in the plugin
/// config folder. Re-read when the file changes.
/// </summary>
internal sealed class GlamourerFavorites
{
    private readonly string   path;
    private          DateTime lastCheck = DateTime.MinValue;
    private          DateTime lastWrite = DateTime.MinValue;

    public GlamourerFavorites(string ourConfigDirectory)
    {
        var configs = Path.GetDirectoryName(ourConfigDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)) ?? string.Empty;
        path = Path.Combine(configs, "Glamourer", "favorites.json");
    }

    /// <summary> Favorite item ids. Empty if Glamourer isn't installed or has none. </summary>
    public HashSet<uint> Items { get; private set; } = [];

    public bool Found { get; private set; }

    /// <summary> Bumped whenever the favorites are re-read. </summary>
    public int Version { get; private set; }

    /// <summary> Check the file at most every couple of seconds. </summary>
    public void Refresh()
    {
        var now = DateTime.UtcNow;
        if (now - lastCheck < TimeSpan.FromSeconds(2))
            return;

        lastCheck = now;
        try
        {
            var info = new FileInfo(path);
            Found = info.Exists;
            if (!info.Exists)
            {
                if (Items.Count > 0)
                {
                    Items = [];
                    ++Version;
                }

                return;
            }

            if (info.LastWriteTimeUtc == lastWrite)
                return;

            // Only remember the file as read once it parsed: Glamourer may be halfway through writing it, and then we try again.
            var writeTime = info.LastWriteTimeUtc;
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            var items = new HashSet<uint>();
            if (doc.RootElement.TryGetProperty("FavoriteItems", out var list) && list.ValueKind == JsonValueKind.Array)
            {
                foreach (var entry in list.EnumerateArray())
                {
                    // Glamourer stores its own item ids; real game items are plain item ids below 2^32.
                    if (entry.ValueKind == JsonValueKind.Number && entry.TryGetUInt64(out var id) && id is > 0 and < uint.MaxValue)
                        items.Add((uint)id);
                }
            }

            Items     = items;
            lastWrite = writeTime;
            ++Version;
        }
        catch (Exception ex)
        {
            Plugin.Log.Debug(ex, "Could not read Glamourer's favorites.");
        }
    }
}
