# HANDOFF: ML data v2 (read this first)

For current ML Action delivery and fresh-checkout instructions, use the [active delivery handoff](2026-11-30-ml-action-delivery-HANDOFF.md). This document records the earlier data and training campaign.

Written 2026-11-29 ~15:35 +07 by the orchestrating Claude session, for the coding agents that continue this work. Read it top to bottom before touching anything.

## 1. The big picture (why this exists)
"Last Light" (this Unity 6000.6 repo) replaces its hand-written Utility AI with learned tree models in two places:
- **action**: which action a guard takes (EnemyAction);
- **strategy**: which squad play the team runs (SquadPlay).

The models are trained in Python (TPOT, then GridSearchCV; RF/XGBoost/LightGBM), exported to JSON, and evaluated in C# in-game (`MLPolicy`).

**v1 failed for actions.** It used 300 natural bot rounds with 20% exploration, labelled by a 3 s health swing. The action model could not tell actions apart:
- the option features carried 2.2% of the importance;
- swapping the option moved the prediction by about 4 hp, against about 60 hp of noise.

The cause was the data. The audit is in `Docs/superpowers/specs/2026-11-29-ml-data-v2-findings.md`.

**v2** (this work) recollects data with better quality:
- **Action data from controlled, deterministic, paired trials.** Same starting situation and seed, one trial per available action, each held for 3 s, with a new reward.
- **Strategy data:** the v1 strategy segments re-labelled with the new reward plus the round outcome, and a short natural top-up.
- **In-game:** the ML mode now holds the chosen action for 3 s, matching how it was measured.

## 2. Documents (authority order)
1. **Spec (binding):** `Docs/superpowers/specs/2026-11-29-ml-data-v2-design.md`. Read all of it, especially the sections "Decisions from the builder check", "Time budget" and "Fixed-step simulation".
2. **Plan:** `Docs/superpowers/plans/2026-11-29-ml-data-v2.md`. Tasks 1–8. **Tasks 1–7 are implemented and reviewed. Task 8 (operations) has NOT run.**
3. **This handoff:** the state plus the rulings that amend the plan (section 5).
4. **Local workspace** (git-ignored, exists only on this Mac): `.superpowers/sdd/2026-11-29-ml-data-v2/`.
   - `progress.md` is the ledger;
   - `task-N-brief.md`, `task-N-report.md`, `task-N-review.md`;
   - `final-review.md` once the final review lands.

   The per-task reports have the details: measured timings, root causes, and files touched.
5. **Older context:**
   - `Docs/superpowers/specs/2026-11-28-ml-enemy-ai-design.md` (the original v1 design);
   - `Docs/ML_AI.md`, `Docs/RUNNING.md`, `ML/README.md`, `ML/COLAB.md`;
   - `CLAUDE.md` (repo rules).

## 3. Hard rules (from the user; never break)
- Agents **edit files only**. The **user commits and pushes**. Never `git commit`/`push`.
- **Unity 6000.6 only.** No NavMesh, ML-Agents or new packages. Never run "Rebuild starter scenes" (`ProjectBuilder`). Don't modify scenes or prefabs on disk.
- **Only one Unity instance at a time.** Check with `pgrep -fl "Unity.app/Contents/MacOS/Unity"`.
  - Binary: `/Applications/Unity/Hub/Editor/6000.6.0f1/Unity.app/Contents/MacOS/Unity`.
  - Batch: `-batchmode -projectPath <repo> -executeMethod <Class.Method> -logFile Logs/x.log`. The methods exit by themselves.
  - macOS has no `timeout`.
- **Never `??`/`?.` on UnityEngine.Object.**
- **The bot uses real controls only.** It never calls `Health.TakeDamage`. Teleport and state setting are allowed only during trial setup, before t0.
- **Ask before anything long or heavy on the user's Mac.** The user complained about load. Long Unity runs need the user's go, with the wall time stated first.
- **Google/Colab:** never type the user's password. The user approves consent popups. Trigger any user-gated step (login, Drive mount) FIRST and tell the user. Never share Drive files.
- **Talk to the user in Vietnamese,** casual "m/t" register.
- **Tests:**
  - C# compile: `bash Tools/check-unity-compilation.sh`.
  - C# logic: batch `TacticalGame.Editor.MLDataChecks.CheckLogicBatch`.
  - Python: `uv run --python 3.12 --with-requirements ML/requirements-train.txt pytest ML/tests -q` (140 passed, 2 skipped at handoff).

## 4. Current state (2026-11-29 ~15:35 +07)
- **Tasks 1–7 are done.** Every one passed a task review (several after fix rounds).
- **Final whole-branch review: dispatched, result not yet known.** It goes to `.superpowers/sdd/2026-11-29-ml-data-v2/final-review.md`.
  - **If that file exists, read it first.** Fix its Critical/Important findings in ONE fix pass, then do one scoped re-review.
  - **If it doesn't exist, run that review yourself before Task 8:** whole-branch diff, cross-task seams C#→CSV→convert→prepare→train→export→in-game.
- **Data on disk** (`Artifacts/`, git-ignored):
  - `ml-data/actions.parquet` / `strategy.parquet`: v1 data.
  - `ml-data/trial_situations.json`: 5000 situations bootstrapped from v1; strata base/reload/takecover/fallback; support missing.
  - `bot-rounds/rounds.csv`: 300 v1 rounds plus 1 header.
  - `ml-logs/20261128T170437Z-61b3f114/`: the v1 session. **Never delete it.**
  - `ml-logs/trials-*`, `determinism-*`, `stepres-*`: smoke runs. The pre-fix ones (before 2026-11-29T07:30Z) have broken rows. **Delete all trials-/determinism-/stepres- folders before the pilot.** The converter also rejects broken rows.
- **Measured:**
  - Determinism gate PASS: 16/16 pairs, t0 cells identical within groups.
  - About 2–2.4 s per option-trial. Mean options per group about 1.3–1.8, because forced groups have a single option.
  - Step resolution 0.02 vs 0.01 FAILs (the simulation is dt-sensitive). That is why trials use 1/60.
  - Natural rounds at a fixed 1/60 step run at about real time (~75 s per round), which is why the strategy top-up uses the old 4× path.
- **v1 models/search (before v2):**
  - Kaggle notebooks `last-light-ml-actions`, `-strategy`, `-xgb-gpu` (user thienlq, private).
  - Drive `My Drive/last-light-ml/`.
  - Nothing is exported to `Assets/TacticalGame/Resources/ML` (that folder does not exist).
  - Colab: not connected, CU about 86 left.

## 5. Rulings that amend the plan (made by the orchestrator; follow them)
1. The bot is frozen during the warmup and enabled at t0. The sampled situation IS the t0 state.
2. Each situation also carries the v1 row's `current_play` and `role`. The tactician is held on that play during a trial, so role actions (TakeCover/FallBack…) appear as in real play.
3. The `SquadTactician.stepSince` fix stays (a latent absolute-time bug).
4. Thin availability is accepted as the game's real action space. Report per-option availability honestly in VERIFICATION.
5. **Trials collect at `-stepDt 0.0166667` (1/60).** The fixed step needs `Time.captureFramerate` AND `captureDeltaTime`.
6. A Rule action forced at t0 means the group has exactly ONE option (the rule action) and no replays.
7. `group_id = "<session>:<index>"`.
8. The converter reads trials only from `trials-*` folders and rejects group_ids without ':'.
9. Strategy rows of sessions absent from rounds.csv (non-bot sessions) are dropped and counted.
10. Trials training drops forced rows in both modes. Group mode also drops groups with fewer than 2 options. Raw mode keeps single-option non-forced groups.
11. For source == trials, run_grid/run_tpot always fit with `sample_weight`.
12. **The strategy top-up uses the OLD 4× path** (no `-stepDt`), with `-rotateDifficulty -stopAtWall`.
13. Run the final whole-branch review BEFORE Task 8.

## 5b. Final whole-branch review result (2026-11-29 15:37) — MUST be fixed before Task 8
Full text: `.superpowers/sdd/2026-11-29-ml-data-v2/final-review.md` (local). Summary, with orchestrator rulings:
- **C1 Critical**: MLTrialRunner.cs:~344 `SetCurrent` without resyncing the guard's `lastHealth` (UtilityEnemyController.Demo.cs:~120) → fake "hit" → 2 s shelterCooldown → damaged guards (38.6% of situations) start in Shelter/forced TakeCover and get dropped. Fix: resync `lastHealth` right after SetCurrent; re-run DeterminismBatch.
- **I1** pilot_power counts every group as a pair; must count only groups where the option pair is both present (per pair n), projection otherwise 2–3x optimistic.
- **I2** convert/prepare must reject mixed `step_dt` in trials (and batches should default to 1/60 or require -stepDt).
- **I3 (ruling)** add `contact_age_s` and `heard_noise` to `EXCLUDE_ACTION_FEATURES` (setup-driven).
- **I4 (ruling)** bot awareness at t0: if `sees_player`, bot faces the subject (yaw) and its memory is seeded with the guard; else seeded random yaw, no memory; write column `bot_aware` (add to TrialColumns + convert).
- **I5** Task 8 commands: pilot/bulk need `-groups 1000000`; StepResolution/Determinism/pilot/bulk need `-stepDt 0.0166667`; strategy top-up has NO -stepDt (4x); use widely separated seeds. (Section 6 below is already written this way.)
- **I6 (ruling, spec wins)** strategy top-up rotates **Medium/Hard only**, not Easy.
- **I7** notebooks hard-code ("actions","strategy") and COLAB.md lacks trials.parquet — fix before any Colab/Kaggle training (not blocking collection).
- Also before Task 8: run `StepResolutionBatch -stepDt 0.0166667` (label "dt 0.02 vs 0.01" means stepDt vs stepDt/2); move aside ALL existing trials-/determinism-/stepres- folders including post-fix smoke `trials-20261129T073547Z-2`. MLPolicy hold gap (Task 1 minor) must be fixed before the in-game comparison.
Process: ONE fix pass for all of the above + one scoped re-review, then Task 8.

**Final fix pass (done 2026-11-29 ~16:00 +07; report `.superpowers/sdd/2026-11-29-ml-data-v2/final-fix-report.md`):** C1, I1, I2, I3, I4, I6, I7 fixed; batches default to `-stepDt` 1/60; `bot_aware` column added; smoke folders moved to `Artifacts/ml-logs-smoke/`. Tests: compile PASS, pytest 147 passed / 2 skipped, CheckLogicBatch PASS, TrialsBatch 12 groups OK (damaged guards 2/5 forced vs 0/7 at full health, was 4/4). **OPEN:** `DeterminismBatch -groups 10 -seed 1` FAILs at 1/60 (15/16 = 0.938 < 0.95; group 2, t0 `contact_age_s` frame jitter), reproduced with the fixes disabled, so it predates this pass; it PASSes at `-stepDt 0.02`. Resolve before the pilot.

## 5c. STATUS UPDATE 2026-11-29 19:40 +07 — Task 8 is DONE (by other agents)
- Gates: Determinism PASS 16/16 at 1/60 (16:10); StepResolution 1/60 vs 1/120 PASS 14/16.
- Pilot PASS (317 groups); bulk 1,640 groups; total 3,255 trial rows / 1,957 groups; strategy top-up 31 rounds (Medium/Hard) — stopped early by the user.
- Converted to `Artifacts/ml-data/` (trials.parquet, strategy.parquet incl. 4,355 re-labelled v1 segments); prepared data in `Artifacts/ml-data-v2-prep/`; shift check clean. Numbers in `Docs/VERIFICATION.md` ("ML data v2 ..." sections).
- The user committed the trial timer change in `09318f7`. Squad and guard timers use scene-relative frame time while `MLTrialRunner` is active. The verified 1/60 s data was collected with that change.
- **Next (section C below): search → evaluate → export → parity → in-game comparison.** Before the in-game comparison fix the MLPolicy hold gap (Task 1 minor: after a 3 s hold ends the guard can run the Utility choice for a tick).

## 5d. Training status 2026-11-29 19:48 +07
- MLPolicy hold gap fixed (override = HoldSeconds + 2 ticks; compile PASS; uncommitted).
- Kaggle dataset `thienlq/last-light-ml` **Version 4** = v2 code + `ml-data/{actions,strategy,trials}.parquet`.
- **TPOT stage running** (CPU, TPOT_MINUTES=120, started ~19:42 +07): `last-light-ml-actions` **V3** (KIND `trials_group`) and `last-light-ml-strategy` **V3** (KIND `strategy`, target_v2). Old notebook-output inputs were removed (only the dataset is attached) → should print `STAGE tpot`; verify in the log when done (~21:45).
- Next: read both TPOT summaries (download output via in-page fetch `/kernels/svzip/<scriptVersionId>` → base64 → local zip, as done before); report to the user; then grid stage = Edit → Add Input (own V3 output) → commit V4 (GRID_HOURS 1.5); then `kaggle_evaluate.ipynb` (inputs: dataset + both notebooks' latest outputs) → download `out/eval/*` (best_exportable.joblib) → `python ML/export_trees.py --model ... --prep ...` locally → `bash Tools/run-ml-parity.sh` → Unity "Check model parity" + `MLDataChecks.RunComparisonBatch` → honest write-up in `Docs/VERIFICATION.md` / `Docs/ML_AI.md`.

## 5e. 2026-11-29 21:57 +07 — TPOT done, grid running
- TPOT V3 results (CV RMSE vs train-target std):
  - **actions/trials_group**: winner GradientBoosting(huber) 16.36 vs 17.27 (R²≈0.10); top tree RF 16.53.
  - **strategy**: winner Stacked ExtraTrees 35.88 vs 48.47 (R²≈0.45); top tree RF 36.69.
- GradientBoosting and Stacked are NOT exportable to C#; evaluate's `best_exportable` will pick a tree family (RF/ET).
- **Grid V4 running** on both notebooks (own V3 output attached; started ~21:55 +07; up to 1.5 h per target, 2 targets each → done by ~01:00).
- Then: `kaggle_evaluate.ipynb` as a new notebook with inputs = dataset + latest outputs of both notebooks → download `out/eval/*` → export locally → parity → Unity comparison.
- Kaggle also shows other "Last Light ML v2" notebooks (V2) run by other agents — not ours; leave them alone.

## 6. What to do next, in order
**A.** Fix section 5b (one fix pass + scoped re-review). Check the ledger/handoff for whether a fix agent already did it.

**B.** Task 8, operations. **Get the user's go first, stating about 3.5 h.** Run in this order, with Unity closed:
1. `bash Tools/check-unity-compilation.sh`, then `CheckLogicBatch`. Expect PASS.
2. After the 5b fixes, move all existing `trials-*`, `determinism-*` and `stepres-*` directories outside `Artifacts/ml-logs`. Keep the v1 session there.
3. Run `MLTrialChecks.StepResolutionBatch -groups 10 -seed 1 -stepDt 0.0166667` and record the result. Then run `MLTrialChecks.DeterminismBatch -groups 10 -seed 1 -stepDt 0.0166667`. Apply the spec's fallback if determinism fails. Move the gate sessions outside the input directory after recording the results.
4. **Pilot:** `MLTrialChecks.TrialsBatch -groups 1000000 -wallHours 0.33 -seed 11 -stepDt 0.0166667 -situations Artifacts/ml-data/trial_situations.json`.
   - Then `python ML/convert_logs.py --rounds Artifacts/bot-rounds/rounds.csv`, writing to `Artifacts/ml-data`.
   - Then `python ML/pilot_power.py --data Artifacts/ml-data/trials.parquet --seconds-per-group <measured> --budget-hours 2`.
   - **STOP** means report to the user and end.
5. **Bulk:** `TrialsBatch -groups 1000000 -wallHours 1.67 -seed 500000 -stepDt 0.0166667 -situations Artifacts/ml-data/trial_situations.json`.
6. **Strategy top-up:** `MLDataChecks.CollectBatch -rounds 100000 -rotateDifficulty -stopAtWall -wallHours 0.75` (no `-stepDt`).
7. Convert again. `python ML/shift_check.py ...`: report a WARN to the user. Then `python ML/prepare.py --kind trials --target-mode group --out ...` and `--kind strategy`.
8. Docs: `Docs/VERIFICATION.md` gets every gate's verdict and numbers, the per-option availability, rows collected, pilot power, and what was NOT verified (the full tier and time-scale suites; forced groups never replicated). `CLAUDE.md` gets one line per new batch method.

Exact argument names: check `Assets/TacticalGame/Editor/MLTrialChecks.cs` and `MLDataChecks.CollectBatch` before running, because the implementers may have named flags slightly differently.

**C.** After data, outside this plan but the user's real goal:
- Search: Kaggle CPU for sklearn families, Colab GPU only for XGBoost/LightGBM if useful. The user prefers short iterations (TPOT about 2 h). Try `XGBRanker` with `group_id` as the query on the trials data.
- Then evaluate (pairwise accuracy + off-policy), export (`export_trees.py`), `Tools/run-ml-parity.sh`, Unity "Check model parity", "Run AI comparison" (`MLDataChecks.RunComparisonBatch`), and an honest write-up.
- Known limit to document: the 3 s horizon undervalues actions that pay off later.

## 7. Traps already hit (don't repeat)
- **Fixed step:** `Time.captureDeltaTime` alone does NOT fix dt in batch mode. Set `Time.captureFramerate` too.
- **Scene reloads do not reset `Time.time`.** Count phases in frames, or use `timeSinceLevelLoad`.
- **Exploration weights:** a weighted pick undoes stratum oversampling. Picks are uniform; weights are only `sample_weight` for training.
- **JsonUtility needs JSON ints for int fields.** `fit_situations.py` writes ints, and -1 means missing.
- **Gate runs pollute training data:** determinism/stepres runs write `trials.csv`, and stray v1 logs appeared when the logger was re-enabled during play. Both are fixed; keep `Artifacts/ml-logs` clean anyway.
- **Colab:**
  - Python is 3.13. The notebooks build a uv Python 3.12 venv.
  - The Drive mount popup times out after about 2 min; re-run cell 1 after the user clicks.
  - G4/A100/L4 were unavailable today (it fell back to T4).
  - Colab stops when the Mac sleeps. Kaggle commits ("Save & Run All") keep running.
- **Machine load:** the user stopped the local search for loading the Mac. Ask before heavy local runs.
