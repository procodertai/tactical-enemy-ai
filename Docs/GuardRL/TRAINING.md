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

## After independent training

Keep both independent checkpoints for comparisons. The next implementation is a two-policy training loop that loads the two checkpoints and records separate experience for each side. The commands above train one side at a time.

For an Editor startup failure, open the `unity.log` inside the printed run folder. Verify the Unity version, license, Editor executable path, and that the checkout is open in only one Editor process.
