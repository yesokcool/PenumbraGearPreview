using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using PenumbraGearPreview.Preview;

namespace PenumbraGearPreview.Gallery;

/// <summary> One item a gallery picture shows. </summary>
internal sealed class ShotItem
{
    public uint     ItemId { get; set; }
    public string   Name   { get; set; } = string.Empty;
    public GearSlot Slot   { get; set; }
}

/// <summary> A picture of the Try On character wearing one mod's gear, taken while that mod was previewed alone. </summary>
internal sealed class GalleryShot
{
    public string         Directory { get; set; } = string.Empty;
    public string         ModName   { get; set; } = string.Empty;
    public List<ShotItem> Items     { get; set; } = [];

    /// <summary> File name in the pictures folder. </summary>
    public string File { get; set; } = string.Empty;

    public int      Width    { get; set; }
    public int      Height   { get; set; }
    public DateTime TakenUtc { get; set; }

    /// <summary> Newest write time of the mod's settings files when the picture was taken: a newer one means the mod changed. </summary>
    public DateTime ModStampUtc { get; set; }

    /// <summary> The mod's option choices when the picture was taken. </summary>
    public string Options { get; set; } = string.Empty;

    /// <summary> Other mods that were on and change the same gear, so their files may show in the picture. </summary>
    public List<string> MixedWith { get; set; } = [];

    [JsonIgnore]
    public string Key
        => KeyOf(Directory, Items.Select(i => i.ItemId));

    public static string KeyOf(string directory, IEnumerable<uint> itemIds)
        => directory.ToLowerInvariant() + "|" + string.Join(",", itemIds.Distinct().Order());

    public bool Shows(uint itemId)
        => Items.Any(i => i.ItemId == itemId);

    public bool ShowsSlot(GearSlot slot)
        => Items.Any(i => i.Slot == slot);
}

/// <summary>
/// The gallery's pictures: JPEG files in the plugin's config folder plus an index saying what each one shows.
/// Only touched from the framework and draw threads.
/// </summary>
internal sealed class GalleryStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters    = { new JsonStringEnumConverter() },
    };

    private readonly string indexPath;
    private readonly Dictionary<string, List<GalleryShot>> byMod = new(StringComparer.OrdinalIgnoreCase);
    private bool     dirty;
    private DateTime dirtySince;

    private sealed class IndexFile
    {
        public int               Version { get; set; } = 1;
        public List<GalleryShot> Shots   { get; set; } = [];
    }

    public GalleryStore(string configDirectory)
    {
        var folder = Path.Combine(configDirectory, "gallery");
        PicturesFolder = Path.Combine(folder, "pictures");
        indexPath      = Path.Combine(folder, "index.json");
        Directory.CreateDirectory(PicturesFolder);
        Load();
    }

    public string PicturesFolder { get; }

    /// <summary> Bumped whenever a picture is added or removed. </summary>
    public int Version { get; private set; }

    public int Count
        => byMod.Values.Sum(l => l.Count);

    public int ModCount
        => byMod.Count;

    public IReadOnlyList<GalleryShot> ShotsFor(string directory)
        => byMod.TryGetValue(directory, out var list) ? list : [];

    public GalleryShot? Find(string directory, IEnumerable<uint> itemIds)
    {
        var key = GalleryShot.KeyOf(directory, itemIds);
        return ShotsFor(directory).FirstOrDefault(s => s.Key == key);
    }

    public string PathOf(GalleryShot shot)
        => Path.Combine(PicturesFolder, shot.File);

    /// <summary> A new, unused file path for a picture of this mod. </summary>
    public string NewPicturePath(string directory)
    {
        var safe = new string(directory.Select(ch => char.IsLetterOrDigit(ch) || ch is '-' or '_' ? ch : '_').Take(40).ToArray());
        return Path.Combine(PicturesFolder, $"{safe}-{DateTime.UtcNow:yyyyMMdd-HHmmss-fff}.jpg");
    }

    /// <summary> Add a picture, replacing one of the same mod and items. </summary>
    public void Add(GalleryShot shot)
    {
        if (!byMod.TryGetValue(shot.Directory, out var list))
            byMod[shot.Directory] = list = [];

        foreach (var old in list.Where(s => s.Key == shot.Key).ToList())
        {
            list.Remove(old);
            DeleteFile(old);
        }

        list.Add(shot);
        Changed();
    }

    public void Remove(GalleryShot shot)
    {
        if (!byMod.TryGetValue(shot.Directory, out var list) || !list.Remove(shot))
            return;

        if (list.Count == 0)
            byMod.Remove(shot.Directory);
        DeleteFile(shot);
        Changed();
    }

    public void RemoveAll(string directory)
    {
        foreach (var shot in ShotsFor(directory).ToList())
            Remove(shot);
    }

    /// <summary> Framework tick: write the index a moment after the last change, in the background. </summary>
    public void Update()
    {
        if (dirty && DateTime.UtcNow - dirtySince > TimeSpan.FromSeconds(1))
            Save(wait: false);
    }

    /// <summary> The index being written in the background, if any. </summary>
    private Task? writing;

    /// <summary>
    /// Write the index. The list is turned into text here (it's only changed on this thread); the file is written in the
    /// background unless <paramref name="wait"/> (when the plugin unloads). One write at a time, so an older list can't
    /// land after a newer one.
    /// </summary>
    public void Save(bool wait = true)
    {
        if (writing is { IsCompleted: false })
        {
            if (!wait)
                return;

            writing.Wait();
        }

        if (!dirty)
            return;

        dirty = false;
        string json;
        try
        {
            var file = new IndexFile { Shots = byMod.Values.SelectMany(l => l).OrderBy(s => s.ModName, StringComparer.OrdinalIgnoreCase).ToList() };
            json = JsonSerializer.Serialize(file, JsonOptions);
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning(ex, "Could not save the gallery index.");
            return;
        }

        writing = Task.Run(() =>
        {
            try
            {
                var tmp = indexPath + ".tmp";
                File.WriteAllText(tmp, json);
                File.Move(tmp, indexPath, true);
            }
            catch (Exception ex)
            {
                Plugin.Log.Warning(ex, "Could not save the gallery index.");
            }
        });
        if (wait)
            writing.Wait();
    }

    private void Load()
    {
        if (!File.Exists(indexPath))
            return;

        try
        {
            var file = JsonSerializer.Deserialize<IndexFile>(File.ReadAllText(indexPath), JsonOptions);
            foreach (var shot in file?.Shots ?? [])
            {
                if (shot.File.Length == 0 || !File.Exists(PathOf(shot)))
                    continue;

                if (!byMod.TryGetValue(shot.Directory, out var list))
                    byMod[shot.Directory] = list = [];
                list.Add(shot);
            }
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning(ex, "Could not read the gallery index; starting an empty gallery.");
        }
    }

    private void Changed()
    {
        ++Version;
        if (!dirty)
            dirtySince = DateTime.UtcNow;
        dirty = true;
    }

    private void DeleteFile(GalleryShot shot)
    {
        try
        {
            File.Delete(PathOf(shot));
        }
        catch (Exception ex)
        {
            Plugin.Log.Debug(ex, $"Could not delete {shot.File}.");
        }
    }
}
