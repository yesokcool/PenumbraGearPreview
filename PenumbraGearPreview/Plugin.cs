using System;
using Dalamud.Game.Command;
using Dalamud.Interface.Windowing;
using Dalamud.IoC;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using PenumbraGearPreview.Gallery;
using PenumbraGearPreview.Hover;
using PenumbraGearPreview.Ipc;
using PenumbraGearPreview.Preview;
using PenumbraGearPreview.Windows;

namespace PenumbraGearPreview;

public sealed class Plugin : IDalamudPlugin
{
    private const string Command = "/gearpreview";

    [PluginService] internal static IDalamudPluginInterface PluginInterface { get; private set; } = null!;
    [PluginService] internal static IFramework              Framework       { get; private set; } = null!;
    [PluginService] internal static ICommandManager         Commands        { get; private set; } = null!;
    [PluginService] internal static IPluginLog              Log             { get; private set; } = null!;
    [PluginService] internal static IClientState            ClientState     { get; private set; } = null!;
    [PluginService] internal static ITextureProvider        Textures        { get; private set; } = null!;
    [PluginService] internal static IDataManager            Data            { get; private set; } = null!;
    [PluginService] internal static IChatGui                Chat            { get; private set; } = null!;
    [PluginService] internal static ITextureReadbackProvider TextureReadback { get; private set; } = null!;

    private readonly Configuration     config;
    private readonly PenumbraIpc       ipc;
    private readonly ModCatalog        catalog;
    private readonly PreviewController controller;
    private readonly HoverTracker      tracker;
    private readonly WindowSystem      windows = new("PenumbraGearPreview");
    private readonly PreviewWindow     previewWindow;
    private readonly ConfigWindow      configWindow;
    private readonly GalleryWindow     galleryWindow;
    private readonly GalleryStore      galleryStore;
    private readonly GalleryCapture    galleryCapture;
    private readonly GalleryCatalog    galleryCatalog;
    private readonly SelfTest          selfTest;

    private bool userOpenedPreview;
    private bool wasActive;

    public Plugin()
    {
        Trace.Start(PluginInterface.ConfigDirectory.FullName);
        config     = PluginInterface.GetPluginConfig() as Configuration ?? new Configuration();
        ipc        = new PenumbraIpc(PluginInterface);
        catalog    = new ModCatalog(ipc);
        controller = new PreviewController(ipc, catalog, config);
        tracker    = new HoverTracker(ipc, catalog, controller, config);

        var configDir = PluginInterface.ConfigDirectory.FullName;
        galleryStore   = new GalleryStore(configDir);
        galleryCapture = new GalleryCapture(controller, catalog, ipc, galleryStore, config);
        galleryCatalog = new GalleryCatalog(catalog, ipc, controller, galleryStore, new GlamourerFavorites(configDir), galleryCapture, config);

        var glamourer = new GlamourerIpc(PluginInterface);
        var wear      = new GalleryWear(ipc, glamourer, galleryCatalog);
        previewWindow = new PreviewWindow(controller, galleryCapture, config, ipc, wear, () => configWindow!.IsOpen = true, ShowGallery);
        configWindow  = new ConfigWindow(config, ipc, tracker, controller, ShowPreviewWindow, ShowGallery);
        galleryWindow = new GalleryWindow(galleryCatalog, galleryCapture, galleryStore, controller, ipc, config, wear, ShowPreviewWindow);
        windows.AddWindow(previewWindow);
        windows.AddWindow(configWindow);
        windows.AddWindow(galleryWindow);
        selfTest = new SelfTest(controller, catalog, ipc, config, configDir, galleryCapture, galleryStore, galleryCatalog, galleryWindow, glamourer);

        PluginInterface.UiBuilder.Draw         += Draw;
        PluginInterface.UiBuilder.OpenConfigUi += OpenConfig;
        PluginInterface.UiBuilder.OpenMainUi   += ShowPreviewWindow;
        Framework.Update                       += OnFrameworkUpdate;
        ClientState.Logout                     += OnLogout;

        Commands.AddHandler(Command, new CommandInfo(OnCommand)
        {
            HelpMessage = "Open Gear Preview settings. \"/gearpreview gallery\" opens the gallery, \"/gearpreview show\" the preview window, \"/gearpreview end\" ends the current preview.",
        });

        Framework.RunOnFrameworkThread(() => controller.CleanUpLeftovers());
    }

    public void Dispose()
    {
        Commands.RemoveHandler(Command);
        ClientState.Logout                     -= OnLogout;
        Framework.Update                       -= OnFrameworkUpdate;
        PluginInterface.UiBuilder.Draw         -= Draw;
        PluginInterface.UiBuilder.OpenConfigUi -= OpenConfig;
        PluginInterface.UiBuilder.OpenMainUi   -= ShowPreviewWindow;
        windows.RemoveAllWindows();
        tracker.Dispose();
        if (galleryCapture.Scanning)
            galleryCapture.StopScan();
        galleryStore.Save();
        controller.Dispose();
        ipc.Dispose();
        Trace.Stop();
    }

    private void OnCommand(string command, string args)
    {
        switch (args.Trim().ToLowerInvariant())
        {
            case "end":
            case "stop":
            case "clear":
                controller.RequestEnd();
                break;
            case "show":
            case "window":
                ShowPreviewWindow();
                break;
            case "gallery":
                ShowGallery();
                break;
            default:
                configWindow.Toggle();
                break;
        }
    }

    private void OpenConfig()
        => configWindow.IsOpen = true;

    private void ShowPreviewWindow()
    {
        userOpenedPreview    = true;
        previewWindow.IsOpen = true;
    }

    private void ShowGallery()
        => galleryWindow.IsOpen = true;

    private void OnLogout(int type, int code)
    {
        if (galleryCapture.Scanning)
            galleryCapture.StopScan();
        controller.RequestEnd();
    }

    private void OnFrameworkUpdate(IFramework framework)
    {
        try
        {
            controller.Update();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Gear Preview update failed.");
        }

        try
        {
            galleryCapture.Update();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Gear Preview gallery update failed.");
        }

        try
        {
            selfTest.Update();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Gear Preview self-test failed.");
        }
    }

    private void Draw()
    {
        try
        {
            tracker.Draw();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Gear Preview hover tracking failed.");
        }

        // The preview window follows the preview: it opens when one starts and closes when it ends.
        var active = controller.IsActive;
        if (active && !wasActive && config.ShowPreviewWindow)
            previewWindow.IsOpen = true;
        else if (!active && wasActive && !userOpenedPreview)
            previewWindow.IsOpen = false;
        if (!previewWindow.IsOpen)
            userOpenedPreview = false;
        wasActive = active;

        windows.Draw();

        try
        {
            selfTest.Draw();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Gear Preview self-test snapshot failed.");
        }
    }
}
