# Guard RL handoff

Start on `codex/guard-rl`, based on `main` at `57fc9a5`. See the [training guide](TRAINING.md) for guard and player commands on macOS and Windows, the [project plan](PLAN.md) for the demo criteria, and the [work log](WORK_LOG.md) for verified runs.

## Reproduce on Windows

Use Unity **6000.6.0f1** and 64-bit Python **3.12**. From the repository root in PowerShell, use your actual Python and Editor paths. Close any Editor instance using this checkout before running the headless launcher.

```powershell
python -m venv Artifacts/guard-rl/.venv
$guardRlPython = ".\Artifacts\guard-rl\.venv\Scripts\python.exe"
$guardRlUnity = "D:\Unity\Hub\Editor\6000.6.0f1\Editor\Unity.exe"
& $guardRlPython -m pip install "torch==2.7.1+cpu" --index-url https://download.pytorch.org/whl/cpu
& $guardRlPython -m pip install -r ML/guard_rl/requirements.txt
& $guardRlPython -m pip check
& $guardRlPython ML/guard_rl/run.py smoke --unity $guardRlUnity --pairs 2
& $guardRlPython ML/guard_rl/run.py train --unity $guardRlUnity --steps 4096 --seed 42
```

The launcher prints a unique run directory under `Artifacts/guard-rl`. Copy the printed training path into `$guardRlModel`, including the filename `ppo.zip`, to reproduce a matched comparison.

```powershell
& $guardRlPython ML/guard_rl/run.py eval --unity $guardRlUnity --model $guardRlModel --pairs 6 --seed 1000100
```

Use `--map RailDepot` for the final transfer check after freezing checkpoint selection. Training episode seeds are drawn below 1,000,000. Evaluation seeds start at 1,000,000. The commands in this section reproduce the initial pilot with the older walking opponent. For new guard runs, use `--opponent bot` consistently in training and evaluation.

## How the starter works

The [Unity runner](../../Assets/TacticalGame/Editor/GuardRlRunner.cs) loads the normal mission headlessly, attaches an Editor-only selector to one guard, and resets by reloading the scene. The [Python launcher](../../ML/guard_rl/run.py) starts the Editor and communicates one decision at a time over a loopback connection. The separate process exits when a run finishes. It uses 60 simulated frames per second and a nominal guard decision interval of 0.2 simulated seconds. An invalid current action, new shared sighting, or active reload can alter the interval.

Python chooses among action IDs `0 Reload`, `1 Fire`, `2 Hold`, `3 Investigate`, `4 TakeCover`, `5 Flank`, `6 FallBack`, and `7 Support`. The controller applies Utility's availability gates, required actions, and minimum action commitment. Hold is the fallback when no scored action is available. The Utility comparison uses its original action choice.

The guard policy uses the following 28 features.

| Indices | Features |
| --- | --- |
| 0–2 | Guard health fraction, magazine fill fraction, reserve divided by three magazines |
| 3–8 | Direct visibility, shot blocked, known-target distance divided by twice weapon range, has knowledge, teammate report in use, report age divided by 20 seconds |
| 9–15 | Can move, at tactical marker, cover ready, flank ready, retreat ready, support ready, settling after defense |
| 16–19 | One-hot squad role in order unassigned, attacker, flanker, support |
| 20–27 | Action availability in action-ID order |

All fields are clamped to `[0, 1]`. Distance is `1` if target knowledge is absent. Distance and age come from perception or the accepted sighting report. Player health and mission outcome are used to calculate the training reward. The policy does not receive them as observations.

The initial reward is normalized player HP lost, minus half normalized selected-guard HP lost and 0.1 per terminal completed by the player. Player defeat adds 1 and extraction subtracts 1. A mission timeout ends the episode. A harness horizon or blocked scripted path truncates it. The reward includes player damage caused by the whole squad, so the team should test credit attribution with the broader curriculum.

## Player policy

Player actions are `0 Advance`, `1 Engage`, `2 Reload`, `3 TakeCover`, and `4 Search`. The observed features are health, magazine and reserve fractions, whether a guard is visible, whether the player has guard memory, whether it is reloading, whether cover is available, whether it is in cover, whether it recently took fire, normalized memory age, terminal progress, time remaining, and five action-mask bits in action order. Protocol version 3 reports scenarios and return-fire metrics while keeping both checkpoint layouts.

The player reward adds 0.35 per terminal, 0.1 per guard defeated, and 1 for extraction. It subtracts 0.75 times normalized health lost, 0.002 per step, and 1 on defeat. The player bot handles navigation, aim, and route retries. Guard health in player-run CSVs is the mean across all guards.

## What to share

- Share the branch or commit together with these docs. The implementation, configuration, and commands are tracked in Git.
- Share `ppo.zip`, `manifest.json`, `summary.json`, and the relevant CSV files with teammates as one bundle when they need to replay a checkpoint. Unity logs, Python environments, model weights, and raw runs live under the ignored `Artifacts/guard-rl` folder.
- Use `unity.log` if the trainer exits before connecting. Check the Editor version, license, and project lock first. Use `episodes.csv` to check outcomes and action choice coverage.
- The briefing's **PPO Squad** mode runs the exported update-128 guard actor in Unity C# on all three guards. The actor ships in the build. The headless Python launcher remains available for training and benchmark runs.

MaskablePPO uses a mask at training and evaluation time. [SB3-Contrib MaskablePPO documentation](https://sb3-contrib.readthedocs.io/en/v2.7.1/modules/ppo_mask.html)
