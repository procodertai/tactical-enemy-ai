# ML data guide

This covers the data the game logs for training an enemy decision model. Training is described under "Training and search" below. Design background: `Docs/superpowers/specs/2026-11-28-ml-enemy-ai-design.md`.

## How to collect

1. Open `SquadTacticsDemo`, press Play, and press **I** until the AI mode is Explore. Press **Y** to switch logging on.
2. Play, or press Shift+K to let the player bot play unattended (this forces Explore and logging on).
3. Stop Play mode, then run `uv run --python 3.12 --with-requirements ML/requirements.txt python ML/convert_logs.py`.

Logging only happens while the round is Playing, and all timers use game time, so pause is excluded. Logs are in `Artifacts/ml-logs/<session_id>/actions.csv` and `strategy.csv` (a build uses `Application.persistentDataPath`). Rounds are independent, so group by `round_key` (`session_id:round_id`, added by the converter) when you split data.

## What is a row

- **actions.csv**: one row per living guard every 0.2 s of game time. Inputs are what the guard knew at that moment. `chosen_action` is what it did.
- **strategy.csv**: one row per squad play segment (from one play change to the next, or round end). Inputs are taken at segment start.

Every column listed below exists in both files only where marked. Context columns (both files): `session_id, round_id, seed, t_s, player_control, player_invulnerable, time_scale, difficulty, ai_mode`, then bot-only columns `bot_skill, bot_goal, reaction_s, aim_error_deg, overshoot, turn_speed_deg, burst_shots, burst_pause_s, reload_below, cover_chance, peek_s, aggression, memory_s`. These are filters, not features. Training should use only bot rows.

## Types

| Kind | Columns |
|---|---|
| Binary (`0`/`1`) | `player_invulnerable, is_reloading, sees_player, has_clear_shot, has_contact, heard_noise, planned_movement, arrived, blocked, cover_required, covered_by_partner, in_shelter, can_move, avail_*, forced, explored, died_3s, window_complete, knows_target` |
| Ordinal | `difficulty` (Easy < Medium < Hard) |
| Nominal | `player_control` (bot, manual, scripted), `ai_mode` (UtilityAI, Explore), `bot_skill`, `bot_goal`, `current_play`, `prev_play`, `chosen_play`, `role`, `own_signal`, `partner_signal`, `move_action`, `prev_action`, `utility_choice`, `chosen_action`, `end_reason` (play_change, round_end, log_off; log_off means logging was switched off with Y mid-round) |
| ID (not features) | `session_id`, `round_id`, `guard_id` |
| Numeric | everything else |

An empty cell means the value did not exist at that moment (for example `contact_distance` with no contact). It is never filled with 0. Only these may be empty: the bot-only columns and `seed`; in actions `contact_distance, contact_age_s, partner_signal, prev_action, commit_age_s`; in strategy `prev_play, contact_age_s, min_health, mean_health, label_swing_per_s`.

## Label

`label_swing = dmg_dealt - dmg_taken - died x guard max health`, measured over the 3 s after the decision (actions) or over the segment (strategy). Strategy also has `label_swing_per_s = label_swing / duration_s`, because segments vary in length. Damage the guard's shots do to the player counts as dealt. A row whose window was cut off by round end has `window_complete = 0` and a partial window.

## Propensity and exploration

In Explore mode, about 20% of decisions pick a random available option and keep it for 1 s (plays: held at least their minimum hold). `propensity` is the probability that the logging policy picked the row's choice, with k available options: the Utility AI choice is `0.8 + 0.2/k`, any other available option is `0.2/k`. It is 1 in UtilityAI mode and on forced rows. Hard rules (reloading in progress, empty-magazine reload, Shelter or Retreater move) are never overridden; those rows have `forced = 1`. Use `propensity` for off-policy weighting; `explored` marks random picks. Rows inside a 1 s exploration commit (`commit_age_s > 0`) reuse the pick's propensity, so for inverse-propensity weighting use the `commit_age_s == 0` row as the decision, or treat the committed rows as one decision. Strategy segments opened at round start or when logging is switched back on have an empty `prev_play`, `explored = 0` and `propensity = 1`. Action features are a snapshot taken when the guard scored its options, before it fires, reloads or moves that frame, so they never reflect the chosen action.

## Conversion checks

`convert_logs.py` refuses to write anything (exit 1) if any file has the wrong columns or order, an empty required cell, a binary other than 0/1, an unknown enum name, `health01`, `min_health` or `mean_health` outside 0 to 1, `propensity` outside (0, 1], a non-finite number (`inf`, `-inf`, `nan`), a negative count or damage, a `label_swing` larger than damage dealt minus damage taken, or an exact duplicate row. Files named `*.old-*.csv` are ignored. Categorical columns always use the fixed enum category lists (difficulty ordered Easy, Medium, Hard), never categories inferred from the data. On success it prints row count, rounds, explored share and the `label_swing` distribution.

## Training and search

Code is in `ML/` (pins in `ML/requirements-train.txt`, Python 3.12). Training rows are bot rows in Explore mode; actions also need `forced = 0` and `window_complete = 1`. Targets: `label_swing` (actions), `label_swing_per_s` (strategy). The candidate option is a one-hot input, so a model scores one option at a time.

Run locally (from the repo root; `P="uv run --python 3.12 --with-requirements ML/requirements-train.txt python"`), per kind `actions` and `strategy`:

1. `$P ML/prepare.py --kind K --out OUT/prep` filters, encodes (fixed enum lists, `feature_spec.json` is the contract with the C# exporter) and splits: 20% of rounds held out, 5 `GroupKFold` folds over the rest in `splits.json`. It refuses below 300 rounds / 2,000 strategy rows unless `--allow-small` (then the output is marked SMOKE).
2. `$P ML/run_tpot.py --prep OUT/prep/K --out OUT/tpot --minutes M --cu-per-hour R --budget-cu B` runs TPOT with its full default regressor space plus LightGBM. Outputs: `tpot_evaluated.csv` (every pipeline with CV RMSE), `family_table.csv` (best pipeline per final-estimator family), `tpot_best_overall.py` / `tpot_best_single.py`, `tpot_summary.json` (winner, top tree family, plain versus inverse-propensity-weighted CV RMSE and which is better).
3. `$P ML/run_grid.py --prep ... --tpot OUT/tpot/K --out OUT/grid --target winner|tree --device cpu|cuda --cu-per-hour R --budget-cu B` grid-searches the winner (and the top tree family when the winner is not one) in checkpointed chunks, aborting if the estimated CU exceeds the budget. Outputs: `grid_<target>_results.csv`, `grid_<target>_best.joblib` and `.json`.
4. `$P ML/evaluate.py --prep OUT/prep/K --tpot OUT/tpot/K --grid OUT/grid/K --data Artifacts/ml-data --out OUT/eval/K`.

On Colab, run the same steps from `ML/notebooks/cpu_search.ipynb` (prepare, TPOT, sklearn grids, evaluate) and `gpu_search.ipynb` (XGBoost/LightGBM grids); the operator steps and CU rules are in `ML/COLAB.md`. The notebooks keep a CU ledger (`last-light-ml/cu_ledger.csv`: `time,notebook,step,kind,target,cu_spent`) and pass each launch its bucket's remaining CU (TPOT 25, grid 55, smoke 7; the 10 CU reserve is never offered; code in `ML/mlsearch/ledger.py`). Data stays on Google Drive.

How the results table is built (`results.csv`: `family, source, cv_rmse, cv_mae, test_rmse, test_mae, exportable, ipw_used`): one row per algorithm family for "TPOT best" (that family's best pipeline from `family_table.csv`; its CV RMSE and MAE are both recomputed with the same refit, weights and imputer rule as the test numbers, so they can differ from TPOT's own logged score, refit on all training rows behind a median imputer unless the final estimator takes NaN) and one per family for "GridSearch best" (the saved `.joblib`). CV numbers use the saved folds; the held-out test rounds are used only here, and choices in `report.md` (best overall, best single estimator, best exportable tree model and its gap) are by CV RMSE, not test. `exportable` means a single DecisionTree, RandomForest, ExtraTrees, XGBoost or LightGBM estimator with at most a scaler before it, checked by running `export_trees.export_model` on the fitted object, so a pipeline with an imputer is not exportable. Trees that take NaN natively (DecisionTree, RandomForest, XGBoost, LightGBM, HistGradientBoosting) are refit without an imputer. `ipw_used` says whether the row was fit with `1/propensity` weights (used when `tpot_summary.json` has `ipw_better`).

`offpolicy.json` checks the best-CV model on the explored held-out rows only. For each row it scores every available option (actions: the row's `move_action`, Reload, Fire, Hold, where available; strategy: plays with `avail_<play>`) and takes the argmax. A tie for the best score goes to `utility_choice` if it is among the tied options, otherwise to the first tied option in enum order. It then reports, for rows where that pick equals the option actually taken, `n`, `mean_realized_label` (plain mean of the logged label) and `ipw_mean_label` (self-normalized inverse-propensity estimate, sum(label/propensity) / sum(1/propensity)), next to the same numbers for `utility_choice`. The plain mean is only indicative: conditioning on "pick equals taken" favours rows whose taken option was likely under the logging policy, and propensities differ by row. The IPW number corrects for that, but it is noisy when counts are small or propensities are small.

Flow C (the split of work between Colab and your machine): collect and convert locally, upload `ML/` and the Parquet to Drive, run CPU then GPU notebook on Colab, copy `out/` back, check `report.md`, then export the chosen model: `evaluate.py` saves `best_overall.joblib` and `best_exportable.joblib` next to `report.md`, and `report.md` prints the exact `python ML/export_trees.py --model ... --prep ... --data ...` command for the exportable one (a refit TPOT row has a file too, not only grid winners).

TPOT resume: `run_tpot.py` writes `tpot_evaluated.csv` after every 2-generation chunk and keeps it on a rerun, but a rerun starts a fresh `--minutes` budget (it does not continue the population). The notebook therefore caps each run at 600 min per kind, writes a provisional ledger row at launch (corrected afterwards), skips kinds whose `tpot_summary.json` says `final: true`, and budgets from the whole remaining TPOT bucket, so reruns cannot overspend it. Grid launches get an equal share of the grid bucket (remaining / launches left, across both notebooks); evaluate runs in the CPU notebook only.

## Export and in-game ML

Export a trained tree model with at most a scaler before it. The exporter also accepts an action `XGBRanker` fitted with `rank:pairwise`.

`python ML/export_trees.py --model <joblib> --prep <dir> --data Artifacts/ml-data --out Assets/TacticalGame/Resources/ML [--use-in-game true|false]`

It writes `action_model.json` / `strategy_model.json` plus `*_parity.json` (encoded rows and Python predictions) and a `switchMargin` (0.07 x std of the training target for strategy, 0 for actions). The JSON key `useInGame` (CLI `--use-in-game false`) keeps a model out of play, for example a strategy model that lost to the Utility AI on the held-out test. Then run the Unity menu **Tactical Game/ML Data/Check model parity**: C# encoding must equal Python's and predictions must match within 1e-4. `bash Tools/run-ml-parity.sh` runs the same C# model code outside Unity on synthetic models. ML mode replaces only the option scores; availability gates, forced rules, `SquadTactics.Assign` and `CoveredRetreat`'s interrupt stay the Utility AI's, and ties go to the Utility AI choice. A missing or unreadable file falls back to the Utility AI for that level and the HUD says which.

## Play and verify ML Action

Open this project in Unity 6000.6.0f1, load `Assets/TacticalGame/Scenes/SquadTacticsDemo.unity`, enter Play mode, and use **I** to select **ML Action**. Utility AI stays the default. ML Action scores legal guard actions with the tracked `Assets/TacticalGame/Resources/ML/action_model.json`, uses Utility Strategy, and honors hard rules. A chosen action can hold for three seconds, with an immediate interruption for a forced rule or an unavailable action. Utility breaks model ties when among the tied choices. The legacy **ML** mode and **Explore** remain available.

From a fresh `thien-ml` checkout, the model and matching `action_parity.json` are already in Resources. In Edit mode, use the **Tactical Game → ML Data** menu:

- **Check model parity** checks installed model encoding and predictions.
- **Check installed Action mode** plays one bot round using the ordinary ML Action mode and checks model activity.
- **Run Action comparison smoke** exercises the three controlled policies and their same-seed replays.
- **Run Action comparison** runs the six matched seed triplets. All three arms use Utility Strategy, Medium difficulty, a fixed 60 Hz simulation and physics step, the same decision cadence and hold, and a 40-second horizon. Fire-first uses Fire if legal and Utility as fallback. Reward is guard damage dealt minus half of damage taken minus 50 per guard death.

The pilot found no clear reward improvement from ML Action. The paired estimate was −12.17 points versus either baseline, with a diagnostic 95% interval of [−50, +13.5]. ML Action stays experimental and selectable. The evidence applies to the controlled SquadTacticsDemo setup. Substation and Rail Depot in the default build use a different AI path.

For exact batch commands, frozen run order, hashes, and artifact locations, see the [delivery handoff](superpowers/plans/2026-11-30-ml-action-delivery-HANDOFF.md). Per-seed results and failed smoke history are in [verification](VERIFICATION.md).

## Action trials (ML data v2)

`MLTrialRunner` plays one controlled encounter per scene load at time scale 1, with both `Time.captureFramerate` and `Time.captureDeltaTime` set. The default step is 1/60 s. The runner samples a situation from `Artifacts/ml-data/trial_situations.json`, places the guard and bot on walkable cells, sets health and ammo, then freezes the bot while the guard holds for a 1 s warmup. At t0, it reads all eight availability flags, enables the bot and forces one option for 3 s. The `bot_aware` column records whether the bot starts facing the subject with seeded memory. The subject is chosen by the sampled role when available, with a seeded fallback.

The runner writes each complete group together to `Artifacts/ml-logs/<session>/trials.csv`. It tries each available option `-replicates` times. A forced group records one rule action with no replay. A change in availability or starting features sets `group_valid=0`. Early endings set `window_complete=0`. The reward logs damage dealt to the player, damage taken by the subject, and whether the subject died. The v1 logger is off during trials, and the converter accepts trial inputs only from `trials-*` directories with session-qualified group IDs.

Batch (no `-quit`; exit 0 = PASS, 1 = FAIL; the situations file must exist):

```
Unity -batchmode -projectPath <repo> -executeMethod TacticalGame.Editor.MLTrialChecks.TrialsBatch -groups 3 -seed 1 -wallHours 0.1 -situations Artifacts/ml-data/trial_situations.json -logFile Logs/trials.log
```

Pass `-groups`, `-seed`, `-wallHours`, `-stepDt`, `-replicates`, `-situations` or `-stratum` as needed. Results go to `Artifacts/ml-checks/trials.txt`. Each line in `trials-progress.txt` reports a group's wall time and whether placement constraints were relaxed. `DeterminismBatch` replays each non-forced option twice and writes `determinism.txt`. It requires identical t0 cells and at least 95% agreement within the 1-point damage tolerance and on death. `StepResolutionBatch` compares the requested step with half that step and writes `step-resolution.txt`, with an 80% agreement threshold.

Add `-muteGameAudio` to the Unity batch command to mute the Squad Tactics demo during action or strategy collection.

Known limits: which options are available is decided by the squad play, not by the sampled situation, so Flank, TakeCover, Support and Reload are rare (about 2 options per group on average in the first 12-group runs); a guard that sees the player is alerted directly at setup instead of waiting for awareness to build.

## Verification scope

See [verification](VERIFICATION.md) for data collection, offline metrics, Unity parity, installed Action smoke, and the controlled comparison. The delivery checks cover the Unity Editor demo, while the pilot's six seed blocks provide diagnostic evidence for its tested bot profiles and horizon.
