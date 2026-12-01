# Train the guards or the player

Use the `codex/guard-rl` branch. Each teammate can train one role on their own computer and share their checkpoint. Both jobs use the normal Substation mission.

| Role | Policy being trained | Fixed opponent |
| --- | --- | --- |
| Guard | One guard at a time, rotating through the squad | A player bot that can shoot, reload, advance objectives, and try another route when blocked |
| Player | The player bot's high-level choices, such as advancing, engaging, taking cover, and reloading | All three guards on the original Squad Utility AI |

Both jobs use MaskablePPO. Unity executes movement, aiming, shots, interactions, and guard coordination.

## Get the branch

In a new folder:

```sh
git clone --branch codex/guard-rl --single-branch https://github.com/procodertai/tactical-enemy-ai.git
cd tactical-enemy-ai
```

If you already have the repository, fetch the branch and switch to it. Use `git rev-parse HEAD` to check that both trainers start from the same commit. Use Unity **6000.6.0f1** with an active Editor license and **64-bit Python 3.12**. Close any Unity Editor window using this checkout before launching a run.

## Apple Silicon Mac

Run these commands in Terminal from the repo root. Use a native ARM64 Python 3.12. Replace the Editor path if Unity Hub installed it elsewhere.

```bash
python3.12 -m venv Artifacts/guard-rl/.venv
rl_python="Artifacts/guard-rl/.venv/bin/python"
rl_unity="/Applications/Unity/Hub/Editor/6000.6.0f1/Unity.app/Contents/MacOS/Unity"
"$rl_python" -m pip install -r ML/guard_rl/requirements.txt
"$rl_python" -m pip check
```

**Guard trainer**

```bash
"$rl_python" -u ML/guard_rl/run.py smoke --agent guard --opponent bot --unity "$rl_unity" --pairs 3
"$rl_python" -u ML/guard_rl/run.py train --agent guard --opponent bot --unity "$rl_unity" --steps 8192 --seed 42
```

**Player trainer**

```bash
"$rl_python" -u ML/guard_rl/run.py smoke --agent player --unity "$rl_unity" --pairs 3
"$rl_python" -u ML/guard_rl/run.py train --agent player --unity "$rl_unity" --steps 8192 --seed 43
```

The macOS setup targets Apple Silicon. The pinned PyTorch release publishes macOS ARM64 wheels. If one laptop is Intel, use a verified training machine for that job. Run the smoke test on each Mac before starting a longer job. [PyTorch release files](https://pypi.org/project/torch/2.7.1/) · [Unity Editor command-line arguments](https://docs.unity.cn/Manual/EditorCommandLineArguments.html)

## Windows

Run these commands in PowerShell from the repo root. If you already created the local environment with these versions, keep it and set the two paths.

```powershell
py -3.12 -m venv Artifacts/guard-rl/.venv
$guardRlPython = ".\Artifacts\guard-rl\.venv\Scripts\python.exe"
$guardRlUnity = "D:\Unity\Hub\Editor\6000.6.0f1\Editor\Unity.exe"
& $guardRlPython -m pip install "torch==2.7.1+cpu" --index-url https://download.pytorch.org/whl/cpu
& $guardRlPython -m pip install -r ML/guard_rl/requirements.txt
& $guardRlPython -m pip check
```

Choose one role and run its smoke test first.

```powershell
# Guard
& $guardRlPython -u ML/guard_rl/run.py smoke --agent guard --opponent bot --unity $guardRlUnity --pairs 3
& $guardRlPython -u ML/guard_rl/run.py train --agent guard --opponent bot --unity $guardRlUnity --steps 8192 --seed 42

# Player
& $guardRlPython -u ML/guard_rl/run.py smoke --agent player --unity $guardRlUnity --pairs 3
& $guardRlPython -u ML/guard_rl/run.py train --agent player --unity $guardRlUnity --steps 8192 --seed 43
```

## Find, evaluate, and share a checkpoint

The trainer prints a directory such as `Artifacts/guard-rl/train-player-...` or `Artifacts/guard-rl/train-guard-...`. The final model is `ppo.zip`. The run also records training settings in `manifest.json`, throughput and action counts in `summary.json`, and episode outcomes in `episodes.csv`. Start with the small run above and review the episode outcomes before increasing the step budget.

Set `rl_model` to the path to your own `ppo.zip` and run the evaluation command for your role. These are macOS commands. On Windows, replace `"$rl_python"` with `& $guardRlPython` and use the corresponding PowerShell variables.

```bash
# Guard checkpoints use the same bot opponent as training.
"$rl_python" ML/guard_rl/run.py eval --agent guard --opponent bot --unity "$rl_unity" --model "$rl_model" --pairs 6 --seed 1000100

# Player checkpoints face the original Utility squad.
"$rl_python" ML/guard_rl/run.py eval --agent player --unity "$rl_unity" --model "$rl_model" --pairs 6 --seed 1000100
```

The evaluation runs the role's original policy, masked-random choices, and PPO on matched cases and writes `comparison.csv`. Compare extractions, player HP, guards defeated, and shots fired. Record `Horizon` and `RouteBlocked` separately from player defeats. Use one computer for the final paired benchmarks and reserve Rail Depot for the transfer check.

Share `ppo.zip` together with `manifest.json`, `summary.json`, `episodes.csv`, and the evaluation's `comparison.csv`. Include the role and Git commit in the name of the bundle. Train runs stay local under the ignored `Artifacts` folder.

## Train a player that returns fire

Add `--player-style combat --scenario mixed` to a player training command. Combat style lets the bot finish a short engagement that it chose while it still sees the same guard and has ammunition. It adds a small bonus for verified rifle damage to a guard within 2.5 simulated seconds of a nonlethal hit from that guard. The bonus is capped at 0.12 per guard and 0.30 per episode. The usual extraction and survival rewards still apply.

Mixed scenarios use the original Substation layout on odd seeds. On even seeds, one guard starts on the approach to a terminal or the exit and continues using normal Utility movement. Use `--scenario pressure` to evaluate exclusively on these contested cases. Use the same style and scenario settings for all checkpoints in a comparison.

```powershell
& $guardRlPython -u ML/guard_rl/run.py train --agent player --player-style combat --scenario mixed --unity $guardRlUnity --steps 8192 --seed 43
& $guardRlPython -u ML/guard_rl/run.py eval --agent player --player-style combat --scenario mixed --unity $guardRlUnity --model $newPlayerModel --reference-model $oldPlayerModel --pairs 12 --seed 1000300
```

Set `$newPlayerModel` and `$oldPlayerModel` to the two `ppo.zip` paths. The output labels them `ppo` and `ppo_reference`. Compare extractions and survival alongside `return_fire_responses / return_fire_opportunities`, grouped by `scenario`. Each opportunity is a 2.5-second window opened by a nonlethal hit from one guard. A response is a shot aimed at that guard during the window. `return_fire_hits` counts damage landed during those windows. The old checkpoint can still be used with standard style and the original scenarios.

To resume the 8,192-step combat checkpoint on this machine and reach 32,768 total decisions, run this from the repository root after setting `$guardRlPython` and `$guardRlUnity` as shown above.

```powershell
$combatCheckpoint = "Artifacts/guard-rl/train-player-20261130T162928124932Z/ppo.zip"
& $guardRlPython -u ML/guard_rl/run.py train --agent player --player-style combat --scenario mixed --unity $guardRlUnity --resume $combatCheckpoint --steps 24576 --seed 44
```

`--steps` adds decisions to the checkpoint's existing counter. A resumed run starts fresh episodes, restores the policy and optimizer, and writes a new run folder. Use the new folder's `ppo.zip` when it finishes.

## Select the best player checkpoint

After player training finishes, set `$playerRun` to the folder printed on the `Run output` line. Give the selector the original rush-style player checkpoint as its reference.

```powershell
$playerRun = "Artifacts/guard-rl/train-player-<timestamp>"
$rushReference = "Artifacts/guard-rl/train-player-20261130T160150857070Z/ppo.zip"
& $guardRlPython -B -u ML/guard_rl/select_player_checkpoint.py --unity $guardRlUnity --run $playerRun --reference $rushReference
```

This evaluates the final checkpoint, the numbered snapshots, and the starting checkpoint if the run resumed from one that is still available. All policies play the same 24 Substation validation cases, half of them contested. A candidate can finish at most one extraction behind the rush reference. Among eligible candidates, the selector prioritizes the number of contested cases with a confirmed return-fire hit, then average remaining health.

The command prints a `best-player-...` folder containing `best_ppo.zip`, `selection.json`, and `comparison.csv`. If every candidate misses the extraction threshold, the folder contains the evaluation results and the command reports that no checkpoint qualified. Share the player bundle and keep the guard checkpoint in its own bundle. Reserve Rail Depot for the final held-out comparison.

## Train the player and guard together

Bring the two checkpoint ZIPs onto one machine. Keep both independent checkpoints for comparisons. Launch the joint trainer from the repo root, with Unity closed for this project. Set both variables to the checkpoint files you want to start from.

```powershell
$playerModel = "Artifacts/guard-rl/train-player-20261130T165507488584Z/ppo.zip"
$guardModel = "C:\path\to\your-friends\guard_ppo.zip"
& $guardRlPython -B -u ML/guard_rl/train_joint.py --unity $guardRlUnity --player-model $playerModel --guard-model $guardModel --steps-per-update 256 --updates 2 --seed 45
```

On macOS, use `"$rl_python"` and `"$rl_unity"` from the setup above and use macOS paths for both ZIPs.

One learned guard faces the learned player in the same Substation match. The learned guard slot rotates by match, and its teammates use Utility AI. The policies keep their own action masks, rewards, optimizer states, and step counters. Both policies stay fixed during a batch of complete matches, then both update. The trainer collects at least `--steps-per-update` new decisions for each policy. The counts can differ because the player and guard can act at different times. A match that reaches the configured horizon ends the training episode for both.

The default uses mixed scenarios with contested objectives in about half of the matches. Both models are saved together under `Artifacts/guard-rl/joint-.../update-001`, then under the next update number. Each update directory contains `player_ppo.zip`, `guard_ppo.zip`, and a summary with the individual step counts. Use both ZIPs from the same update to continue. The run folder's `matches.csv` logs shared scenarios, outcomes, and decisions per role.

For a longer run, raise `--updates` after verifying that a small run saves both policies. If one role falls short of the decision target before the match cap, lower `--steps-per-update` or raise `--max-matches-per-update`. The single-role evaluation commands can still evaluate the resulting checkpoints against their fixed baselines.

For an Editor startup failure, open the `unity.log` inside the printed run folder. Verify the Unity version, license, Editor executable path, and that the checkout is open in only one Editor process.
