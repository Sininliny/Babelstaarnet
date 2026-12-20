#include "BabelPolicy.h"
#include <math.h>

/* The learner model's arithmetic (docs/PROFILE_SYNC.md, "Learner model").
   The reference implementation is Windows/Babelstaarnet.Core/Profile/Models;
   WindowsChecks compares the two on random sequences, and
   Tests/Shared/learner-model.json pins whole event sequences for both clients.
   State is owned by the caller; nothing here allocates or keeps globals.
   Times are seconds since 1970 as doubles; NAN means "never". */

#define DAY 86400.0
#define MIN_HALF_LIFE 0.25
#define PASSIVE_CAP 4.0
#define DANISH_THRESHOLD 0.9
#define PROBE_THRESHOLD 0.6
#define MIN_SKIP_TRUST 0.15
#define MIN_REFRESH_TRUST 0.4
#define CONFIRM_CONFIDENCE 0.9
#define MIN_CONFIRM 0.5
#define MAX_CONFIRM 2.2
#define PRIOR_WEIGHT 0.7
#define SKIP_SPACING (12 * 3600.0)
#define PROBE_SPACING (20 * 3600.0)
#define FEATURES BP_BEHAVIOUR_FEATURES

static double clampd(double v, double lo, double hi) { return v < lo ? lo : v > hi ? hi : v; }
static double maxd(double a, double b) { return a > b ? a : b; }
static double mind(double a, double b) { return a < b ? a : b; }
static double sigmoid(double z) { return 1.0 / (1.0 + exp(-clampd(z, -30, 30))); }
static double logit(double p) { return log(p / (1 - p)); }
static double confirm_evidence(void) { return -log(1 - 0.8); }

double bp_required_evidence(double prior)
{
    if (isnan(prior)) return confirm_evidence();
    return clampd(logit(CONFIRM_CONFIDENCE) - PRIOR_WEIGHT * logit(clampd(prior, 0.001, 0.999)), MIN_CONFIRM, MAX_CONFIRM);
}

void bp_memory_init(bp_word_memory *m, int32_t start, double at)
{
    m->half_life = start == 2 ? 365 : start == 1 ? PASSIVE_CAP : MIN_HALF_LIFE;
    m->last_evidence = start == 0 ? NAN : at;
    m->last_skip_credit = NAN; m->probe_cooldown_until = NAN; m->last_probe_pass = NAN;
    m->probe_evidence = 0;
    m->confirmed = start == 2;
}

double bp_memory_recall(const bp_word_memory *m, double now)
{
    if (isnan(m->last_evidence)) return 0;
    return pow(2, -maxd(0, (now - m->last_evidence) / DAY) / m->half_life);
}

double bp_memory_due(const bp_word_memory *m, double recall)
{
    if (isnan(m->last_evidence)) return NAN;
    return m->last_evidence + m->half_life * log2(1 / clampd(recall, 0.01, 0.999)) * DAY;
}

int32_t bp_memory_help(const bp_word_memory *m, double now)
{
    double p = bp_memory_recall(m, now);
    if (p >= DANISH_THRESHOLD && m->confirmed) return 2;
    if (!isnan(m->probe_cooldown_until) && now < m->probe_cooldown_until) return 0;
    return p >= PROBE_THRESHOLD ? 1 : 0;
}

int32_t bp_memory_pass_counts(const bp_word_memory *m, double now)
{
    return isnan(m->last_probe_pass) || now - m->last_probe_pass >= PROBE_SPACING;
}

void bp_memory_hovered(bp_word_memory *m, double at)
{
    m->half_life = maxd(MIN_HALF_LIFE, m->half_life * 0.6);
    m->confirmed = 0; m->probe_evidence = 0; m->last_evidence = at;
}

void bp_memory_marked(bp_word_memory *m, int32_t known, double at)
{
    if (known) { m->half_life = maxd(m->half_life * 3, 7); m->confirmed = 1; m->probe_evidence = confirm_evidence(); }
    else { m->half_life = MIN_HALF_LIFE; m->confirmed = 0; m->probe_evidence = 0; }
    m->last_evidence = at;
}

void bp_memory_reviewed(bp_word_memory *m, int32_t remembered, double at)
{
    if (!remembered) { bp_memory_marked(m, 0, at); return; }
    m->half_life = maxd(m->half_life * 2.5, 2); m->confirmed = 1; m->probe_evidence = confirm_evidence(); m->last_evidence = at;
}

void bp_memory_probed(bp_word_memory *m, int32_t passed, double at, double trust, double required)
{
    if (passed)
    {
        if (!isnan(m->last_probe_pass) && at - m->last_probe_pass < PROBE_SPACING) return;
        m->last_probe_pass = at;
        m->probe_evidence += -log(1 - clampd(trust, 0, 0.95));
        if (m->probe_evidence >= required - 1e-9) { m->half_life = maxd(m->half_life * 2, 3); m->confirmed = 1; }
        else m->half_life = mind(PASSIVE_CAP, maxd(m->half_life * 1.5, 1));
    }
    else
    {
        m->half_life = maxd(MIN_HALF_LIFE, m->half_life * 0.4);
        m->confirmed = 0; m->probe_evidence = 0;
        m->probe_cooldown_until = at + 3 * DAY;
    }
    m->last_evidence = at;
}

int32_t bp_memory_skipped(bp_word_memory *m, double reliability, double at)
{
    double grown;
    if (!isnan(m->last_skip_credit) && at - m->last_skip_credit < SKIP_SPACING) return 0;
    if (reliability < (m->confirmed ? MIN_REFRESH_TRUST : MIN_SKIP_TRUST)) return 0;
    m->last_skip_credit = at;
    grown = m->half_life * (1 + 1.5 * reliability);
    m->half_life = m->confirmed ? grown : mind(PASSIVE_CAP, maxd(m->half_life, grown));
    m->last_evidence = at;
    return 1;
}

int32_t bp_memory_level(const bp_word_memory *m, double now)
{
    switch (bp_memory_help(m, now))
    {
    case 2: return m->half_life >= 30 ? 5 : 4;
    case 1: return 3;
    default: return m->half_life >= 1 || m->probe_evidence > 0 ? 2 : 1;
    }
}

/* Behaviour layer: online Bayesian logistic regression (extended Kalman filter). */
static const double prior_weights[FEATURES] = { 0.5, -1.0, 0.4, -0.5, 1.0, 0.2, -0.5, 1.0, -0.5 };
#define PRIOR_VARIANCE 0.5
#define DRIFT 0.0005
#define CAUTIOUS_TRUST 0.3
#define CAUTIOUS_EXAMPLES 40.0
#define PARKED_SPEED 0.1

void bp_behaviour_init(bp_behaviour *b)
{
    int i;
    for (i = 0; i < FEATURES * FEATURES; i++) b->covariance[i] = 0;
    for (i = 0; i < FEATURES; i++) { b->weights[i] = prior_weights[i]; b->covariance[i * FEATURES + i] = PRIOR_VARIANCE; }
    b->examples = b->looked_up = 0;
    b->dwell_count = b->dwell_mean = b->dwell_m2 = 0;
    b->exit_count = b->exit_mean = b->exit_m2 = 0;
}

static double z_score(double count, double mean, double m2, double value)
{
    double sd;
    if (count < 20) return 0;
    sd = sqrt(m2 / (count - 1));
    return sd < 1e-6 ? 0 : clampd((value - mean) / sd, -3, 3);
}

static void running_add(double *count, double *mean, double *m2, double value)
{
    double delta;
    *count += 1;
    delta = value - *mean;
    *mean += delta / *count;
    *m2 += delta * (value - *mean);
}

void bp_behaviour_features(const bp_behaviour *b, int32_t word_count, int32_t expected_unknown, double dwell_seconds,
    double exit_speed, double forward_share, int32_t regressions, int32_t left_by_scroll, double *x)
{
    double words = word_count > 1 ? word_count : 1;
    double dwell = log(1 + dwell_seconds / words), exit_ = log(1 + exit_speed);
    x[0] = 1;
    x[1] = expected_unknown / words;
    x[2] = z_score(b->dwell_count, b->dwell_mean, b->dwell_m2, dwell);
    x[3] = z_score(b->exit_count, b->exit_mean, b->exit_m2, exit_);
    x[4] = forward_share;
    x[5] = mind(1, regressions / words * 4);
    x[6] = left_by_scroll ? 1 : 0;
    x[7] = dwell;
    x[8] = exit_;
}

int32_t bp_behaviour_parked(int32_t hovered_words, double mean_speed) { return hovered_words == 0 && mean_speed < PARKED_SPEED; }

void bp_behaviour_observe(bp_behaviour *b, int32_t word_count, double dwell_seconds, double exit_speed)
{
    double words = word_count > 1 ? word_count : 1;
    running_add(&b->dwell_count, &b->dwell_mean, &b->dwell_m2, log(1 + dwell_seconds / words));
    running_add(&b->exit_count, &b->exit_mean, &b->exit_m2, log(1 + exit_speed));
}

double bp_behaviour_predict(const bp_behaviour *b, const double *x)
{
    double sum = 0;
    int i;
    for (i = 0; i < FEATURES; i++) sum += b->weights[i] * x[i];
    return sigmoid(sum);
}

double bp_behaviour_trust(const bp_behaviour *b, const double *x)
{
    return (b->examples * bp_behaviour_predict(b, x) + CAUTIOUS_EXAMPLES * CAUTIOUS_TRUST) / (b->examples + CAUTIOUS_EXAMPLES);
}

void bp_behaviour_train(bp_behaviour *b, const double *x, int32_t looked_up)
{
    double scratch[FEATURES], p, v, spread = 0, gain, step;
    int i, j;
    for (i = 0; i < FEATURES; i++) b->covariance[i * FEATURES + i] += DRIFT;
    p = bp_behaviour_predict(b, x); v = p * (1 - p);
    for (i = 0; i < FEATURES; i++)
    {
        double sum = 0;
        for (j = 0; j < FEATURES; j++) sum += b->covariance[i * FEATURES + j] * x[j];
        scratch[i] = sum;
        spread += x[i] * sum;
    }
    gain = v / (1 + v * spread);
    for (i = 0; i < FEATURES; i++)
        for (j = 0; j < FEATURES; j++)
            b->covariance[i * FEATURES + j] -= gain * scratch[i] * scratch[j];
    step = ((looked_up ? 1 : 0) - p) / (1 + v * spread);
    for (i = 0; i < FEATURES; i++) b->weights[i] += step * scratch[i];
    b->examples += 1;
    if (looked_up) b->looked_up += 1;
}

/* Prior from frequency rank and the reader's ability. */
#define RANK_SLOPE 1.5
#define ABILITY_RATE 0.05
#define ABILITY_PULL 0.0001

double bp_starting_ability(void) { return RANK_SLOPE * log(50); }

double bp_prior(double ability, int32_t rank)
{
    return rank > 0 ? sigmoid(ability - RANK_SLOPE * log((double)rank)) : NAN;
}

double bp_ability_step(double ability, int32_t rank, double trust, int32_t looked_up)
{
    double p, gradient;
    if (rank <= 0 || trust <= 0) return ability;
    p = sigmoid(ability - RANK_SLOPE * log((double)rank));
    gradient = looked_up ? -p : trust * p * (1 - p) / (1 - trust * (1 - p));
    return ability + ABILITY_RATE * gradient - ABILITY_PULL * (ability - bp_starting_ability());
}

/* Precision calibration. */
#define CAL_TARGET 0.9
#define CAL_DECAY 0.995
#define CAL_MIN_WEIGHT 30.0
#define CAL_MAX_MARGIN 2.5

void bp_calibration_init(bp_calibration *c) { c->weight = c->lookups = 0; c->margin = 1; }

void bp_calibration_add(bp_calibration *c, int32_t looked_up, double trust)
{
    if (trust <= 0) return;
    c->weight = c->weight * CAL_DECAY + trust;
    c->lookups = c->lookups * CAL_DECAY + (looked_up ? 1 : 0);
}

void bp_calibration_update(bp_calibration *c)
{
    double optimistic, cautious;
    if (c->weight < CAL_MIN_WEIGHT) return;
    optimistic = maxd(0, c->lookups - sqrt(c->lookups)) / c->weight;
    cautious = (c->lookups + 1 + sqrt(c->lookups + 1)) / c->weight;
    if (optimistic > 1 - CAL_TARGET) c->margin = mind(CAL_MAX_MARGIN, c->margin * 1.02);
    else if (cautious < (1 - CAL_TARGET) / 2) c->margin = maxd(1, c->margin / 1.005);
}
