# ML Action delivery handoff

Opened 29 November 2026, about 22:34 ICT. Delivery deadline 30 November at 18:00 ICT. This is the active delivery plan. The [previous handoff](2026-11-29-ml-data-v2-HANDOFF.md) records the training campaign. See [verification](../../VERIFICATION.md) for evidence and the [ML guide](../../ML_AI.md) for existing operator instructions.

## Git state for teammates, 30 November 2026 at 06:15 ICT

- `thien-ml` holds the compile-clean delivered release: Utility default, experimental ML Action, frozen model and parity fixture in `Assets/TacticalGame/Resources/ML/`.
- The portable evidence bundle is now tracked at `Docs/evidence/ml-action-delivery.zip` (SHA-256 in `Docs/evidence/ml-action-delivery.zip.sha256`). It is the same archive as the local `Artifacts/ml-action-delivery.zip`, so a fresh clone has the model, fixture, run manifests, per-run CSVs, logs and rerun README without the ignored `Artifacts/` folder.
- The in-progress follow-up diagnostics (step 1 below) are snapshotted on branch `thien-ml-diagnostics-wip` (commit `ca8e153`). That snapshot was taken mid-edit and **does not compile**: `MLActionComparison` calls `MLActionDiagnostics.EnableBranch`, `VerifyBranchEnd` and `BranchPrefix`, which are not written yet. Finish those three members, pass `bash Tools/check-unity-compilation.sh`, then run `TacticalGame.Editor.MLDataChecks.RunActionDiagnosticsBatch` (six-seed decision replay) or `RunActionSingleDecisionBatch` (seed 29731001, A/A control plus one Hold→Investigate substitution). Output goes to `Artifacts/ml-action-comparison/{decision-diagnostic,single-decision}-<UTC>-<id>/`. No diagnostic run had executed at snapshot time.

## Active follow-up, 30 November 2026 at 06:05 ICT

The user approved a bounded follow-up after release `518f97cac79592cfd6db9dbab26e0ff8a40bea3f`. That completed release and its ZIP remain the fallback. Preserve the frozen XGBRanker, the original protocol, and the original pilot output. This follow-up has produced no new model or fresh-seed results.

1. Spend at most one hour diagnosing the 11 ML-versus-Utility decisions in the existing pilot. The implementation worker may add opt-in synchronous decision and execution traces, writing any diagnostic replay to a separate output directory. The independent reviewer audits training versus live inputs and action semantics. Keep the frozen model and original comparison untouched.
2. Trace the affected decisions first. Seed 29731001 had one changed ML choice, 100 additional damage taken and one additional guard death, for −100 versus Utility. Seed 29731004 had eight changed choices and 27 additional damage dealt, for +27. These patterns identify where to inspect. Their mechanisms and causal attribution remain open.
3. The orchestrator will approve a single targeted change only if the diagnosis supports it. Otherwise, consider a frozen-model evaluation on 60 new balanced seeds. Finalize the manifest and analysis protocol before running the new seeds or accessing their results. No new seeds have run. Keep the 14:00 ICT decision freeze and 18:00 ICT deadline.

The current model is still XGBRanker. Offline ordering accuracy was 80/113 (70.8%) on informative held-out action pairs. The completed in-game pilot estimate remains −12.17 versus both baselines, with diagnostic 95% interval [−50, +13.5]. Utility stays the default. The next operator should inspect the implementation worker's diagnostic traces and the independent audit before choosing a follow-up branch.

## Original delivery complete, 30 November 2026 at 06:02 ICT

The primary pilot finished on 29 November before an overnight agent usage limit paused delivery work. The user resumed delivery this morning. Utility remains the default and ML Action is experimental and selectable. Both baseline means were −186 and ML Action averaged −198.17. The matched difference was −12.17 against either baseline, with a diagnostic 95% interval [−50, +13.5]. All 18 runs and six seed triplets were valid. Fire-first made the same choices as Utility in the observed pilot. ML scored 197 options and produced 120 learned decisions, 77 multiple-option decisions, 11 choices different from Utility, and zero fallbacks. See the [per-seed results](../../VERIFICATION.md#squadtacticsdemo-ml-action-delivery-pilot). No further training or evaluation is planned for this delivery.

- Primary evidence, local only: `Artifacts/ml-action-comparison/pilot-20261129T155501Z-17ddbe3f/` and `Logs/action-comparison-pilot-20261129T155457Z.log`. The measured harness wall time was 6.53 seconds. Its source fingerprint was `a4df76cd71dd117e27ed786b73b29a9d9e39e1a1e8f8ffb2efd88f0b83d4bea7`. The fingerprint covers selected source/settings files and omits DynamicsManager and the package lock. Use the matching Git source and settings alongside manifest hashes when reproducing.
- Installed Resources check passed in `Logs/action-installed-smoke-20261129T155339Z.log` with run directory `Artifacts/ml-action-comparison/installed-20261129T155341Z-2041119b/`. It used ordinary physics, Utility Strategy, and no comparison selector. The player lost on a valid run with 30 learned decisions, 58 scored options, 26 multiple-option choices, two differences from Utility, and no fallbacks. Utility decision scenarios also passed in `Logs/action-utility-decisions-20261129T155333Z.log`.
- Final repeatability smoke passed six of six runs and all three replay pairs. Strict parity passed all 505 rows with maximum error 2.384185791 × 10⁻⁷. The independent review found no blockers and checked the 1,201-frame traces for each replay pair. Local evidence is `Artifacts/ml-action-comparison/smoke-20261129T155400Z-e9f911fc/` and `Logs/action-comparison-final-smoke-20261129T155358Z.log`.
- The final branch delivery includes authored results, rerun source/configuration, and the model and parity fixture plus Unity metadata. Generated raw evidence and logs remain local. The portable local evidence bundle is in `Artifacts/ml-action-delivery/`, with instructions in `README.md` and per-file hashes in `SHA256SUMS`. The reviewed portable archive is `Artifacts/ml-action-delivery.zip`. Implementation commit `c5c97c3b97f1b5fc13c1235916934f639e9b5377` was pushed and verified on `origin/thien-ml`. This handoff update follows that implementation commit.

## Delivery scope

Deliver the frozen XGBRanker through the selectable `MLAction` mode in the Unity Editor's SquadTacticsDemo, with Utility Strategy and existing forced rules. The legacy `ML` mode retains its Strategy support and action decision cadence. Substation and Rail Depot in the default build use a different AI path. The editor demo and its comparison support claims about SquadTacticsDemo only. This delivery has no new Strategy ML, cover selection, reinforcement learning, package changes, scene or build expansion, or training campaign.

The canonical candidate is `Assets/TacticalGame/Resources/ML/action_model.json`. Its prior export was under `Artifacts/ml-v2-eval/ranker/`. SHA-256, checked locally:

```text
60b7539e885f2c0fe471a2d068389f43c79ec48e5956f3ef1163d902b5bed285
```

The earlier C# harness matched all 505 held-out predictions with maximum absolute error 2.384 × 10⁻⁷. The earlier held-out gain versus Fire-first was +1.646 reward points with a 95% interval from −0.669 to +4.167. That evidence leaves superiority inconclusive.

## Implementation progress

The engineer finished the initial implementation and reported C# compilation and `git diff --check` passing. Final C# compilation passed, and the full Python suite passed 150 tests with two skipped in 28.54 seconds. The earlier converter checks passed 19 tests. The independent read-only review requested that smoke verify live selector calls, ML scoring and choices with multiple legal options, that the runner validate the terminal frame step, and that cleanup restore editor settings in the correct order.

The implementation preserves legacy `ML = 2` and appends `MLAction = 3`. The converter recognizes `MLAction`, and training remains filtered to Explore.

### Historical Unity checkpoint, 29 November 2026 at 22:49 ICT (15:49 UTC)

This `thien-ml` checkpoint records a compile-clean implementation with passing logic and parity checks and a failed repeatability gate. At this earlier checkpoint diagnostics were in progress and the main comparison had yet to run. The frozen model, parity fixture and run artifacts are local until model staging and delivery bundle packaging.

- `CheckLogicBatch` passed with exit 0. Log is `Logs/action-comparison-logic-20261129T154728Z.log`.
- Strict Unity parity passed during smoke on all 505 rows, with maximum error 2.384185791 × 10⁻⁷ and the expected candidate hash.
- Smoke failed its same-seed replay gate. All six runs reached the horizon at 1,200 frames with zero fallbacks and matching t0 snapshots. Paired replay rewards were −28 and −255 for Utility, −255 and −164 for Fire-first, and −255 and −255 for ML Action. Each ML replay scored 42 options and made 25 learned selections, including 17 selections with multiple legal options and 3 choices that differed from Utility. The smoke rewards are debugging evidence.
- Failed smoke artifacts are in `Artifacts/ml-action-comparison/smoke-20261129T154745Z-8b5932fb/`. Unity log is `Logs/action-comparison-smoke-20261129T154743Z.log`. The main comparison was held at this point.
- The implementation worker investigated absolute `Time.time` deadlines and initialization of spawn and seed state before tracing the first differences. The strict repeatability criteria remained in place.

### Historical replay diagnosis, 29 November 2026 at 22:51 ICT (15:51 UTC)

- Checkpoint `a5c3841ba819aac61bc0fc76cb08ac5948913ada` was pushed to `origin/thien-ml` and verified there. It contains the Unity comparison implementation and this handoff through the first smoke failure. The frozen inputs and run evidence remain local.
- Diagnostic smoke reproduced the failure. Utility's recorded state, RNG, and positions match through frame 300. The frame 301 tactical Think assigns guards 01 and 02 swapped Flanker and Pinner roles. Actions first differ at frame 302, player pose at frame 316, and damage at frame 340.
- Fire-first first swaps roles at frame 316. ML Action first shows a visibility mismatch at frame 467. Its aggregate replay outcome matches despite that difference.
- Load `trace-0.csv` through `trace-5.csv` in `Artifacts/ml-action-comparison/smoke-20261129T154854Z-d0317345/`. The editor log is `Logs/action-comparison-diagnostic-20261129T154850Z.log`.
- Root approved tracing each member's tactical snapshot flags and member order alongside the physics fixed-step phase. That trace led to the evaluation-only physics-step fix documented in the next milestone.

### Historical repeatability milestone, 29 November 2026 at 22:53 ICT (15:53 UTC)

- The expanded trace found guard 01's `HasClearShot` first changed at matching transforms and other tactic flags, with different fixed-physics phases. The evaluator advanced frames at 60 Hz while Unity physics ran at 50 Hz. Aligning the evaluation physics step with the frame step resolved the stale transform synchronization observed in the trace. The evaluator saves and restores `Time.fixedDeltaTime` and records the evaluation step in the manifest.
- The fresh smoke passed with exit 0 and six valid horizon runs. Each policy reproduced its aggregate measurements exactly. The full 1,201-frame traces matched gameplay, RNG, poses and tactical flags. Absolute clocks and rounding of recorded relative Think times differed. Each ML Action replay scored 42 options, made 25 learned selections with 17 multiple-option decisions, differed from Utility three times, and had zero fallbacks.
- Passing evidence is in `Artifacts/ml-action-comparison/smoke-20261129T155124Z-f975b9fe/` and `Logs/action-comparison-physics-step-20261129T155121Z.log`. The headless harness took 2.46 wall seconds. The longer planned windows were caps and conservative estimates.
- Root approved installing the exact frozen model and parity fixture with Unity metadata in tracked `Assets/TacticalGame/Resources/ML/` and making those the runner's canonical inputs for a fresh checkout. Utility remains the default. Verify the installed interactive ML Action path, run Utility decision scenarios, and repeat the smoke against the installed inputs before final review and the primary comparison.

## Controlled comparison

- Utility, Fire-first with Utility fallback, and ML Action are explicit arms. Each uses Utility Strategy, the same availability mask and forced rules, and a shared action decision cadence and 3-second hold. A forced choice or an unavailable held action interrupts immediately. Utility breaks model score ties when it is among the tied choices. Ordinary Utility and Explore use their normal behavior outside the comparison.
- Select synchronously in `UtilityEnemyController.Demo` before assigning `CurrentAction`. Configure the player bot directly before any Playing frame. The round runner forces Explore, and the existing ML policy excludes that bot path.
- Synchronous selection retains live teammate observations. A guard may read a teammate's current-frame `LastDemoDecision` if that teammate already updated, or its previous-frame decision if it updates later. Smoke must include a repeatability check for this update-order sensitivity.
- Load the scene fresh and seed each run. Use a fixed 1/60 s step at time scale 1, Medium difficulty, and a 40 simulated second horizon. Freeze a typed manifest of six independent seeds spanning three player-bot skills and two goals, using seeds independent of smoke. Run one matched triplet per seed for 18 runs. The initial comparison has a 20-minute wall limit.
- Check t0 state within each triplet. Capture effective policy counters and the actual model hash. Save the manifest, per-run records, logs, and paired summary. Pair differences by seed and keep each triplet together for uncertainty estimates. Record match order, validity, terminal outcome, and horizon truncation.
- Primary squad reward is damage dealt − 0.5 × damage taken − 50 × guard deaths. Use weapon counters for dealt damage to match training, and count damage events and deaths once. Report all three raw terms. Valid runs reach a gameplay terminal state or `HorizonReached`; technical and interrupted runs are invalid. Preserve their records and flags and exclude incomplete triplets from paired inference.
- The six balanced skill-by-goal cells provide diagnostic uncertainty estimates only. A favorable result in this sample cannot establish superiority or gains against real players. The opponent, map, time horizon, and initial states constrain generalization. Paired seeds match the start while subsequent decisions can cause simulation trajectories to diverge. A 40-second outcome measures the tested encounter horizon. The 3-second training target can miss delayed action value.

## Acceptance checklist

- [x] Implementation and independent review confirm ordinary mode behavior, synchronous selection, shared hold rules, and the evaluation runner's policy and t0 checks.
- [x] Run local compilation checks and fresh Unity parity against the frozen candidate on the final evaluated revision. Final Unity parity passed on 505 rows with maximum error 2.384185791 × 10⁻⁷ against the 1e−4 threshold.
- [x] Pass the separate-seed repeatability smoke before candidate installation. The physics-aligned run passed all six arms and replay checks with the exact frozen candidate.
- [x] Install the exact candidate and parity fixture in tracked `Assets/TacticalGame/Resources/ML/` with Unity metadata. Verify their hashes, check the editor demo's selectable Action-only path and Utility decisions, and rerun the smoke against the installed inputs.
- [x] Run the frozen comparison. Preserve raw records, paired results with uncertainty, time and exit status, and any excluded triplets.
- [x] Record the resulting default and report the observed outcome honestly in `Docs/VERIFICATION.md`. Document the demo entry point and rerun commands in `Docs/ML_AI.md`.
- [x] Assemble and check the portable local evidence directory, including model inputs, frozen manifests, results, filtered logs, and rerun instructions.
- [x] Verify the bundle archive and its per-file checksums. The ZIP is local at `Artifacts/ml-action-delivery.zip`.
- [x] Commit and push the implementation to `origin/thien-ml` and verify the remote commit.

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

From a fresh `thien-ml` checkout with the final delivery revision, run from the repo root. The Resources inputs are tracked, so no prior training output or ignored artifacts are required. Light checks and Unity preflight:

```sh
shasum -a 256 Assets/TacticalGame/Resources/ML/action_{model,parity}.json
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
"$unity_editor" -batchmode -nographics -projectPath "$PWD" -executeMethod TacticalGame.Editor.MLDataChecks.RunInstalledActionSmokeBatch -muteGameAudio -logFile "$PWD/Logs/action-installed-$action_run_stamp.log"
"$unity_editor" -batchmode -nographics -projectPath "$PWD" -executeMethod TacticalGame.Editor.MLDataChecks.RunComparisonSmokeBatch -muteGameAudio -logFile "$PWD/Logs/action-smoke-$action_run_stamp.log"
"$unity_editor" -batchmode -nographics -projectPath "$PWD" -executeMethod TacticalGame.Editor.MLDataChecks.RunComparisonBatch -muteGameAudio -logFile "$PWD/Logs/action-pilot-$action_run_stamp.log"
```

The runner loads the tracked `Assets/TacticalGame/Resources/ML/action_parity.json` with SHA-256 `624fa0074be4e14e45db1302a8b8291eaeb76a90a0974cf60211dd4947376ce5` and checks parity against the frozen candidate before either comparison. Output goes to `Artifacts/ml-action-comparison/{installed,smoke,pilot}-<UTC timestamp>-<id>/`. Each attempt creates `manifest.txt`, `rounds.csv` and, on completion or handled failure, `summary.txt`. The manifest includes scene and source fingerprints, frozen hashes, timing, and ordered runs. The main report uses 10,000 paired bootstrap draws with seed 29731223.

Append `-actionComparisonTrace` to the controlled smoke command to recreate its per-frame replay traces. The smoke repeats the three arms twice with seed 29731111, Amateur/Hunt, a 20-second simulated horizon, and a five-minute wall cap. It uses the first and second arm orders below, with its own seed throughout. The main pilot has a 40-second simulated horizon and a 20-minute wall cap.

| Main seed | Bot skill | Bot goal | Ordered arms |
| --- | --- | --- | --- |
| 29731001 | Pro | Objective | Utility, Fire-first, ML Action |
| 29731002 | Pro | Hunt | Fire-first, ML Action, Utility |
| 29731003 | Amateur | Objective | ML Action, Utility, Fire-first |
| 29731004 | Amateur | Hunt | Utility, ML Action, Fire-first |
| 29731005 | Casual | Objective | Fire-first, Utility, ML Action |
| 29731006 | Casual | Hunt | ML Action, Fire-first, Utility |

## Takeover

1. Check `git status --short` and preserve existing changes. Confirm the final delivery revision on `thien-ml`. The earlier handoff is historical.
2. For replay, verify the tracked model and fixture hashes and check for an existing Unity process. Use the batch commands in sequence with a fresh log stamp. The completed primary already provides delivery evidence.
3. Compare your run manifest and seed-triplet table with the recorded results. Record any invalid run or differences with its manifest and log.
4. For delivery, review the portable local evidence bundle, verify the final pushed Git revision, and hand off the authored reports and bundle location. The generated raw files stay outside Git.

## Decision log

- 29 November, delivery scope frozen to the XGBRanker Action candidate, the three controlled arms, and SquadTacticsDemo.
- 29 November, evaluation design approved with fixed-step timing, direct bot control, shared hold, matched t0 checks, actual policy counters and model hash. Findings from the diagnostic run apply to its tested setup.
- 29 November, the first smoke passed strict Unity parity and failed repeatability. Keep the same-seed gate and resolve the divergence before the evaluation.
- 29 November, evaluation-only physics step alignment passed the repeatability gate. Proceed with the tracked Resources files and validate the installed path before the primary run.
- Utility stays the delivery default. Changing the default requires stronger evidence and a separate review. Report any favorable comparison with its baseline, interval, and tested scope. Label unresolved gains experimental and report any poorer or unstable outcome.
- 30 November, final branch delivery uses Utility by default and offers experimental ML Action. The completed pilot provided no clear improvement over either baseline.
- 30 November, 06:05 ICT, the user approved the bounded follow-up above. Keep the original release available and gate any change or new-seed evaluation on the diagnostic review.
