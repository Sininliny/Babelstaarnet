using Avalonia;

namespace Babelstaarnet.Ui.AvaloniaProto;

internal static class Program
{
    // Usage: BabelUiAvalonia [--perf] [--mac-panel]
    //   --perf       run the scripted measurement, print JSON, exit
    //   --mac-panel  on macOS, clicking the menu-bar icon opens the shared panel
    //                instead of the native menu (to compare both feelings)
    //   --settings   open the settings window at startup
    //   --panel      open the shared tray panel at startup
    [STAThread]
    public static int Main(string[] args) =>
        AppBuilder.Configure(() => new App(args)).UsePlatformDetect().WithInterFont().StartWithClassicDesktopLifetime(args, Avalonia.Controls.ShutdownMode.OnExplicitShutdown);
}
