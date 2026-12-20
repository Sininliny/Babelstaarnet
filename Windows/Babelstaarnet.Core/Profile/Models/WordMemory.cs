namespace Babelstaarnet.Core.Profile.Models;

/// How much help a word should get in the reading line.
public enum WordHelp
{
    /// Replace the Danish word with its English meaning.
    English = 0,
    /// Probably understood but not yet confirmed: a candidate for a quiet
    /// probe, otherwise still shown in English.
    Probe = 1,
    /// Leave the word in Danish.
    Danish = 2,
}

/// One word's estimated memory: a half-life in days, so the chance it is
/// still recalled is 2^(-elapsed / halfLife). Strong evidence moves it a lot,
/// a skip moves it a little in proportion to how trustworthy the skip was, and
/// no number of skips alone can make a word "known": that needs Knew, a
/// remembered review, or a passed quiet probe.
public sealed class WordMemory
{
    public const double MinimumHalfLifeDays = 0.25;
    /// Highest half-life skips alone can reach.
    public const double PassiveCapDays = 4;
    public const double DanishThreshold = 0.9;
    public const double ProbeThreshold = 0.6;
    /// Least trust a skip needs to count at all.
    public const double MinimumSkipTrust = 0.15;
    /// Least trust a skip needs to keep a confirmed word in Danish: higher,
    /// because nothing else would notice a word quietly forgotten by a reader
    /// who seldom looks words up.
    public const double MinimumRefreshTrust = 0.4;
    /// Evidence a word needs from passed probes before it is confirmed when
    /// nothing is known about how common it is: what one probe passed by a
    /// careful, engaged reader gives (trust 0.7). A reader who rarely looks
    /// words up needs several passes on separate days.
    public static readonly double ConfirmEvidence = -Math.Log(1 - 0.8);
    /// Confidence a word must reach, prior and probes together, to go back to
    /// Danish.
    public const double ConfirmConfidence = 0.9;
    /// However likely the prior makes a word, a confirmation needs at least
    /// one real pass; however unlikely, it is reachable in a few good ones.
    public const double MinimumConfirmEvidence = 0.5, MaximumConfirmEvidence = 2.2;

    /// Share of the prior's log-odds that counts towards confirmation. A rank
    /// list is one curve for the whole language; a reader's own curve is
    /// usually flatter (they miss some very common words and know some rare
    /// ones), so taken at face value the prior is overconfident exactly on the
    /// common words a quiet probe is most often spent on.
    public const double PriorWeight = 0.7;

    /// Evidence needed when the prior chance the reader knows the word is
    /// <paramref name="prior"/>: enough to lift it to <see cref="ConfirmConfidence"/>.
    public static double RequiredEvidence(double? prior) => prior is not { } p ? ConfirmEvidence
        : Math.Clamp(Logit(ConfirmConfidence) - PriorWeight * Logit(Math.Clamp(p, 0.001, 0.999)), MinimumConfirmEvidence, MaximumConfirmEvidence);

    private static double Logit(double p) => Math.Log(p / (1 - p));
    private static readonly TimeSpan SkipSpacing = TimeSpan.FromHours(12);
    /// Passed probes closer together than this count once: the same reader in
    /// the same mood is not independent evidence.
    private static readonly TimeSpan ProbeSpacing = TimeSpan.FromHours(20);

    public double HalfLifeDays { get; private set; } = MinimumHalfLifeDays;
    public DateTimeOffset? LastEvidence { get; private set; }
    public DateTimeOffset? LastSkipCredit { get; private set; }
    /// Set by strong positive evidence, cleared by strong negative evidence.
    public bool Confirmed { get; private set; }
    /// After a failed probe the word is not probed again for a while.
    public DateTimeOffset? ProbeCooldownUntil { get; private set; }
    /// Evidence from passed probes since the word was last shown to be
    /// unknown, in nats: each pass adds -ln(1 - trust).
    public double ProbeEvidence { get; private set; }
    public DateTimeOffset? LastProbePass { get; private set; }

    /// Whether a probe passed now would add evidence: passes closer together
    /// than <see cref="ProbeSpacing"/> count once, so probing the word again
    /// so soon could only take it back.
    public bool PassWouldCount(DateTimeOffset now) => LastProbePass is not { } last || now - last >= ProbeSpacing;

    public static WordMemory Known(DateTimeOffset at) => new() { HalfLifeDays = 365, LastEvidence = at, Confirmed = true };

    /// A word met for the first time that the reader very probably knows,
    /// going by how common it is and how far they read: a probe candidate
    /// straight away, but still not Danish until a probe or Knew confirms it.
    public static WordMemory Likely(DateTimeOffset at) => new() { HalfLifeDays = PassiveCapDays, LastEvidence = at };

    public double Recall(DateTimeOffset now)
    {
        if (LastEvidence is not { } last) return 0;
        double days = Math.Max(0, (now - last).TotalDays);
        return Math.Pow(2, -days / HalfLifeDays);
    }

    /// When the chance of recall falls to <paramref name="recall"/>, or null
    /// when there is no evidence yet.
    public DateTimeOffset? DueAt(double recall) =>
        LastEvidence is { } last ? last.AddDays(HalfLifeDays * Math.Log2(1 / Math.Clamp(recall, 0.01, 0.999))) : null;

    public WordHelp Help(DateTimeOffset now)
    {
        double p = Recall(now);
        if (p >= DanishThreshold && Confirmed) return WordHelp.Danish;
        if (ProbeCooldownUntil is { } until && now < until) return WordHelp.English;
        return p >= ProbeThreshold ? WordHelp.Probe : WordHelp.English;
    }

    /// The reader looked the word up: they needed it, and just saw it. That
    /// is the clearest sign there is that the word is not known, whatever was
    /// believed before, so it always ends confirmation and restarts the probe
    /// evidence; a word looked up while it was shown in Danish goes back to
    /// English (or a probe candidate) at once.
    public void Hovered(DateTimeOffset at)
    {
        HalfLifeDays = Math.Max(MinimumHalfLifeDays, HalfLifeDays * 0.6);
        Confirmed = false; ProbeEvidence = 0;
        LastEvidence = at;
    }

    public void MarkedUnknown(DateTimeOffset at)
    {
        HalfLifeDays = MinimumHalfLifeDays; Confirmed = false; ProbeEvidence = 0; LastEvidence = at;
    }

    public void MarkedKnown(DateTimeOffset at)
    {
        HalfLifeDays = Math.Max(HalfLifeDays * 3, 7); Confirmed = true; ProbeEvidence = ConfirmEvidence; LastEvidence = at;
    }

    public void Reviewed(bool remembered, DateTimeOffset at)
    {
        if (!remembered) { MarkedUnknown(at); return; }
        HalfLifeDays = Math.Max(HalfLifeDays * 2.5, 2); Confirmed = true; ProbeEvidence = ConfirmEvidence; LastEvidence = at;
    }

    /// A quiet probe: the word was left in Danish in the bridged line.
    /// <paramref name="trust"/> is the chance the reader would have hovered it
    /// had they not known it (see <see cref="SkipReliabilityModel.Trust"/>).
    /// A failure always counts in full; a pass counts in proportion to trust.
    /// <paramref name="required"/> is the evidence this word needs, from
    /// <see cref="RequiredEvidence"/>.
    public void Probed(bool passed, DateTimeOffset at, double trust = 0.7, double? required = null)
    {
        if (passed)
        {
            if (LastProbePass is { } previous && at - previous < ProbeSpacing) return;
            LastProbePass = at;
            ProbeEvidence += -Math.Log(1 - Math.Clamp(trust, 0, 0.95));
            if (ProbeEvidence >= (required ?? ConfirmEvidence) - 1e-9)
            {
                HalfLifeDays = Math.Max(HalfLifeDays * 2, 3);
                Confirmed = true;
            }
            else HalfLifeDays = Math.Min(PassiveCapDays, Math.Max(HalfLifeDays * 1.5, 1));
        }
        else
        {
            HalfLifeDays = Math.Max(MinimumHalfLifeDays, HalfLifeDays * 0.4);
            Confirmed = false;
            ProbeEvidence = 0;
            ProbeCooldownUntil = at.AddDays(3);
        }
        LastEvidence = at;
    }

    /// Moved past without a lookup. <paramref name="reliability"/> is the
    /// chance this skip means the word was understood.
    public bool Skipped(double reliability, DateTimeOffset at)
    {
        if (LastSkipCredit is { } previous && at - previous < SkipSpacing) return false;
        if (reliability < (Confirmed ? MinimumRefreshTrust : MinimumSkipTrust)) return false;
        LastSkipCredit = at;
        double grown = HalfLifeDays * (1 + 1.5 * reliability);
        HalfLifeDays = Confirmed ? grown : Math.Min(PassiveCapDays, Math.Max(HalfLifeDays, grown));
        LastEvidence = at;
        return true;
    }
}
