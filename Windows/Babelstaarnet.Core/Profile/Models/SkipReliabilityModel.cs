namespace Babelstaarnet.Core.Profile.Models;

/// How far a skip can be trusted: the probability that, had a word in this
/// sentence been unknown, this reader would have shown it by hovering, given
/// how the pointer behaved over the sentence. A skip, or a probe word left
/// alone, means "understood" exactly as much as this and no more.
///
/// A skip alone is ambiguous: it may mean the word was understood, that the
/// sentence was clear enough to guess, that looking it up felt like too much
/// work, or that the reader gave up on the sentence. The model learns, for this
/// reader, which pointer behaviour goes with which.
///
/// Its labels come from words the reader needed recently (looked up between an
/// hour and a week ago), which are almost certainly still unknown: when one of
/// them turns up in a sentence, did the reader look it up again? That label
/// is unbiased in both directions, unlike labelling skips by what happened to
/// the skipped word later: a skipped word is only ever probed or looked up
/// again if the model already doubted it, and a lookup that never happens
/// leaves no event. It slightly understates diligence, because some words are
/// learnt between the two meetings, which only makes the model cautious.
///
/// Features that count lookups in the sentence itself are deliberately left
/// out: the label is a lookup in that sentence, so they would leak it.
///
/// The model starts from hand-set weights and is an online Bayesian logistic
/// regression around them: it keeps how uncertain each weight still is, so an
/// early example moves it a lot and the thousandth very little. A constant
/// step size would keep reacting to the last few dozen examples and leave
/// trust noisy long after the reader's habits are clear; noisy trust means
/// overconfident probes. A little uncertainty is added back with every
/// example so the model can still follow a reader whose habits change.
public sealed class SkipReliabilityModel
{
    public const string Name = "skip-reliability";
    public const int Version = 4;

    public static readonly string[] FeatureNames =
    [
        "bias", "difficulty", "dwellPerWord", "exitSpeed", "forward",
        "regressionsPerWord", "scrolledAway", "dwellPerWordAbsolute", "exitSpeedAbsolute",
    ];

    /// Prior: an unhurried, forward-moving pass over a sentence goes with
    /// looking up what is not understood (about 0.7); a hard sentence left in a
    /// fast flick does not (about 0.15).
    private static readonly double[] Prior = [0.5, -1.0, 0.4, -0.5, 1.0, 0.2, -0.5, 1.0, -0.5];

    /// Until the model has seen how this reader behaves, its estimates are
    /// blended with a cautious value, as if it already held this many examples
    /// at that value. A careful reader gives dozens of examples a day.
    public const double CautiousTrust = 0.3;
    public const int CautiousExamples = 40;

    /// Prior variance of each weight: how far the reader may plausibly be
    /// from the hand-set habits.
    public const double PriorVariance = 0.5;
    /// Variance added to each weight per example, so old habits fade over a
    /// few hundred examples instead of being held for ever.
    public const double Drift = 0.0005;

    private static readonly int Size = Prior.Length;
    private readonly double[] weights = (double[])Prior.Clone();
    /// Covariance of the weights, row-major.
    private readonly double[] covariance = InitialCovariance();
    private readonly double[] scratch = new double[Prior.Length];
    private RunningStats dwellPerWord, exitSpeed;

    public int Examples { get; private set; }
    public int ExamplesLookedUp { get; private set; }

    public void Reset()
    {
        Array.Copy(Prior, weights, Prior.Length);
        Array.Copy(InitialCovariance(), covariance, covariance.Length);
        dwellPerWord = default; exitSpeed = default; Examples = ExamplesLookedUp = 0;
    }

    private static double[] InitialCovariance()
    {
        var c = new double[Prior.Length * Prior.Length];
        for (int i = 0; i < Prior.Length; i++) c[i * Prior.Length + i] = PriorVariance;
        return c;
    }

    /// Features relative to this reader's own habits, so a fast reader's
    /// normal pace does not look like giving up, plus the absolute pace for
    /// the first sessions before those habits are known.
    public double[] Features(SentenceFeatures f)
    {
        int words = Math.Max(1, f.WordCount);
        double dwell = Math.Log(1 + f.DwellSeconds / words), exit = Math.Log(1 + f.ExitSpeed);
        return
        [
            1,
            (double)f.ExpectedUnknown / words,
            dwellPerWord.Z(dwell),
            exitSpeed.Z(exit),
            f.ForwardShare,
            Math.Min(1, (double)f.Regressions / words * 4),
            f.LeftByScroll ? 1 : 0,
            dwell,
            exit,
        ];
    }

    /// Below this mean speed, in line-heights per second, with no lookup, the
    /// pointer was parked over the sentence rather than used to read it.
    public const double ParkedSpeed = 0.1;

    /// The pointer sat still and nothing was looked up: the reader was reading
    /// with their eyes alone, or elsewhere. A word left alone then says
    /// nothing either way, and the session is not a pointer habit to learn.
    public static bool IsParked(SentenceFeatures f) => f.HoveredWords == 0 && f.MeanSpeed < ParkedSpeed;

    /// Learn the reader's baseline from a session after it has been scored.
    public void Observe(SentenceFeatures f)
    {
        int words = Math.Max(1, f.WordCount);
        dwellPerWord.Add(Math.Log(1 + f.DwellSeconds / words));
        exitSpeed.Add(Math.Log(1 + f.ExitSpeed));
    }

    /// The chance an unknown word in a session like this would have been
    /// looked up.
    public double Predict(double[] x) => Sigmoid(Dot(x));

    /// What evidence from a session like this is worth: <see cref="Predict"/>,
    /// held near <see cref="CautiousTrust"/> while examples are few.
    public double Trust(double[] x) =>
        (Examples * Predict(x) + CautiousExamples * CautiousTrust) / (Examples + CautiousExamples);

    /// One online step: a word the reader needed recently was in this
    /// session, and they did or did not look it up again.
    ///
    /// The update is the extended Kalman filter for logistic regression
    /// (a one-step Laplace approximation): with p the prediction and
    /// v = p(1 − p), Σ ← Σ − v·Σx(Σx)ᵀ / (1 + v·xᵀΣx), then w ← w + Σx·(y − p).
    /// It is exact arithmetic in a fixed order, so every device replaying the
    /// same events arrives at the same weights.
    public void Train(double[] x, bool lookedUp)
    {
        for (int i = 0; i < Size; i++) covariance[i * Size + i] += Drift;
        double p = Predict(x), v = p * (1 - p);
        double spread = 0;
        for (int i = 0; i < Size; i++)
        {
            double sum = 0;
            for (int j = 0; j < Size; j++) sum += covariance[i * Size + j] * x[j];
            scratch[i] = sum;
            spread += x[i] * sum;
        }
        double gain = v / (1 + v * spread);
        for (int i = 0; i < Size; i++)
        for (int j = 0; j < Size; j++)
            covariance[i * Size + j] -= gain * scratch[i] * scratch[j];
        // Σx under the updated covariance is Σx / (1 + v·xᵀΣx).
        double error = (lookedUp ? 1 : 0) - p, step = error / (1 + v * spread);
        for (int i = 0; i < Size; i++) weights[i] += step * scratch[i];
        Examples++;
        if (lookedUp) ExamplesLookedUp++;
    }

    /// How uncertain the prediction for a session like this still is: the
    /// variance of w·x.
    public double Uncertainty(double[] x)
    {
        double spread = 0;
        for (int i = 0; i < Size; i++)
        {
            double sum = 0;
            for (int j = 0; j < Size; j++) sum += covariance[i * Size + j] * x[j];
            spread += x[i] * sum;
        }
        return Math.Max(0, spread);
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
