using System.Diagnostics;

namespace Babelstaarnet.Ui.MauiProto;

/// Same three surfaces as the Avalonia prototype: tray / menu-bar entry,
/// transparent click-through bubble, settings window with a navigation rail.
public sealed class App : Application
{
    internal static readonly FakeShellModel Model = new();
    internal static readonly PerfProbe Perf = new("maui");
    private Window? settings;

    public App()
    {
        Model.SettingsRequested = ShowSettings;
        Model.QuitRequested = () => Quit();
    }

    protected override Window CreateWindow(IActivationState? state)
    {
        // MAUI needs a first window. It becomes the bubble; settings opens on demand.
        var overlay = new OverlayPage();
        var window = new Window(overlay) { Title = "Babelstårnet bubble", Width = 280, Height = 150 };
        window.Created += (_, _) => TrayHost.Install(Model);
        // --settings: open the settings window at startup (smoke tests / screenshots), same flag as the Avalonia prototype.
        if (Environment.GetCommandLineArgs().Contains("--settings")) window.Created += (_, _) => Dispatcher.Dispatch(() => ShowSettings(null));
        window.Activated += (_, _) => { Perf.MarkFirstWindow(); overlay.MakeOverlay(window); };
        if (Environment.GetCommandLineArgs().Contains("--perf")) window.Activated += async (_, _) => await RunPerfAsync(overlay);
        return window;
    }

    private void ShowSettings(string? page)
    {
        if (settings is null)
        {
            settings = new Window(new SettingsPage(Model)) { Title = "Babelstårnet Settings", Width = 780, Height = 560 };
            settings.Destroying += (_, _) => settings = null;
            OpenWindow(settings);
        }
        if (page is not null && settings.Page is SettingsPage p) p.Select(page);
        ActivateWindow(settings);
    }

    private static bool perfStarted;
    private async Task RunPerfAsync(OverlayPage overlay)
    {
        if (perfStarted) return; perfStarted = true;
        var words = new[] { "hverdag", "selvfølgelig", "forsigtig", "måske", "udvikling", "nemlig", "alligevel", "sjov" };
        for (int i = 0; i < 200; i++) Perf.AddOverlaySample(await overlay.ShowWordAsync(words[i % words.Length]));
        double idle = await PerfProbe.IdleCpuPercentAsync(TimeSpan.FromSeconds(30));
        Console.WriteLine(Perf.Report(idle));
        Quit();
    }
}

/// Native tray / status item. Implemented per platform (Platforms/*/TrayHost.cs).
internal static partial class TrayHost
{
    public static partial void Install(IShellModel model);
}
