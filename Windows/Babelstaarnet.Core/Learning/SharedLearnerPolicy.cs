using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Babelstaarnet.Core;

// Marshaling for the learner model arithmetic in Shared/BabelPolicy/LearnerModel.c.
// The Windows client runs the C# model (Profile/Models), which is the
// reference; the Mac client runs this C port. WindowsChecks compares them.
public static class SharedLearnerPolicy
{
    private const string Library = "babel_policy";
    public const int Features = 9;

    [StructLayout(LayoutKind.Sequential)]
    public struct WordMemory
    {
        public double HalfLife, LastEvidence, LastSkipCredit, ProbeCooldownUntil, ProbeEvidence, LastProbePass;
        public int Confirmed, Reserved;
    }

    [InlineArray(Features)] public struct Vector { private double element; }
    [InlineArray(Features * Features)] public struct Matrix { private double element; }

    [StructLayout(LayoutKind.Sequential)]
    public struct Behaviour
    {
        public Vector Weights;
        public Matrix Covariance;
        public double Examples, LookedUp;
        public double DwellCount, DwellMean, DwellM2, ExitCount, ExitMean, ExitM2;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Calibration { public double Weight, Lookups, Margin; }

    /// Seconds since 1970, the C side's clock; NaN for "never".
    public static double Seconds(DateTimeOffset? at) => at is { } t ? (t.UtcTicks - DateTimeOffset.UnixEpoch.UtcTicks) / (double)TimeSpan.TicksPerSecond : double.NaN;

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] public static extern double bp_required_evidence(double prior);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] public static extern void bp_memory_init(ref WordMemory memory, int start, double at);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] public static extern double bp_memory_recall(in WordMemory memory, double now);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] public static extern double bp_memory_due(in WordMemory memory, double recall);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] public static extern int bp_memory_help(in WordMemory memory, double now);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] public static extern int bp_memory_level(in WordMemory memory, double now);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] public static extern int bp_memory_pass_counts(in WordMemory memory, double now);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] public static extern void bp_memory_hovered(ref WordMemory memory, double at);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] public static extern void bp_memory_marked(ref WordMemory memory, int known, double at);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] public static extern void bp_memory_reviewed(ref WordMemory memory, int remembered, double at);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] public static extern void bp_memory_probed(ref WordMemory memory, int passed, double at, double trust, double required);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] public static extern int bp_memory_skipped(ref WordMemory memory, double reliability, double at);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] public static extern void bp_behaviour_init(ref Behaviour behaviour);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] public static extern void bp_behaviour_features(in Behaviour behaviour, int wordCount, int expectedUnknown,
        double dwellSeconds, double exitSpeed, double forwardShare, int regressions, int leftByScroll, [Out] double[] features);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] public static extern int bp_behaviour_parked(int hoveredWords, double meanSpeed);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] public static extern void bp_behaviour_observe(ref Behaviour behaviour, int wordCount, double dwellSeconds, double exitSpeed);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] public static extern double bp_behaviour_predict(in Behaviour behaviour, double[] features);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] public static extern double bp_behaviour_trust(in Behaviour behaviour, double[] features);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] public static extern void bp_behaviour_train(ref Behaviour behaviour, double[] features, int lookedUp);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] public static extern double bp_starting_ability();
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] public static extern double bp_prior(double ability, int rank);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] public static extern double bp_ability_step(double ability, int rank, double trust, int lookedUp);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] public static extern void bp_calibration_init(ref Calibration calibration);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] public static extern void bp_calibration_add(ref Calibration calibration, int lookedUp, double trust);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] public static extern void bp_calibration_update(ref Calibration calibration);
}
