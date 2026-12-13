using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Threading;

namespace Babelstaarnet.Ui.AvaloniaProto;

/// Transparent, topmost, non-activating, click-through hover bubble. The card
/// itself is shared XAML-free UI; only MakeOverlay() is per-OS.
internal sealed class OverlayWindow : Window
{
    private readonly IOverlayPlatform platform;
    private readonly TextBlock word = new() { FontSize = 15, FontWeight = FontWeight.SemiBold };
    private readonly TextBlock meaning = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap, MaxWidth = 240 };
    private readonly TextBlock state = new() { FontSize = 10, Opacity = .7 };
    private bool clickThrough = true;

    public OverlayWindow(IOverlayPlatform platform)
    {
        this.platform = platform;
        WindowDecorations = WindowDecorations.None;
        // Plain per-pixel transparency only: asking for AcrylicBlur first makes Windows 11 paint a blurred,
        // tinted backdrop over the whole window rectangle, so the margin around the card shows as a dark box.
        TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
        // The card colours are fixed (light), so keep its text light-theme even when the OS is dark.
        RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Light;
        Background = Brushes.Transparent;
        Topmost = true; ShowActivated = false; ShowInTaskbar = false; CanResize = false;
        SizeToContent = SizeToContent.WidthAndHeight;
        Content = Card();
        Opened += (_, _) => ApplyNative();
    }

    private Control Card()
    {
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(0, 8, 0, 0) };
        foreach (var (key, title) in new[] { ("1", "Knew"), ("2", "Don’t know"), ("3", "Pin") })
            buttons.Children.Add(new Button { Content = key + " " + title, FontSize = 10, Padding = new Thickness(6, 2) });
        var stack = new StackPanel { Spacing = 2 };
        stack.Children.Add(word); stack.Children.Add(meaning); stack.Children.Add(state); stack.Children.Add(buttons);
        return new Border
        {
            Margin = new Thickness(8), Padding = new Thickness(12, 10), CornerRadius = new CornerRadius(12), MinWidth = 180,
            Background = new SolidColorBrush(Color.FromArgb(0xE6, 0xFB, 0xFA, 0xF7)), BorderBrush = new SolidColorBrush(Color.FromArgb(0x30, 0, 0, 0)), BorderThickness = new Thickness(.7),
            BoxShadow = BoxShadows.Parse("0 4 16 0 #33000000"), Child = stack,
        };
    }

    private void ApplyNative()
    {
        var handle = TryGetPlatformHandle();
        if (handle is null) return;
        // macOS hands back the NSView; the NSWindow is exposed on the same object.
        nint native = handle.GetType().GetProperty("NSWindow")?.GetValue(handle) is nint ns && ns != 0 ? ns : handle.Handle;
        platform.MakeOverlay(native, clickThrough);
    }

    /// The real app flips this while the hold modifier is down, so the reader can click Knew / Pin.
    public void SetClickThrough(bool value) { clickThrough = value; ApplyNative(); state.Text = value ? "click-through" : "interactive (hold key down)"; }

    public void ShowDemo()
    {
        word.Text = "selvfølgelig"; meaning.Text = "of course · naturally"; Position = new PixelPoint(400, 300); Show();
        SetClickThrough(true);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        timer.Tick += (_, _) => SetClickThrough(!clickThrough); timer.Start();
    }

    public Task ShowForPerfAsync()
    {
        var shown = new TaskCompletionSource();
        Opened += (_, _) => RequestAnimationFrame(_ => shown.TrySetResult());
        word.Text = "start"; meaning.Text = "…"; Show();
        return shown.Task;
    }

    /// Time from "new word under the pointer" until the next frame that includes it.
    public Task<double> MoveToWordAsync(string text, int x, int y)
    {
        var done = new TaskCompletionSource<double>(); long t0 = Stopwatch.GetTimestamp();
        word.Text = text; meaning.Text = "meaning of " + text; Position = new PixelPoint(x, y);
        RequestAnimationFrame(_ => done.TrySetResult(Stopwatch.GetElapsedTime(t0).TotalMilliseconds));
        return done.Task;
    }
}
