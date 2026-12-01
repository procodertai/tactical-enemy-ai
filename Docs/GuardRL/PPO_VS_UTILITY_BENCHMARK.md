# PPO versus Utility guards

The results below use the earlier combat settings of 9 damage per guard hit and 1.5 seconds between guard shots. The current shared `CombatBalance` rules need their own benchmark.

The benchmark separates checkpoint selection from the final comparison. Every policy in a comparison plays the same maps, seeds, player profiles, opening setups, and 90-second mission horizon.

## Results

Update 96 won selection for both roles. The player escaped in 45 of 48 matches against Utility, up from 28 for the starting PPO player and 37 for the rule-based player. Update 128 tied update 96, so the earlier checkpoint was selected. The selected guard allowed 29 of 48 escapes against the frozen reference PPO player, compared with 30 for the starting guard and 31 for Utility.

| Map | Utility squad escapes | PPO guard + Utility teammates escapes |
| --- | ---: | ---: |
| Substation | 48/48 | 45/48 |
| Rail Depot | 44/48 | 47/48 |
| Overall | 92/96 | 92/96 |

Each setup defeated the player four times. No matches timed out. In four paired cases only Utility allowed an escape, and in four only the PPO setup did. The aggregate difference was 0.0 percentage points, with a 95% paired bootstrap interval from −5.21 to +6.25 points for PPO minus Utility. The player improved against fixed Utility guards on the selection suite. The final guard comparison gives no overall reason to switch from Utility.

[Raw matches](../../Artifacts/guard-rl/ppo-benchmark-128/matches.csv) · [Summary](../../Artifacts/guard-rl/ppo-benchmark-128/summary.json) · [Slide charts](../../Artifacts/guard-rl/ppo-benchmark-128/slides)

## Checkpoint selection

- Compare the starting checkpoint and updates 32, 64, 96, and 128. The starting checkpoint is the pair loaded before the 128-update run.
- Run 24 cases per map on Substation and Rail Depot. The guard candidates face the same frozen PPO player from the previous run's update 010. The player candidates and the rule-based player face Utility squads.
- Pick the PPO guard that allows the fewest escapes, using more player defeats and then the earlier checkpoint as tiebreakers. Pick the PPO player with the most escapes, using fewer defeats and then the earlier checkpoint as tiebreakers.
- Plot checkpoint extraction rates against cumulative training decisions. The points include both maps. The intervals show uncertainty in each checkpoint's extraction rate.

## Final comparison

- Run 48 fresh cases on each map per guard setup. Freeze the selected PPO player checkpoint for both setups.
- One arm uses Utility for all three guards. The other uses one PPO guard and two Utility teammates. Rotate the PPO slot across the three guards. The Unity harness uses deterministic masked PPO inference.
- Report escape, defeat, and timeout counts. Count progress at three cumulative milestones. A run may reach one terminal, both terminals, and extraction.
- Calculate the difference in extraction rate as PPO minus Utility. A negative value favors the PPO guard. Bootstrap matched scenarios to estimate the paired 95% interval.
- The God View clips show the two setups on Substation seed 1310013, chosen to show a contrast in outcomes. The camera runs replay the starting scenario with the same policies. Use the full test set for claims about performance. [Side-by-side video](../../Artifacts/guard-rl/ppo-benchmark-128/demo-labelled/side-by-side.mp4)

## Reproduce

From the project root in PowerShell, with the Unity Editor for this project closed:

```powershell
$rlPython = '.\Artifacts\guard-rl\.venv\Scripts\python.exe'
$rlUnity = 'D:\Unity\Hub\Editor\6000.6.0f1\Editor\Unity.exe'
$rlRun = 'Artifacts/guard-rl/joint-20261130T213220203353Z'
$rlReference = 'Artifacts/guard-rl/joint-20261130T194357627612Z/update-010/player_ppo.zip'
$rlBenchmark = 'Artifacts/guard-rl/ppo-benchmark-128-reproduction'

& $rlPython -B -u ML/guard_rl/eval_joint.py --unity $rlUnity --run $rlRun --reference-player $rlReference --ppo-guards 1 --output $rlBenchmark
& $rlPython -B ML/guard_rl/plot_ppo_benchmark.py $rlBenchmark
```

To capture again, choose a fresh output folder and use an FFmpeg executable with the H.264 encoder available:

```powershell
& $rlPython -B -u ML/guard_rl/record_ppo_benchmark.py $rlBenchmark --unity $rlUnity --ffmpeg (Get-Command ffmpeg).Source --output "$rlBenchmark/demo-replay"
```

[Benchmark artifacts](../../Artifacts/guard-rl/ppo-benchmark-128)
