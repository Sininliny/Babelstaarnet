namespace Babelstaarnet.Core.Profile.Models;

/// How far a skip can be trusted: the probability that a word the reader moved
/// past without hovering really was understood, given how the pointer behaved
/// over that sentence.
///
/// A skip alone is ambiguous: it may mean the word was understood, that the
/// sentence was clear enough to guess, that looking it up felt like too much
/// work, or that the reader gave up on the sentence. The model learns, for this
/// reader, which pointer behaviour goes with which, using later strong evidence
/// (Knew, Don't know, reviews and quiet probes) about the words that were
/// skipped as its labels. It starts from hand-set weights and is pulled back
/// towards them, so a handful of examples cannot swing it.
public sealed class SkipReliabilityModel
{
    public const string Name = "skip-reliability";
    public const int Version = 1;

    public static readonly string[] FeatureNames =
    [
        "bias", "engaged", "difficulty", "dwellPerWord", "exitSpeed",
        "forward", "regressionsPerWord", "scrolledAway", "rehovered",
    ];

    /// Prior: engaged, easy, unhurried sentences make skips trustworthy;
    /// hard sentences left quickly without a single lookup do not.
    private static readonly double[] Prior = [0.2, 1.2, -3.0, 0.6, -0.7, 0.6, 0.3, -0.5, 0.2];

    private const double LearningRate = 0.05;
    private const double PullToPrior = 0.01;

    private readonly double[] weights = (double[])Prior.Clone();
    private RunningStats dwellPerWord, exitSpeed;

    public int Examples { get; private set; }

    public void Reset()
    {
        Array.Copy(Prior, weights, Prior.Length);
        dwellPerWord = default; exitSpeed = default; Examples = 0;
    }

    /// Features relative to this reader's own habits, so a fast reader's
    /// normal pace does not look like giving up.
    public double[] Features(SentenceFeatures f)
    {
        int words = Math.Max(1, f.WordCount);
        double dwell = Math.Log(1 + f.DwellSeconds / words), exit = Math.Log(1 + f.ExitSpeed);
        return
        [
            1,
            f.HoveredWords > 0 ? 1 : 0,
            (double)f.ExpectedUnknown / words,
            dwellPerWord.Z(dwell),
            exitSpeed.Z(exit),
            f.ForwardShare,
            Math.Min(1, (double)f.Regressions / words * 4),
            f.LeftByScroll ? 1 : 0,
            f.Rehovers > 0 ? 1 : 0,
        ];
    }

    /// Learn the reader's baseline from a session after it has been scored.
    public void Observe(SentenceFeatures f)
    {
        int words = Math.Max(1, f.WordCount);
        dwellPerWord.Add(Math.Log(1 + f.DwellSeconds / words));
        exitSpeed.Add(Math.Log(1 + f.ExitSpeed));
    }

    public double Predict(double[] x) => Sigmoid(Dot(x));

    /// One online step towards what later evidence showed about a skip.
    public void Train(double[] x, bool understood)
    {
        double error = (understood ? 1 : 0) - Predict(x);
        for (int i = 0; i < weights.Length; i++)
            weights[i] += LearningRate * (error * x[i] - PullToPrior * (weights[i] - Prior[i]));
        Examples++;
    }

    public Dictionary<string, double> Weights()
    {
        var result = new Dictionary<string, double>(StringComparer.Ordinal);
        for (int i = 0; i < weights.Length; i++) result[FeatureNames[i]] = weights[i];
        return result;
    }

    private double Dot(double[] x)
    {
        double sum = 0;
        for (int i = 0; i < weights.Length; i++) sum += weights[i] * x[i];
        return sum;
    }

    private static double Sigmoid(double z) => 1 / (1 + Math.Exp(-Math.Clamp(z, -30, 30)));

    /// Welford running mean and variance; z-scores are clamped and stay 0
    /// until there are enough sessions to say what is normal.
    private struct RunningStats
    {
        private long count; private double mean, m2;
        public void Add(double value)
        {
            count++;
            double delta = value - mean;
            mean += delta / count;
            m2 += delta * (value - mean);
        }
        public readonly double Z(double value)
        {
            if (count < 20) return 0;
            double sd = Math.Sqrt(m2 / (count - 1));
            return sd < 1e-6 ? 0 : Math.Clamp((value - mean) / sd, -3, 3);
        }
    }
}
