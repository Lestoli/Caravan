using System;
using Caravan.Group;
using Caravan.Windows;
using Dalamud.Game.Command;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin;
using ECommons;
using ECommons.DalamudServices;

namespace Caravan;

public sealed class Plugin : IDalamudPlugin
{
    private const string Command = "/caravan";

    public Configuration Config { get; }
    public Brain Brain { get; }
    public MainWindow MainWindow { get; }
    public WindowSystem WindowSystem { get; } = new("Caravan");

    public Plugin(IDalamudPluginInterface pluginInterface)
    {
        ECommonsMain.Init(pluginInterface, this);

        Config = Svc.PluginInterface.GetPluginConfig() as Configuration ?? new Configuration();
        if(Config.ManyClients) Caravan.Game.MultiClient.Release();
        Brain = new Brain(Config);
        MainWindow = new MainWindow(this);
        WindowSystem.AddWindow(MainWindow);

        Svc.PluginInterface.UiBuilder.Draw += WindowSystem.Draw;
        Svc.PluginInterface.UiBuilder.OpenMainUi += MainWindow.Toggle;
        Svc.PluginInterface.UiBuilder.OpenConfigUi += MainWindow.Toggle;
        Svc.Framework.Update += OnFrameworkUpdate;

        Svc.Commands.AddHandler(Command, new CommandInfo(OnCommand)
        {
            HelpMessage = "Open Caravan. \"/caravan start\" and \"/caravan stop\" start or stop every linked character. \"/caravan ui\" shows or hides this client's game interface when it is hidden.",
        });
    }

    private void OnFrameworkUpdate(Dalamud.Plugin.Services.IFramework framework)
    {
        try { Brain.Update(); }
        catch(Exception ex) { Svc.Log.Error(ex, "Caravan: update failed"); }
        try { Brain.EveryFrame(); }
        catch(Exception ex) { Svc.Log.Error(ex, "Caravan: interface hiding failed"); }
        // Last thing in the frame: hold a background client to its frame rate cap.
        try { Caravan.Game.Frugal.LimitFrame(); }
        catch(Exception ex) { Svc.Log.Error(ex, "Caravan: frame limit failed"); }
    }

    private void OnCommand(string command, string args)
    {
        switch(args.Trim().ToLowerInvariant())
        {
            case "start": Brain.SetRunning(true); break;
            case "stop": Brain.SetRunning(false); break;
            case "ui": Brain.ToggleInterface(Brain.Me); break;
            default: MainWindow.Toggle(); break;
        }
    }

    public void Dispose()
    {
        Svc.Commands.RemoveHandler(Command);
        Svc.Framework.Update -= OnFrameworkUpdate;
        Svc.PluginInterface.UiBuilder.Draw -= WindowSystem.Draw;
        Svc.PluginInterface.UiBuilder.OpenMainUi -= MainWindow.Toggle;
        Svc.PluginInterface.UiBuilder.OpenConfigUi -= MainWindow.Toggle;
        WindowSystem.RemoveAllWindows();
        Brain.Dispose();
        ECommonsMain.Dispose();
    }
}
