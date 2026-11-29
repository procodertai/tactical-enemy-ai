# Verification record

## Unity 6000.6.0f1

Verified on 24 November 2026 with DepotNavigation merged into the integrated AI on Substation and Rail Depot.

- Map and gameplay checks passed on both maps, including extraction, timeout, restart and wall occlusion.
- Guard checks passed for confirmed shared sightings, role-based decisions, separate cover and flank claims, and A* arrival feedback.
- The movement regressions passed on both maps. Injured guards choose another action when retreat and cover markers are unavailable, a moving guard detours around a stationary teammate, and the template guard develops a procedural stride when it moves.
- On both maps, a critically wounded guard completed its retreat, reacquired the player and fired, then moved again after cover blocked the shot.
- On both maps, a guard patrolled with no contact, interrupted the patrol to investigate a squad sighting, then searched around the last reported position.
- Coordination passed 152 assertions. Utility AI decision checks passed, including the separate Chase Only policy.
- The one-command Windows build published both maps to `Builds/LastLight`. The packaged player initialized successfully in a headless startup check.

Run **Tactical Game → Run gameplay smoke checks**, **Coordination → Run full coordination checks**, or **Utility AI → Check decision scenarios** in the editor to repeat those checks. The Windows build command is documented in [the running guide](RUNNING.md). The older Unity 2021 preview under `Builds/Compatibility2021` records the earlier foundation stage.

## Player bot (28 November 2026)

Unity 6000.6 is the only supported editor from this date; 2021.3 was dropped.

Run:

- `Tools/check-unity-compilation.sh` passes: all game and editor C# compiles against Unity 6000.6's managed DLLs.
- An out-of-Unity console harness (a scratch project, not committed) passed the pure logic: tier profiles and sampling, aim, brain rules, the CSV row formatter and the tier/time-scale statistics (ordered tiers pass, swapped tiers fail with a message, an empty tier fails, matching 1x/4x means pass, shifted ones fail with "collect at 1x").

Run on 29 November 2026 in Unity 6000.6.0f1 batch mode on macOS (`-batchmode -executeMethod ...`):

- Tactical Game → Player Bot → Check bot logic: PASS (profiles, aim, brain).
- Tactical Game → Player Bot → Run bot smoke check: PASS (`shots=32 moved=31.8 engaged=True engagements=4`, `Artifacts/bot-checks/smoke.txt`).
- Tactical Game → Player Bot → Run round runner check: PASS.

Not yet run:

- Tactical Game → Player Bot → Run tier sanity check: not yet run. Whether the tiers come out ordered is unknown.
- Tactical Game → Player Bot → Run time-scale check: not yet run. Whether 4x matches 1x is unknown.

The new files also have no `.meta` files until Unity imports them. See [the player bot guide](PLAYER_BOT.md) for the checks and the sources behind the tier values.

## ML data logging

Run:

- `bash Tools/check-unity-compilation.sh`: printed PASS on 28 November 2026 (compile check only; this run may predate other workers' last edits).
- `uv run --python 3.12 --with-requirements ML/requirements.txt pytest ML/tests/test_convert_logs.py -q`: 18 passed. These tests use tiny hand-written CSVs and cover the Parquet round trip, dtypes, `round_key`, rejection of bad values (zero propensity, health above 1, binary 2, empty session, unknown action, negative damage, impossible label_swing, empty `forced`), unknown columns, duplicate rows, ignoring `*.old-*.csv`, `inf`/`nan` rejection, and that categories are the full fixed enum lists even when the data holds one value.

Run in Unity 6000.6.0f1 batch mode on macOS, 29 November 2026:

- Tactical Game → ML Data → Check logging logic: PASS (ml-explore, ml-csv, ml-stats).
- Tactical Game → ML Data → Run logging smoke check: the first run FAILED ("actions file missing"). Root cause: `SquadDemoDirector.Bot` only knew a bot created by the K key, so in bot collection the logger kept waiting for the bot and never started a round (and `player_control` would never have read `bot`). Fixed by making `SquadDemoDirector.Bot` fall back to the player's `PlayerBot` component. Re-run: PASS (actions=566 rows, strategy=27 rows, explored share 0.204, label formula, window_complete, round ids {0,1}, no duplicates).

Not yet run, in Unity or otherwise:

- Real data collection is in progress (300 rounds at 4x, started 29 November 2026); no finished dataset exists yet.
- Real game logs have never been produced, so `convert_logs.py` has only been tested against hand-written files. The enum names and column order are copied from the C# sources; a mismatch would show up as a validation error on the first real log.
- The `difficulty` column in `rounds.csv` and the I/Y keys: not yet run.

## ML training and search (28 November 2026)

- `uv run --python 3.12 --with-requirements ML/requirements-train.txt pytest ML/tests -q`: 102 passed, 2 skipped (full suite, run after the final-review fixes). The evaluate tests use synthetic data, including a tiny prepare, TPOT `--smoke`, grid and evaluate chain. The numbers it produces are meaningless.
- Colab runs (CPU and GPU notebooks, CU timing and ledger): not yet run (needs real logs). The notebooks are checked only for valid nbformat 4 JSON with no outputs.
- Real training on game logs, the off-policy check on real data and the exported model in Unity: not yet run.

## Scripted Squad versus Chase Only comparison

Run **Tactical Game → AI Evaluation → Run chase-only comparison** from Edit mode. This runs eight rounds using the west-first and east-first routes on both maps in both modes. Each round starts from a fresh scene. Matched runs use the same seed, weapon, perception settings, investigation speed, and round cap. The scripted player walks, interacts with both terminals, and attempts extraction.

| Mode | Extractions | Reservation conflicts | Route convergence episodes |
| --- | ---: | ---: | ---: |
| Chase Only | 4 / 4 | 0 | 2 |
| Squad | 3 / 4 | 0 | 0 |

Repeated runs of the comparison produced these same outcomes. The west-first Rail Depot route was blocked in Squad mode. The harness records a blocked route when its player fails to make progress or reach an interaction for four simulation seconds. It counts a convergence episode when two guards start heading for the same A* endpoint.

Open `Artifacts/Comparison/runs.csv` for per-round results and `Artifacts/Comparison/summary.csv` for totals and mean decision time. Decision time measures the CPU time spent scoring and selecting actions. Pathfinding and rendering run separately, and timings depend on the machine. The results describe scripted walking routes. Human playtesting is a separate part of the course evaluation.

## ML export, in-game ML mode and comparison

Ran: `bash Tools/check-unity-compilation.sh` (PASS); `pytest ML/tests/test_export.py` (32 passed, 2 skipped because ExtraTrees cannot train on NaN), which includes the C# parity harness via `Tools/run-ml-parity.sh` on synthetic models.

Not run (all Unity runtime): `MLPolicy` in play, `MLTreeModel.FromJson` with `JsonUtility`, the Tactical Game → ML Data → Check model parity menu, the F8 scoreboard, the comparison runner (Run AI comparison) and the `MLStats` cases in `Check logging logic` (the paired bootstrap was not run outside Unity either; no dotnet here). Also not re-run since the changes: the gameplay smoke checks and the Utility AI decision scenarios. No real trained model has been exported, so no Utility AI versus ML result exists.

## ML data v2 review checks (29 November 2026)

- C# compilation passed against Unity 6000.6.0f1 after the ML action override change.
- The Python 3.12 training test suite passed with 147 tests and 2 skips. All six notebooks parsed and their code cells compiled.
- The 1/60 s determinism run with seed 1 at 15:50 ICT failed. Agreement was 15/16 (93.8%, threshold 95%), with four groups whose t0 features differed across replays. In group 2, one Hold replay took 75 more damage than the other. Forced groups are recorded once and excluded from replay coverage.
- The repeat with seed 1 at 16:10 ICT passed after using scene-relative frame time for guard and squad timers during trials. Agreement was 16/16 and all 10 groups matched at t0 (`Logs/determinism-scene-clock.log`).
- A subsequent 1/60 s smoke run with seed 2 wrote 18 rows across 12 groups, of which 9 were valid. Two of the five damaged-subject groups were forced, compared with zero of the seven full-health groups. Across all 12 groups, availability was Hold 12, Investigate 3, Fire 2, Reload 1, TakeCover 1, FallBack 1, Flank 0 and Support 0.
- The earlier step-resolution check at 0.02 s versus 0.01 s failed with 6/9 agreement (66.7%, threshold 80%). After the timer fix, the 1/60 s versus 1/120 s comparison passed with 14/16 agreement (87.5%, threshold 80%). Both phases completed all ten groups. The Unity logging logic checks also passed (`Logs/task8-logic.log`).
- The full tier and time-scale suites remain unverified.

### ML data v2 pilot

- At 1/60 s, seed 11 wrote 531 rows across 317 groups in 1,188 s (3.75 s per group). Of those groups, 316 matched at t0, 30 were valid forced groups, and 201 were valid groups with at least two options. The invalid group differed on `contact_age_s` and is filtered out before training.
- Availability across all 317 groups was Hold 317, Investigate 108, Fire 61, Reload 28, TakeCover 8, FallBack 19, Flank 25 and Support 0. Group-centred action prep retains 414 pilot rows across 201 groups, covering Hold, Investigate, Fire, Flank and Reload.
- Pilot power passed. Hold–Investigate appeared in 106 groups with a paired-difference SD of 31.81 reward points. At the measured pace, a 5-point difference needs about 952 collected groups (0.99 h). The projected 2 h budget detects about 3.51 points for this pair, 5.94 for Fire–Hold, and 12.42 for Fire–Investigate. These projections are in `Artifacts/ml-checks/pilot.txt`.

### ML data v2 bulk trials

- The bulk runs produced 2,724 rows in 1,640 groups. All groups matched at t0. The first 552 groups used seed 500000. The remaining 1,088 used seed 510000 in a new session after switching on `-muteGameAudio`. The CSV and progress log agreed before restarting Unity.
- Pilot and bulk together produced 3,255 rows in 1,957 groups, with one invalid group and 198 forced groups. Availability across the 1,957 groups was Hold 1,957, Investigate 691, Fire 316, Reload 166, TakeCover 61, FallBack 108, Flank 177 and Support 0.

### ML data v2 strategy and prepared data

- The user stopped the strategy top-up early to close the Mac. The batch recorded 31 completed rounds (16 Medium and 15 Hard), yielding 631 new segments. Conversion used only rounds with completed entries in `rounds.csv`. It excluded 16 strategy rows and 193 action rows from the unfinished round. The original CSVs remain available.
- Conversion and both prepare commands passed. Prepared actions contain 2,509 rows from 1,212 paired groups (2,004 train, 505 test). Option rows were Hold 1,212, Investigate 683, Fire 301, Flank 177 and Reload 136. TakeCover, FallBack and Support contributed no paired training rows.
- Prepared strategy contains 4,986 segments across 331 rounds (4,064 train, 922 test), including 4,355 re-labelled v1 segments. The shift check found no feature above its thresholds when comparing against the 83,873 v1 action rows. Prepared data is under `Artifacts/ml-data-v2-prep/`.
- The three-second reward window can miss action benefits that arrive later.

### ML data v2 action ranking

- Selected ranking and regression XGBoost settings using the five saved training-group folds, then evaluated on the same held-out groups. Pairwise accuracy over 113 pairs with at least one point of reward difference was 80/113 for `XGBRanker`, 70/113 for `XGBRegressor` and 61/113 for the Utility AI choice. Ties count as errors.
- The ranker used `rank:pairwise`, one query and sampling weight per trial group, dense reward ranks, 48 trees, depth 3 and learning rate 0.07. Over the 243 groups with a logged Utility AI choice, the ranker's mean observed gain was 2.34 reward points (group bootstrap 95% interval −0.33 to +5.18).
- The exported ranker matched the Python model on 505 held-out rows in the C# parity harness. Maximum prediction error was 2.384 × 10⁻⁷. The candidate and metrics are under `Artifacts/ml-v2-eval/`.
- A local strategy baseline selected LightGBM by grouped training CV (RMSE 37.69; held-out RMSE 35.58). Held-out self-normalized IPW estimates were −13.98 for the model and −14.16 for Utility AI. C# parity passed all 922 held-out rows with maximum prediction error 8.603 × 10⁻⁶.

### ML data v2 comparison against a Fire-first rule

- Out of 1,212 paired action groups, 713 (58.8%) had identical rewards across all available actions. The held-out sample had 150 such groups out of 243. The action data produced 113 held-out pairs with a difference of at least one point.
- On those 113 pairs, Fire-first with Utility AI fallback ordered 77 correctly. The ranker ordered 80 correctly, the TPOT forest 76, and the tuned forest 70. The ranker gained 1.65 reward points against Fire-first over all 243 held-out groups (95% group bootstrap −0.67 to +4.17). All tuned estimators also had score intervals spanning zero against this rule.
- The strategy data includes 300 Easy, 16 Medium, and 15 Hard rounds. Of 339 explored selections that differed from the Utility AI choice, 271 selected Freestyle, 38 Contain, 28 BoundingAdvance and 2 SplitSearch. PinAndFlank and CoveredRetreat had zero departures. The comparisons for sparsely explored plays lack coverage.
- The private Kaggle jobs completed TPOT and the bounded retuning of RandomForest, XGBoost and LightGBM. The best strategy forest by grouped CV had RMSE 36.86. Its export was rejected after a maximum held-out prediction mismatch of 0.509. The LightGBM strategy baseline passed parity, with an off-policy estimate close to Utility AI.
- The existing Unity comparison measures both ML policies together against Utility AI. A Fire-first arm would answer whether learned actions improve over the simpler rule. The Unity run was deferred after this audit. Neither Parquet table logs distinct cover destinations and their outcomes. See `Artifacts/ml-v2-eval/fire-rule-audit.json` for the offline comparisons.

### SquadTacticsDemo ML Action delivery pilot

Unity 6000.6.0f1 batch checks passed for ML logic, Utility decision scenarios, strict frozen-model parity (505 rows, maximum error 2.384185791 × 10⁻⁷) and the installed Action mode. The installed smoke used ordinary gameplay timing and Utility Strategy, with 30 learned decisions, 58 scored options, 26 multiple-option selections, two choices different from Utility, and zero fallbacks. The smoke ended with a player loss.

An initial controlled smoke and a diagnostic replay failed repeatability despite equal t0 snapshots and 1,200 frames per run. The first Utility run pair returned −28 and −255. The diagnostic isolated a clear-shot difference at matching transforms with different physics phases. The evaluator now uses a 60 Hz physics step alongside its 60 Hz frame step and restores the original physics step afterward. The final controlled smoke matched all three replays across six valid runs. Independent review checked all 1,201 recorded frames per replay pair for matching gameplay state.

The primary pilot finished with 18/18 valid runs and all six complete triplets. It used only SquadTacticsDemo at Medium difficulty with a 40-second horizon, Utility Strategy and shared action timing. The reward is damage dealt − 0.5 × damage taken − 50 × guard deaths.

| Seed | Bot skill and goal | Utility | Fire-first | ML Action | ML − Utility | End for all three |
| --- | --- | ---: | ---: | ---: | ---: | --- |
| 29731001 | Pro / Objective | −200 | −200 | −300 | −100 | Player won |
| 29731002 | Pro / Hunt | −300 | −300 | −300 | 0 | Horizon |
| 29731003 | Amateur / Objective | −56.5 | −56.5 | −56.5 | 0 | Player won |
| 29731004 | Amateur / Hunt | −300 | −300 | −273 | +27 | Horizon |
| 29731005 | Casual / Objective | −4.5 | −4.5 | −4.5 | 0 | Player lost |
| 29731006 | Casual / Hunt | −255 | −255 | −255 | 0 | Horizon |
| **Mean** | | **−186** | **−186** | **−198.17** | **−12.17** | |

Fire-first made the same choices as Utility in the observed pilot. Utility and Fire-first each averaged 39 damage dealt, 233.33 taken and 2.17 guard deaths. ML Action averaged 43.5 dealt, 250 taken and 2.33 guard deaths. ML Action scored 197 options and made 120 learned decisions, with 77 multiple-option decisions, 11 choices different from Utility and zero fallbacks. All six t0 snapshot groups matched, all horizon runs reached 2,400 frames, and unsupported-option counts were zero. Both comparisons of ML Action against the baselines had a mean paired difference of −12.17, with exploratory 95% bootstrap interval [−50, +13.5] from 10,000 resamples of the six triplets. The pilot found no clear improvement or worsening. Utility remains the default, and ML Action is experimental and selectable.

The six fixed skill-by-goal cells and shared controlled timing limit this comparison to a diagnostic result. The horizon end is a valid encounter measurement. It does not measure full-mission win rates, real-player performance, or AI behavior on the default build maps.

The primary run is locally recorded in `Artifacts/ml-action-comparison/pilot-20261129T155501Z-17ddbe3f/`, with editor log `Logs/action-comparison-pilot-20261129T155457Z.log`. The model and parity fixture live in the tracked Resources directory. Generated logs and raw evidence stay local. See the [delivery handoff](superpowers/plans/2026-11-30-ml-action-delivery-HANDOFF.md) for exact rerun instructions and smoke artifact paths.
