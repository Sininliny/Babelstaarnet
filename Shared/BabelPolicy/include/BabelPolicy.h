#ifndef BABEL_POLICY_H
#define BABEL_POLICY_H
#include <stdint.h>
#if defined(_WIN32)
#define BP_API __declspec(dllexport)
#else
#define BP_API __attribute__((visibility("default")))
#endif
#ifdef __cplusplus
extern "C" {
#endif
/* Stable C ABI. No UI, filesystem, network, global state or model dependency. */
BP_API int32_t bp_version(void);
/* RGBA/BGRA, straight/premultiplied: format 0/1/2/3. Tight rows only.
   Returns 0 for invalid, oversized or uniform input. Output keeps antialiasing. */
BP_API int32_t bp_ocr_separate(const uint8_t *pixels, int32_t length, int32_t width, int32_t height,
    int32_t format, uint8_t *gray, int32_t capacity);
BP_API double bp_ocr_scale(double glyph_height, int32_t cjk, int32_t width, int32_t height, int32_t maximum);
/* Full translation: explicit request only. The legacy preference is ignored.
   0 hidden, 1 cached meaning, 2 local translation, 3 setup needed. */
BP_API int32_t bp_reading_help(int32_t requested, int32_t english_enabled, int32_t cached, int32_t local_available);
/* Small word glosses: unfamiliar/learning words get help; stable words stay Danish. */
BP_API int32_t bp_news_gloss(int32_t level, int32_t available, int32_t different);
/* Conservative editorial vocabulary bands, not CEFR or measured proficiency. */
BP_API int32_t bp_news_reader_band(int32_t known_basic, int32_t basic_total,
    int32_t known_everyday, int32_t everyday_total);
BP_API int32_t bp_news_target_budget(int32_t word_count);
/* 0 familiar Danish, 1 English replacement, 2 one small Danish learning target.
   A target requires a usable different meaning so direct help is always ready. */
BP_API int32_t bp_news_word_mode(int32_t level, int32_t word_band, int32_t reader_band,
    int32_t help_ready, int32_t targets_used, int32_t target_budget);
/* Opt-in news cards: local 09–21, >=1h apart, at most three/day, no catch-up queue. */
BP_API int32_t bp_news_popup_due(int32_t enabled, int32_t background, int32_t opted_in,
    int32_t blocked, int32_t local_hour, double elapsed_seconds, int32_t interval_minutes,
    int32_t shown_today, int32_t fresh_count);
BP_API int32_t bp_retry_delay(int32_t failures);
BP_API int32_t bp_anchor(int32_t level, int32_t supported, int32_t focus,
    int32_t new_sense, int32_t cooldown, int32_t challenge_selected);
BP_API int32_t bp_challenge(int32_t supported, int32_t reliable,
    int32_t learned_before, int32_t new_sense, int32_t help_count, int32_t budget_used);
BP_API int32_t bp_evidence(int32_t event, int32_t correct, int32_t hinted);
BP_API int32_t bp_fetch(int32_t enabled, int32_t background_enabled,
    int32_t background_request, int32_t manual, double seconds_since_attempt,
    double seconds_since_success);
BP_API int32_t bp_digest(int32_t enabled, int32_t background_enabled, int32_t notify,
    int32_t permitted, int32_t reading, int32_t quiet, int32_t sent_today, int32_t fresh_count);
BP_API int32_t bp_rewrite(int32_t source_allows, int32_t text_present,
    int32_t model_installed, int32_t reading, int32_t safe_preemption);
BP_API double bp_news_score(double age_hours, double interest, double matches,
    double readability, int32_t seen_without_update);
BP_API int32_t bp_contains(const char *text, const char *unit);
BP_API int32_t bp_same_story(const char *a, const char *b);
BP_API const char *bp_feed_url(int32_t topic);
BP_API const char *bp_rewrite_prompt(void);
BP_API int32_t bp_summary_valid(const char *source, const char *summary, const char *preservation_words);
BP_API int32_t bp_target_allowed(int32_t target_count, int32_t already_target);
/* DR: 0 public RSS metadata, 1 full-article fetch/adaptation, 2 local RSS excerpt simplification. */
BP_API int32_t bp_source_capability(int32_t capability);
/* Learner model arithmetic (see LearnerModel.c). Caller-owned plain structs,
   times in seconds since 1970, NAN for "never". Help: 0 English, 1 probe, 2 Danish. */
#define BP_BEHAVIOUR_FEATURES 9
typedef struct bp_word_memory {
    double half_life, last_evidence, last_skip_credit, probe_cooldown_until, probe_evidence, last_probe_pass;
    int32_t confirmed, reserved;
} bp_word_memory;
typedef struct bp_behaviour {
    double weights[BP_BEHAVIOUR_FEATURES];
    double covariance[BP_BEHAVIOUR_FEATURES * BP_BEHAVIOUR_FEATURES];
    double examples, looked_up;
    double dwell_count, dwell_mean, dwell_m2, exit_count, exit_mean, exit_m2;
} bp_behaviour;
typedef struct bp_calibration { double weight, lookups, margin; } bp_calibration;
BP_API double bp_required_evidence(double prior);
/* start: 0 new word, 1 likely known (probe candidate), 2 known (structural). */
BP_API void bp_memory_init(bp_word_memory *memory, int32_t start, double at);
BP_API double bp_memory_recall(const bp_word_memory *memory, double now);
BP_API double bp_memory_due(const bp_word_memory *memory, double recall);
BP_API int32_t bp_memory_help(const bp_word_memory *memory, double now);
BP_API int32_t bp_memory_level(const bp_word_memory *memory, double now);
BP_API int32_t bp_memory_pass_counts(const bp_word_memory *memory, double now);
BP_API void bp_memory_hovered(bp_word_memory *memory, double at);
BP_API void bp_memory_marked(bp_word_memory *memory, int32_t known, double at);
BP_API void bp_memory_reviewed(bp_word_memory *memory, int32_t remembered, double at);
BP_API void bp_memory_probed(bp_word_memory *memory, int32_t passed, double at, double trust, double required);
BP_API int32_t bp_memory_skipped(bp_word_memory *memory, double reliability, double at);
BP_API void bp_behaviour_init(bp_behaviour *behaviour);
BP_API void bp_behaviour_features(const bp_behaviour *behaviour, int32_t word_count, int32_t expected_unknown,
    double dwell_seconds, double exit_speed, double forward_share, int32_t regressions, int32_t left_by_scroll, double *features);
BP_API int32_t bp_behaviour_parked(int32_t hovered_words, double mean_speed);
BP_API void bp_behaviour_observe(bp_behaviour *behaviour, int32_t word_count, double dwell_seconds, double exit_speed);
BP_API double bp_behaviour_predict(const bp_behaviour *behaviour, const double *features);
BP_API double bp_behaviour_trust(const bp_behaviour *behaviour, const double *features);
BP_API void bp_behaviour_train(bp_behaviour *behaviour, const double *features, int32_t looked_up);
BP_API double bp_starting_ability(void);
BP_API double bp_prior(double ability, int32_t rank);
BP_API double bp_ability_step(double ability, int32_t rank, double trust, int32_t looked_up);
BP_API void bp_calibration_init(bp_calibration *calibration);
BP_API void bp_calibration_add(bp_calibration *calibration, int32_t looked_up, double trust);
BP_API void bp_calibration_update(bp_calibration *calibration);
#ifdef __cplusplus
}
#endif
#endif
