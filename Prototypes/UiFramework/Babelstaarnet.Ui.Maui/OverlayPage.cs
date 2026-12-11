using System.Diagnostics;
using Microsoft.Maui.Controls.Shapes;

namespace Babelstaarnet.Ui.MauiProto;

internal sealed partial class OverlayPage : ContentPage
{
    private readonly Label word = new() { FontSize = 15, FontAttributes = FontAttributes.Bold };
    private readonly Label meaning = new() { FontSize = 12 };

    public OverlayPage()
    {
        BackgroundColor = Colors.Transparent;
        var buttons = new HorizontalStackLayout { Spacing = 6, Margin = new Thickness(0, 8, 0, 0) };
        foreach (var t in new[] { "1 Knew", "2 Don’t know", "3 Pin" }) buttons.Add(new Button { Text = t, FontSize = 10, Padding = new Thickness(6, 2) });
        word.Text = "selvfølgelig"; meaning.Text = "of course · naturally";
        Content = new Border
        {
            Margin = 8, Padding = new Thickness(12, 10), StrokeShape = new RoundRectangle { CornerRadius = 12 },
            BackgroundColor = Color.FromRgba(0xFB, 0xFA, 0xF7, 0xE6), Stroke = Color.FromRgba(0, 0, 0, 0x30), StrokeThickness = .7,
            Content = new VerticalStackLayout { Spacing = 2, Children = { word, meaning, buttons } },
        };
    }

    public Task<double> ShowWordAsync(string text)
    {
        var done = new TaskCompletionSource<double>(); long t0 = Stopwatch.GetTimestamp();
        void OnSize(object? s, EventArgs e) { Content.SizeChanged -= OnSize; done.TrySetResult(Stopwatch.GetElapsedTime(t0).TotalMilliseconds); }
        word.Text = text; meaning.Text = "meaning of " + text + new string(' ', text.Length % 3);
        // MAUI has no frame callback; next dispatcher turn after layout is the closest equivalent.
        Content.SizeChanged += OnSize;
        Dispatcher.Dispatch(() => done.TrySetResult(Stopwatch.GetElapsedTime(t0).TotalMilliseconds));
        return done.Task;
    }

    public partial void MakeOverlay(Window window);
}
