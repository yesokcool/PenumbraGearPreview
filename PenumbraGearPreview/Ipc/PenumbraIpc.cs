using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Penumbra.Api.Enums;

namespace PenumbraGearPreview.Ipc;

/// <summary>
/// Thin wrapper over Penumbra's public IPC (the same calls Glamourer and other plugins use).
/// Labels and types match Penumbra.Api 5.x.
/// </summary>
internal sealed class PenumbraIpc : IDisposable
{
    /// <summary> Lock key for our temporary settings, so the user's own edits and other plugins can't collide with ours. </summary>
    public const int LockKey = 0x47505256; // "GPRV"

    public const string Source = "Gear Preview";

    private readonly ICallGateSubscriber<(int, int)> apiVersion;
    private readonly ICallGateSubscriber<Dictionary<string, string>> getModList;
    private readonly ICallGateSubscriber<string, string, Dictionary<string, object?>> getChangedItems;
    private readonly ICallGateSubscriber<int, (bool, bool, (Guid, string))> getCollectionForObject;

    private readonly ICallGateSubscriber<Guid, string, string, bool, (int, (bool, int, Dictionary<string, List<string>>, bool)?)>
        getCurrentModSettings;

    private readonly ICallGateSubscriber<Guid, string, string, (bool, bool, int, IReadOnlyDictionary<string, IReadOnlyList<string>>), string,
        int, int> setTemporaryModSettings;

    private readonly ICallGateSubscriber<Guid, string, string, int, int> removeTemporaryModSettings;
    private readonly ICallGateSubscriber<Guid, int, int>                 removeAllTemporaryModSettings;

    private readonly ICallGateSubscriber<Guid, bool, bool, int, (int, Dictionary<string, (bool, int, Dictionary<string, List<string>>, bool, bool)>)>
        getAllModSettings;

    private readonly ICallGateSubscriber<IReadOnlyDictionary<string, IReadOnlyDictionary<string, object?>>> getChangedItemAdapterDictionary;

    private readonly ICallGateSubscriber<string>                         getModDirectory;
    private readonly ICallGateSubscriber<int, string, string, int>       openMainWindow;
    private readonly ICallGateSubscriber<Guid, string, string, bool, int> trySetMod;
    private readonly ICallGateSubscriber<object>                         initialized;
    private readonly ICallGateSubscriber<object>                         disposed;
    private readonly ICallGateSubscriber<string, float, float, object>   preSettingsTabBarDraw;
    private readonly ICallGateSubscriber<ChangedItemType, uint, object>  changedItemTooltip;
    private readonly ICallGateSubscriber<string, object>                 modAdded;
    private readonly ICallGateSubscriber<string, object>                 modDeleted;
    private readonly ICallGateSubscriber<string, string, object>         modMoved;

    /// <summary> Raised when Penumbra (re)initializes its API. </summary>
    public event Action? PenumbraInitialized;

    /// <summary> Raised when Penumbra's API goes away. </summary>
    public event Action? PenumbraDisposed;

    /// <summary> Raised every frame Penumbra draws the settings panel of the selected mod. Argument: mod directory. </summary>
    public event Action<string>? SelectedModDrawn;

    /// <summary> Raised while hovering a changed item in Penumbra. </summary>
    public event Action<ChangedItemType, uint>? ChangedItemHovered;

    /// <summary> Raised when mods are added, deleted or moved. </summary>
    public event Action? ModListChanged;

    public bool Available { get; private set; }
    public (int Breaking, int Features) Version { get; private set; }

    public PenumbraIpc(IDalamudPluginInterface pi)
    {
        apiVersion                    = pi.GetIpcSubscriber<(int, int)>("Penumbra.ApiVersion.V5");
        getModList                    = pi.GetIpcSubscriber<Dictionary<string, string>>("Penumbra.GetModList");
        getChangedItems               = pi.GetIpcSubscriber<string, string, Dictionary<string, object?>>("Penumbra.GetChangedItems.V5");
        getCollectionForObject        = pi.GetIpcSubscriber<int, (bool, bool, (Guid, string))>("Penumbra.GetCollectionForObject.V5");
        getCurrentModSettings         = pi.GetIpcSubscriber<Guid, string, string, bool, (int, (bool, int, Dictionary<string, List<string>>, bool)?)>(
            "Penumbra.GetCurrentModSettings.V5");
        setTemporaryModSettings = pi
            .GetIpcSubscriber<Guid, string, string, (bool, bool, int, IReadOnlyDictionary<string, IReadOnlyList<string>>), string, int, int>(
                "Penumbra.SetTemporaryModSettings.V5");
        removeTemporaryModSettings    = pi.GetIpcSubscriber<Guid, string, string, int, int>("Penumbra.RemoveTemporaryModSettings.V5");
        removeAllTemporaryModSettings = pi.GetIpcSubscriber<Guid, int, int>("Penumbra.RemoveAllTemporaryModSettings.V5");
        getAllModSettings = pi
            .GetIpcSubscriber<Guid, bool, bool, int, (int, Dictionary<string, (bool, int, Dictionary<string, List<string>>, bool, bool)>)>(
                "Penumbra.GetAllModSettings");
        getChangedItemAdapterDictionary =
            pi.GetIpcSubscriber<IReadOnlyDictionary<string, IReadOnlyDictionary<string, object?>>>("Penumbra.GetChangedItemAdapterDictionary");

        getModDirectory = pi.GetIpcSubscriber<string>("Penumbra.GetModDirectory");
        openMainWindow  = pi.GetIpcSubscriber<int, string, string, int>("Penumbra.OpenMainWindow.V5");
        trySetMod       = pi.GetIpcSubscriber<Guid, string, string, bool, int>("Penumbra.TrySetMod.V5");

        initialized           = pi.GetIpcSubscriber<object>("Penumbra.Initialized");
        disposed              = pi.GetIpcSubscriber<object>("Penumbra.Disposed");
        preSettingsTabBarDraw = pi.GetIpcSubscriber<string, float, float, object>("Penumbra.PreSettingsTabBarDraw");
        changedItemTooltip    = pi.GetIpcSubscriber<ChangedItemType, uint, object>("Penumbra.ChangedItemTooltip");
        modAdded              = pi.GetIpcSubscriber<string, object>("Penumbra.ModAdded");
        modDeleted            = pi.GetIpcSubscriber<string, object>("Penumbra.ModDeleted");
        modMoved              = pi.GetIpcSubscriber<string, string, object>("Penumbra.ModMoved");

        initialized.Subscribe(OnInitialized);
        disposed.Subscribe(OnDisposed);
        preSettingsTabBarDraw.Subscribe(OnPreSettingsTabBarDraw);
        changedItemTooltip.Subscribe(OnChangedItemTooltip);
        modAdded.Subscribe(OnModAdded);
        modDeleted.Subscribe(OnModDeleted);
        modMoved.Subscribe(OnModMoved);

        CheckAvailable();
    }

    public void Dispose()
    {
        initialized.Unsubscribe(OnInitialized);
        disposed.Unsubscribe(OnDisposed);
        preSettingsTabBarDraw.Unsubscribe(OnPreSettingsTabBarDraw);
        changedItemTooltip.Unsubscribe(OnChangedItemTooltip);
        modAdded.Unsubscribe(OnModAdded);
        modDeleted.Unsubscribe(OnModDeleted);
        modMoved.Unsubscribe(OnModMoved);
    }

    public bool CheckAvailable()
    {
        try
        {
            Version   = apiVersion.InvokeFunc();
            Available = Version.Breaking == 5;
            if (!Available)
                Plugin.Log.Warning($"Penumbra API version {Version.Breaking}.{Version.Features} is not supported (need 5.x).");
        }
        catch
        {
            Available = false;
        }

        return Available;
    }

    private void OnInitialized()
    {
        CheckAvailable();
        PenumbraInitialized?.Invoke();
    }

    private void OnDisposed()
    {
        Available = false;
        PenumbraDisposed?.Invoke();
    }

    private void OnPreSettingsTabBarDraw(string modDirectory, float _, float __)
        => SelectedModDrawn?.Invoke(modDirectory);

    private void OnChangedItemTooltip(ChangedItemType type, uint id)
        => ChangedItemHovered?.Invoke(type, id);

    private void OnModAdded(string _)
        => ModListChanged?.Invoke();

    private void OnModDeleted(string _)
        => ModListChanged?.Invoke();

    private void OnModMoved(string _, string __)
        => ModListChanged?.Invoke();

    /// <summary> All mods as (directory, name), in Penumbra's internal index order. </summary>
    public List<(string Directory, string Name)> GetModList()
    {
        try
        {
            // Penumbra builds this dictionary by walking its mod storage in index order,
            // and a freshly built Dictionary enumerates in insertion order.
            return getModList.InvokeFunc().Select(kvp => (kvp.Key, kvp.Value)).ToList();
        }
        catch (Exception ex)
        {
            Plugin.Log.Debug(ex, "GetModList failed.");
            return [];
        }
    }

    public Dictionary<string, object?> GetChangedItems(string modDirectory, string modName)
    {
        try
        {
            return getChangedItems.InvokeFunc(modDirectory, modName);
        }
        catch (Exception ex)
        {
            Plugin.Log.Debug(ex, $"GetChangedItems failed for {modDirectory}.");
            return [];
        }
    }

    /// <summary> The collection Penumbra uses for a game object, or null. </summary>
    public (Guid Id, string Name)? GetCollectionForObject(int objectIndex)
    {
        try
        {
            var (valid, _, collection) = getCollectionForObject.InvokeFunc(objectIndex);
            return valid && collection.Item1 != Guid.Empty ? collection : null;
        }
        catch (Exception ex)
        {
            Plugin.Log.Debug(ex, $"GetCollectionForObject({objectIndex}) failed.");
            return null;
        }
    }

    /// <summary> The mod's own (non-temporary) settings in a collection, if it has any. </summary>
    public (bool Enabled, int Priority, Dictionary<string, List<string>> Options)? GetCurrentModSettings(Guid collection, string modDirectory,
        string modName)
    {
        try
        {
            var (ec, settings) = getCurrentModSettings.InvokeFunc(collection, modDirectory, modName, false);
            if ((PenumbraApiEc)ec is not PenumbraApiEc.Success || settings is not { } s)
                return null;

            return (s.Item1, s.Item2, s.Item3);
        }
        catch (Exception ex)
        {
            Plugin.Log.Debug(ex, $"GetCurrentModSettings failed for {modDirectory}.");
            return null;
        }
    }

    public PenumbraApiEc SetTemporaryModSettings(Guid collection, string modDirectory, string modName, bool enabled, int priority,
        IReadOnlyDictionary<string, IReadOnlyList<string>> options)
    {
        try
        {
            return (PenumbraApiEc)setTemporaryModSettings.InvokeFunc(collection, modDirectory, modName,
                (false, enabled, priority, options), Source, LockKey);
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning(ex, $"SetTemporaryModSettings failed for {modDirectory}.");
            return PenumbraApiEc.UnknownError;
        }
    }

    /// <summary> For the self-test: set a temporary setting the way another plugin would, with its own source and key. </summary>
    public PenumbraApiEc SetTemporaryModSettingsAs(Guid collection, string modDirectory, string modName, bool enabled, int priority,
        string source, int key)
    {
        try
        {
            return (PenumbraApiEc)setTemporaryModSettings.InvokeFunc(collection, modDirectory, modName,
                (false, enabled, priority, new Dictionary<string, IReadOnlyList<string>>()), source, key);
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning(ex, $"SetTemporaryModSettings failed for {modDirectory}.");
            return PenumbraApiEc.UnknownError;
        }
    }

    public PenumbraApiEc RemoveTemporaryModSettings(Guid collection, string modDirectory, string modName, int key = LockKey)
    {
        try
        {
            return (PenumbraApiEc)removeTemporaryModSettings.InvokeFunc(collection, modDirectory, modName, key);
        }
        catch (Exception ex)
        {
            Plugin.Log.Debug(ex, $"RemoveTemporaryModSettings failed for {modDirectory}.");
            return PenumbraApiEc.UnknownError;
        }
    }

    /// <summary>
    /// Every mod's enabled state and priority in a collection as it applies right now, inherited ones included, keyed by
    /// mod directory. Temporary settings count: Gear Preview's own, and other plugins' unless they locked them with their own
    /// key (Penumbra hides those; the mod's normal settings are returned then). Temporary says the entry is a temporary
    /// setting. Null if Penumbra can't say.
    /// </summary>
    public Dictionary<string, (bool Enabled, int Priority, bool Temporary)>? GetAllModSettings(Guid collection)
    {
        try
        {
            var (ec, settings) = getAllModSettings.InvokeFunc(collection, false, false, LockKey);
            if ((PenumbraApiEc)ec is not PenumbraApiEc.Success || settings == null)
                return null;

            var result = new Dictionary<string, (bool, int, bool)>(settings.Count, StringComparer.OrdinalIgnoreCase);
            foreach (var (directory, s) in settings)
                result[directory] = (s.Item1, s.Item2, s.Item5);
            return result;
        }
        catch (Exception ex)
        {
            Plugin.Log.Debug(ex, "GetAllModSettings failed.");
            return null;
        }
    }

    /// <summary>
    /// The option choices a mod is shown with right now in a collection: temporary settings included (a preview's), every
    /// option group filled in (defaults where nothing was chosen). Null if the mod has no settings there or Penumbra can't say.
    /// </summary>
    public Dictionary<string, List<string>>? GetEffectiveOptions(Guid collection, string modDirectory)
    {
        try
        {
            var (ec, settings) = getAllModSettings.InvokeFunc(collection, false, false, LockKey);
            if ((PenumbraApiEc)ec is not PenumbraApiEc.Success || settings == null)
                return null;

            if (settings.TryGetValue(modDirectory, out var s))
                return s.Item3;

            foreach (var (directory, other) in settings)
            {
                if (string.Equals(directory, modDirectory, StringComparison.OrdinalIgnoreCase))
                    return other.Item3;
            }

            return null;
        }
        catch (Exception ex)
        {
            Plugin.Log.Debug(ex, $"GetAllModSettings (effective options) failed for {modDirectory}.");
            return null;
        }
    }

    /// <summary>
    /// Every mod's own settings in a collection (inherited ones included, temporary settings of any plugin ignored), keyed by
    /// mod directory: what the user set up, as it applies outside previews. Null if Penumbra can't say.
    /// </summary>
    public Dictionary<string, (bool Enabled, int Priority, Dictionary<string, List<string>> Options)>? GetUserModSettings(Guid collection)
    {
        try
        {
            var (ec, settings) = getAllModSettings.InvokeFunc(collection, false, true, 0);
            if ((PenumbraApiEc)ec is not PenumbraApiEc.Success || settings == null)
                return null;

            var result = new Dictionary<string, (bool, int, Dictionary<string, List<string>>)>(settings.Count, StringComparer.OrdinalIgnoreCase);
            foreach (var (directory, s) in settings)
                result[directory] = (s.Item1, s.Item2, s.Item3);
            return result;
        }
        catch (Exception ex)
        {
            Plugin.Log.Debug(ex, "GetAllModSettings (user settings) failed.");
            return null;
        }
    }

    /// <summary> Penumbra's mod folder, or null. </summary>
    public string? GetModDirectory()
    {
        try
        {
            var dir = getModDirectory.InvokeFunc();
            return string.IsNullOrEmpty(dir) ? null : dir;
        }
        catch (Exception ex)
        {
            Plugin.Log.Debug(ex, "GetModDirectory failed.");
            return null;
        }
    }

    /// <summary> Turns a mod on or off in a collection for good, like ticking it in Penumbra. </summary>
    public PenumbraApiEc SetModEnabled(Guid collection, string modDirectory, string modName, bool enabled)
    {
        try
        {
            return (PenumbraApiEc)trySetMod.InvokeFunc(collection, modDirectory, modName, enabled);
        }
        catch (Exception ex)
        {
            Plugin.Log.Debug(ex, $"TrySetMod failed for {modDirectory}.");
            return PenumbraApiEc.UnknownError;
        }
    }

    /// <summary> Open Penumbra's window on this mod. </summary>
    public bool OpenMod(string modDirectory, string modName)
    {
        try
        {
            // Penumbra.Api TabType.Mods = 1.
            return (PenumbraApiEc)openMainWindow.InvokeFunc(1, modDirectory, modName) is PenumbraApiEc.Success or PenumbraApiEc.NothingChanged;
        }
        catch (Exception ex)
        {
            Plugin.Log.Debug(ex, $"OpenMainWindow failed for {modDirectory}.");
            return false;
        }
    }

    /// <summary> A stable text for a mod's option choices, to tell whether they changed. </summary>
    public static string OptionsKey(Dictionary<string, List<string>>? options)
        => options == null
            ? string.Empty
            : string.Join(";", options.OrderBy(kvp => kvp.Key, StringComparer.Ordinal)
                .Select(kvp => $"{kvp.Key}={string.Join("|", kvp.Value)}"));

    /// <summary>
    /// What every mod changes, keyed by mod directory. A live view into Penumbra: it throws ObjectDisposedException
    /// once Penumbra reloads its mods, so fetch it again then.
    /// </summary>
    public IReadOnlyDictionary<string, IReadOnlyDictionary<string, object?>>? GetAllChangedItems()
    {
        try
        {
            return getChangedItemAdapterDictionary.InvokeFunc();
        }
        catch (Exception ex)
        {
            Plugin.Log.Debug(ex, "GetChangedItemAdapterDictionary failed.");
            return null;
        }
    }

    public PenumbraApiEc RemoveAllTemporaryModSettings(Guid collection)
    {
        try
        {
            return (PenumbraApiEc)removeAllTemporaryModSettings.InvokeFunc(collection, LockKey);
        }
        catch (Exception ex)
        {
            Plugin.Log.Debug(ex, "RemoveAllTemporaryModSettings failed.");
            return PenumbraApiEc.UnknownError;
        }
    }
}
