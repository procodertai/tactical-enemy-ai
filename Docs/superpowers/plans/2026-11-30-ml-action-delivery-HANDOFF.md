# ML Action delivery handoff

Opened 29 November 2026, about 22:34 ICT. Delivery deadline 30 November at 18:00 ICT. This is the active delivery plan. The [previous handoff](2026-11-29-ml-data-v2-HANDOFF.md) records the training campaign. See [verification](../../VERIFICATION.md) for evidence and the [ML guide](../../ML_AI.md) for existing operator instructions.

## Delivery scope

Deliver the frozen XGBRanker through the selectable `MLAction` mode in the Unity Editor's SquadTacticsDemo, with Utility Strategy and existing forced rules. The legacy `ML` mode retains its Strategy support and action decision cadence. Substation and Rail Depot in the default build use a different AI path. The editor demo and its comparison support claims about SquadTacticsDemo only. This delivery has no new Strategy ML, cover selection, reinforcement learning, package changes, scene or build expansion, or training campaign.

The candidate is `Artifacts/ml-v2-eval/ranker/action_model.json`. SHA-256, checked locally:

```text
60b7539e885f2c0fe471a2d068389f43c79ec48e5956f3ef1163d902b5bed285
```

The earlier C# harness matched all 505 held-out predictions with maximum absolute error 2.384 × 10⁻⁷. The earlier held-out gain versus Fire-first was +1.646 reward points with a 95% interval from −0.669 to +4.167. That evidence leaves superiority inconclusive.

## Implementation progress

The engineer finished the initial implementation and reported C# compilation and `git diff --check` passing. Links to the check logs are pending. The independent read-only review requested that smoke verify live selector calls, ML scoring and choices with multiple legal options, that the runner validate the terminal frame step, and that cleanup restore editor settings in the correct order.

The implementation preserves legacy `ML = 2` and appends `MLAction = 3`. The converter recognizes `MLAction`, and training remains filtered to Explore.

### Unity checkpoint, 29 November 2026 at 22:49 ICT (15:49 UTC)

This `thien-ml` checkpoint records a compile-clean implementation with passing logic and parity checks and a failed repeatability gate. Diagnostics are in progress, and the main comparison has no results yet. The frozen model, parity fixture and run artifacts are local until model staging and delivery bundle packaging.

- `CheckLogicBatch` passed with exit 0. Log is `Logs/action-comparison-logic-20261129T154728Z.log`.
- Strict Unity parity passed during smoke on all 505 rows, with maximum error 2.384185791 × 10⁻⁷ and the expected candidate hash.
- Smoke failed its same-seed replay gate. All six runs reached the horizon at 1,200 frames with zero fallbacks and matching t0 snapshots. Paired replay rewards were −28 and −255 for Utility, −255 and −164 for Fire-first, and −255 and −255 for ML Action. Each ML replay scored 42 options and made 25 learned selections, including 17 selections with multiple legal options and 3 choices that differed from Utility. The smoke rewards are debugging evidence.
- Failed smoke artifacts are in `Artifacts/ml-action-comparison/smoke-20261129T154745Z-8b5932fb/`. Unity log is `Logs/action-comparison-smoke-20261129T154743Z.log`. The main comparison remains pending.
- The implementation worker is diagnosing absolute `Time.time` deadlines and initialization of spawn and seed state. After the fix and light checks, rerun `RunComparisonSmokeBatch` with the same frozen smoke seed and a new log. Preserve the failed attempt and keep the strict repeatability criteria. Review the repaired smoke before installation and the main comparison.

## Controlled comparison

- Utility, Fire-first with Utility fallback, and ML Action are explicit arms. Each uses Utility Strategy, the same availability mask and forced rules, and a shared action decision cadence and 3-second hold. A forced choice or an unavailable held action interrupts immediately. Utility breaks model score ties when it is among the tied choices. Ordinary Utility and Explore use their normal behavior outside the comparison.
- Select synchronously in `UtilityEnemyController.Demo` before assigning `CurrentAction`. Configure the player bot directly before any Playing frame. The round runner forces Explore, and the existing ML policy excludes that bot path.
- Synchronous selection retains live teammate observations. A guard may read a teammate's current-frame `LastDemoDecision` if that teammate already updated, or its previous-frame decision if it updates later. Smoke must include a repeatability check for this update-order sensitivity.
- Load the scene fresh and seed each run. Use a fixed 1/60 s step at time scale 1, Medium difficulty, and a 40 simulated second horizon. Freeze a typed manifest of six independent seeds spanning three player-bot skills and two goals, using seeds independent of smoke. Run one matched triplet per seed for 18 runs. The initial comparison has a 20-minute wall limit.
- Check t0 state within each triplet. Capture effective policy counters and the actual model hash. Save the manifest, per-run records, logs, and paired summary. Pair differences by seed and keep each triplet together for uncertainty estimates. Record match order, validity, terminal outcome, and horizon truncation.
- Primary squad reward is damage dealt − 0.5 × damage taken − 50 × guard deaths. Use weapon counters for dealt damage to match training, and count damage events and deaths once. Report all three raw terms. Valid runs reach a gameplay terminal state or `HorizonReached`; technical and interrupted runs are invalid. Preserve their records and flags and exclude incomplete triplets from paired inference.
- The six balanced skill-by-goal cells provide diagnostic uncertainty estimates only. A favorable result in this sample cannot establish superiority or gains against real players. The opponent, map, time horizon, and initial states constrain generalization. Paired seeds match the start while subsequent decisions can cause simulation trajectories to diverge. A 40-second outcome measures the tested encounter horizon. The 3-second training target can miss delayed action value.

## Acceptance checklist

- [ ] Implementation and independent review confirm ordinary mode behavior, synchronous selection, shared hold rules, and the evaluation runner's policy and t0 checks.
- [ ] Run local compilation checks and fresh Unity parity against the frozen candidate on the final pending revision. The observed initial Unity run passed on 505 rows with maximum error 2.384185791 × 10⁻⁷ against the 1e−4 threshold.
- [ ] Run a fresh Unity smoke on separate seeds. Confirm actual arms, active ML decisions, hash, matched t0 state, repeatability, outcomes and horizon handling, and reward accounting. Check any fallback or invalid runs.
- [ ] Install the exact candidate in `Assets/TacticalGame/Resources/ML/` after parity and smoke pass. Verify its hash and the editor demo's selectable Action-only path.
- [ ] Run the frozen comparison. Preserve raw records, paired results with uncertainty, time and exit status, and any excluded triplets.
- [ ] Record the resulting default and report the observed outcome honestly in `Docs/VERIFICATION.md`. Document the demo entry point and rerun commands in `Docs/ML_AI.md`.
- [ ] Produce a portable evidence bundle since `Artifacts/` is Git-ignored. Include the exact model, its feature specification and parity fixture, the frozen run manifest, per-run data and paired report, run logs, and a README with the exact rerun commands and paths. Exclude bulky unrelated training data and credentials.

## Schedule and ownership

| ICT target | Owner | Work |
| --- | --- | --- |
| 29 November evening | Action evaluation implementation worker | Implement the comparator and run light checks. |
| 30 November morning | Implementation worker, independent reviewer | Verify configuration, frozen inputs, compilation, Unity parity and smoke. |
| By 13:00 | Implementation worker with root orchestration | Finish the fresh comparison and retain raw evidence. |
| By 14:00 | Root | Review evidence and freeze the delivery decision. |
| By 16:30 | Documentation and implementation workers | Finish the demo, verification report and reproducible handoff. |
| By 18:00 | Root | Review remaining issues and deliver. |

GPT-6.2 Sol workers own implementation, launch, review and documentation assignments. The root agent coordinates preflight, reviews results, and decides the delivery disposition. The user is unavailable on 30 November and requested this living handoff for the next operator. The user authorized committing and pushing to `thien-ml`. The root coordinates Git checkpoints and pushes.

## Reproduction commands

Run from the repo root. Known light commands and Unity preflight:

```sh
shasum -a 256 Artifacts/ml-v2-eval/ranker/action_model.json
bash Tools/check-unity-compilation.sh
bash Tools/run-ml-parity.sh
pgrep -fl 'Unity.app/Contents/MacOS/Unity'
```

Use `/Applications/Unity/Hub/Editor/6000.6.0f1/Unity.app/Contents/MacOS/Unity` with one Unity instance. Batch calls use `-batchmode -projectPath "$PWD" -executeMethod <entry point> -logFile <log path>`. Use `-muteGameAudio` for game-only mute. The user authorized the 10–20 minute comparison with game-only mute. Keep system audio settings intact.

Use a unique log per invocation. Run each command sequentially and inspect its exit status and log before advancing.

```sh
unity_editor=/Applications/Unity/Hub/Editor/6000.6.0f1/Unity.app/Contents/MacOS/Unity
mkdir -p Logs
action_run_stamp=$(date -u +%Y%m%dT%H%M%SZ)

"$unity_editor" -batchmode -nographics -projectPath "$PWD" -executeMethod TacticalGame.Editor.MLDataChecks.CheckLogicBatch -muteGameAudio -logFile "$PWD/Logs/action-logic-$action_run_stamp.log"
"$unity_editor" -batchmode -nographics -projectPath "$PWD" -executeMethod TacticalGame.Editor.MLDataChecks.CheckActionParityBatch -muteGameAudio -logFile "$PWD/Logs/action-parity-$action_run_stamp.log"
"$unity_editor" -batchmode -nographics -projectPath "$PWD" -executeMethod TacticalGame.Editor.MLDataChecks.RunComparisonSmokeBatch -muteGameAudio -logFile "$PWD/Logs/action-smoke-$action_run_stamp.log"
"$unity_editor" -batchmode -nographics -projectPath "$PWD" -executeMethod TacticalGame.Editor.MLDataChecks.RunComparisonBatch -muteGameAudio -logFile "$PWD/Logs/action-pilot-$action_run_stamp.log"
```

The runner loads `Artifacts/ml-v2-eval/ranker/action_parity.json` with SHA-256 `624fa0074be4e14e45db1302a8b8291eaeb76a90a0974cf60211dd4947376ce5` and checks parity against the frozen candidate before either comparison. Output goes to `Artifacts/ml-action-comparison/{smoke,pilot}-<UTC timestamp>-<id>/`. Each attempt creates `manifest.txt`, `rounds.csv` and, on completion or handled failure, `summary.txt`. The manifest includes scene and source fingerprints, frozen hashes, timing, and ordered runs. The main report uses 10,000 paired bootstrap draws with seed 29731223.

The smoke repeats the three arms twice with seed 29731111, Amateur/Hunt, a 20-second simulated horizon, and a five-minute wall cap. It uses the first and second arm orders below, with its own seed throughout. The main pilot has a 40-second simulated horizon and a 20-minute wall cap.

| Main seed | Bot skill | Bot goal | Ordered arms |
| --- | --- | --- | --- |
| 29731001 | Pro | Objective | Utility, Fire-first, ML Action |
| 29731002 | Pro | Hunt | Fire-first, ML Action, Utility |
| 29731003 | Amateur | Objective | ML Action, Utility, Fire-first |
| 29731004 | Amateur | Hunt | Utility, ML Action, Fire-first |
| 29731005 | Casual | Objective | Fire-first, Utility, ML Action |
| 29731006 | Casual | Hunt | ML Action, Fire-first, Utility |

## Takeover

1. Check `git status --short` and preserve existing changes. Confirm the worker's latest implementation and review state. The older handoff's training and collection commands are historical.
2. Verify the candidate hash and recover the matching parity fixture before starting Unity. Check whether Unity or a prior batch is running and inspect its logs before launching another instance.
3. Run the accepted parity and smoke commands in sequence. Preserve evidence after each pass. Resolve implementation or preflight failures before installation and comparison.
4. Preserve any interrupted output. Run the approved fresh comparison against the frozen manifest in a distinct output directory. Record invalid runs with their reasons and document the scope of any rerun.
5. Review all acceptance items before delivery. Completion means working integration, verified checks, fresh comparative evidence and reproducible artifacts. An ML win is unnecessary for completion.

## Decision log

- 29 November, delivery scope frozen to the XGBRanker Action candidate, the three controlled arms, and SquadTacticsDemo.
- 29 November, evaluation design approved with fixed-step timing, direct bot control, shared hold, matched t0 checks, actual policy counters and model hash. Findings from the diagnostic run apply to its tested setup.
- 29 November, the first smoke passed strict Unity parity and failed repeatability. Keep the same-seed gate and resolve the divergence before the evaluation.
- Utility stays the delivery default. Changing the default requires stronger evidence and a separate review. Report any favorable comparison with its baseline, interval, and tested scope. Label unresolved gains experimental and report any poorer or unstable outcome.
