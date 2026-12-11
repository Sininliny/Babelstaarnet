using System.Diagnostics;
using System.Text.Json;

namespace Babelstaarnet.Ui;

/// Same measurements in both prototypes so the numbers are comparable.
/// Startup: process start to the first shown window. Overlay latency: time
/// from "new word under pointer" to the overlay's next completed layout.
public sealed class PerfProbe
{
    private readonly List<double> overlayMs = [];
    public string Framework { get; }
    public double? StartupMs { get; private set; }
    public PerfProbe(string framework) => Framework = framework;

    public void MarkFirstWindow() => StartupMs ??= (DateTime.Now - Process.GetCurrentProcess().StartTime).TotalMilliseconds;
    public void AddOverlaySample(double ms) => overlayMs.Add(ms);

    public static async Task<double> IdleCpuPercentAsync(TimeSpan window)
    {
        var p = Process.GetCurrentProcess(); var cpu0 = p.TotalProcessorTime; var t0 = Stopwatch.GetTimestamp();
        await Task.Delay(window); p.Refresh();
        var wall = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
        return (p.TotalProcessorTime - cpu0).TotalMilliseconds / wall / Environment.ProcessorCount * 100;
    }

    public string Report(double idleCpu)
    {
        var p = Process.GetCurrentProcess(); p.Refresh();
        var sorted = overlayMs.Order().ToArray();
        double Pct(double q) => sorted.Length == 0 ? double.NaN : sorted[Math.Min(sorted.Length - 1, (int)(q * sorted.Length))];
        var report = new
        {
            framework = Framework, os = Environment.OSVersion.ToString(), runtime = Environment.Version.ToString(),
            startup_ms = StartupMs, working_set_mb = p.WorkingSet64 / 1048576.0, private_mb = p.PrivateMemorySize64 / 1048576.0,
            overlay_samples = sorted.Length, overlay_p50_ms = Pct(.5), overlay_p95_ms = Pct(.95), idle_cpu_percent = idleCpu,
        };
        var json = JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(Path.Combine(AppContext.BaseDirectory, $"perf-{Framework}.json"), json);
        return json;
    }
}
