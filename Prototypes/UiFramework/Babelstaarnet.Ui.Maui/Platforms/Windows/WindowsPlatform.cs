using H.NotifyIcon;
using Microsoft.UI.Windowing;
using WinUIEx;
using MenuFlyout = Microsoft.UI.Xaml.Controls.MenuFlyout;
using MenuFlyoutItem = Microsoft.UI.Xaml.Controls.MenuFlyoutItem;
using MenuFlyoutSeparator = Microsoft.UI.Xaml.Controls.MenuFlyoutSeparator;

namespace Babelstaarnet.Ui.MauiProto;

internal static partial class TrayHost
{
    private static TaskbarIcon? icon;

    /// MAUI has no tray API; H.NotifyIcon supplies one on WinUI.
    public static partial void Install(IShellModel model)
    {
        if (icon is not null) return;
        var menu = new MenuFlyout();
        foreach (var entry in ShellLayout.TrayMenu)
        {
            if (entry.Kind == ShellLayout.MenuKind.Separator) { menu.Items.Add(new MenuFlyoutSeparator()); continue; }
            var item = new MenuFlyoutItem { Text = entry.Title(model) };
            item.Click += (_, _) => entry.Run(model);
            menu.Items.Add(item);
            model.Changed += () => item.Text = entry.Title(model);
        }
        icon = new TaskbarIcon
        {
            ToolTipText = "Babelstårnet",
            Icon = new System.Drawing.Icon(Path.Combine(AppContext.BaseDirectory, "Assets", "tray.ico")),
            ContextFlyout = menu,
            ContextMenuMode = ContextMenuMode.SecondWindow,
        };
        icon.ForceCreate();
    }
}

internal sealed partial class OverlayPage
{
    public partial void MakeOverlay(Window window)
    {
        if (window.Handler?.PlatformView is not Microsoft.UI.Xaml.Window native) return;
        // Per-pixel transparency is not built into WinUI 3; WinUIEx provides it.
        native.SystemBackdrop = new TransparentTintBackdrop();
        if (native.AppWindow.Presenter is OverlappedPresenter p) { p.SetBorderAndTitleBar(false, false); p.IsResizable = false; p.IsAlwaysOnTop = true; }
        native.AppWindow.IsShownInSwitchers = false;
        new NativeOverlay().MakeOverlay(WinRT.Interop.WindowNative.GetWindowHandle(native), clickThrough: true);
    }
}
