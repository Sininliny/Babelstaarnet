using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;

namespace Babelstaarnet.Ui.AvaloniaProto;

internal sealed class App : Application
{
    private readonly string[] args;
    private readonly FakeShellModel model = new();
    private readonly PerfProbe perf = new("avalonia");
    private SettingsWindow? settings;
    private TrayPanelWindow? panel;
    private OverlayWindow? overlay;
    private NativeMenu? menu;

    public App(string[] args) => this.args = args;

    public override void Initialize()
    {
        Styles.Add(new FluentTheme());
        RequestedThemeVariant = ThemeVariant.Default; // follow the OS, same on both platforms
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime lifetime)
        {
            base.OnFrameworkInitializationCompleted();
            return; // designer / previewer: no desktop lifetime, nothing to show
        }
        NativeOverlay.MacAccessoryApp();
        model.SettingsRequested = ShowSettings;
        model.QuitRequested = () => lifetime.Shutdown();
        model.Changed += RefreshMenu;

        var tray = new TrayIcon
        {
            Icon = new WindowIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "tray.ico")),
            ToolTipText = "Babelstårnet",
        };
        bool macPanel = OperatingSystem.IsMacOS() && args.Contains("--mac-panel");
        if (!macPanel) { menu = BuildMenu(); tray.Menu = menu; }
        // Windows: left click = shared panel, right click = native menu (same items as the Mac menu).
        tray.Clicked += (_, _) => TogglePanel();
        TrayIcon.SetIcons(this, [tray]);

        overlay = new OverlayWindow(new NativeOverlay());
        if (args.Contains("--perf")) Dispatcher.UIThread.Post(() => _ = RunPerfAsync(lifetime), DispatcherPriority.Background);
        else overlay.ShowDemo();
        if (args.Contains("--settings")) ShowSettings(null); // open the settings window at startup (smoke tests / screenshots)
        if (args.Contains("--panel")) TogglePanel();          // open the shared tray panel at startup
        base.OnFrameworkInitializationCompleted();
    }

    private NativeMenu BuildMenu()
    {
        var m = new NativeMenu();
        foreach (var entry in ShellLayout.TrayMenu)
        {
            if (entry.Kind == ShellLayout.MenuKind.Separator) { m.Items.Add(new NativeMenuItemSeparator()); continue; }
            var item = new NativeMenuItem(entry.Title(model)) { };
            item.Click += (_, _) => entry.Run(model);
            m.Items.Add(item);
        }
        return m;
    }

    private void RefreshMenu()
    {
        if (menu is null) return;
        int i = 0;
        foreach (var entry in ShellLayout.TrayMenu)
        {
            if (menu.Items[i++] is NativeMenuItem item) item.Header = entry.Title(model);
        }
    }

    private void TogglePanel()
    {
        if (panel is { IsVisible: true }) { panel.Close(); return; }
        panel = new TrayPanelWindow(model);
        panel.ShowNearPointer();
    }

    private void ShowSettings(string? page)
    {
        if (settings is null)
        {
            settings = new SettingsWindow(model);
            settings.Closed += (_, _) => settings = null; // subscribe once per window, not on every open
        }
        if (page is not null) settings.Select(page);
        settings.Show(); settings.Activate();
    }

    private async Task RunPerfAsync(IClassicDesktopStyleApplicationLifetime lifetime)
    {
        await overlay!.ShowForPerfAsync();
        perf.MarkFirstWindow();
        var words = new[] { "hverdag", "selvfølgelig", "forsigtig", "måske", "udvikling", "nemlig", "alligevel", "sjov" };
        for (int i = 0; i < 200; i++) perf.AddOverlaySample(await overlay.MoveToWordAsync(words[i % words.Length], 200 + i % 40 * 12, 300 + i % 7 * 20));
        overlay.Hide();
        double idle = await PerfProbe.IdleCpuPercentAsync(TimeSpan.FromSeconds(30));
        Console.WriteLine(perf.Report(idle));
        lifetime.Shutdown();
    }
}
