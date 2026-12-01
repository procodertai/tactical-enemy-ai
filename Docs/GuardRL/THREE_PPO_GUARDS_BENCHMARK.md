# Three PPO guards versus three Utility guards

The results below use the earlier combat settings of 9 damage per guard hit and 1.5 seconds between guard shots. Running the commands on the shared `CombatBalance` rules measures the newer combat settings. Use a fresh benchmark output folder for that run.

All three PPO guards use the same saved policy. Each guard sends its own observations, squad role, and action mask to the model and receives its own action. The squad continues to use the game's existing shared sightings and role assignment. The benchmark uses the checkpoints from the 128-update run directly. That run trained one PPO guard per match with Utility teammates.

## Checkpoint selection and final test

- On Substation and Rail Depot, play 24 selection cases per map for each candidate. Compare the starting checkpoint and updates 32, 64, 96, and 128.
- For the guard learning curve, all three guards use the candidate checkpoint and face the same frozen PPO player from the earlier run's update 010. A separate run with three Utility guards sets the baseline. Log each PPO guard's decision count.
- For the player curve, each PPO player checkpoint and the rule-based player face three Utility guards.
- Select the guard checkpoint that allowed the fewest escapes and the player checkpoint that escaped most often. Break ties by player defeat count in the appropriate direction, then by the earlier checkpoint.
- On the final test, run 48 fresh matched cases per map with the selected player frozen. Compare three Utility guards with three PPO guards. Both arms use the same seeds, maps, mixed scenario setup, and 90-second horizon.
- Count escapes, defeats, timeouts, and terminal progress. Estimate uncertainty in the difference in extraction rates by resampling matched scenarios.

## Checkpoint results

| Checkpoint | Escapes against three PPO guards | Escapes by the PPO player against Utility |
| --- | ---: | ---: |
| Start | 32/48 | 28/48 |
| Update 32 | 29/48 | 28/48 |
| Update 64 | 27/48 | 44/48 |
| Update 96 | 24/48 | 45/48 |
| Update 128 | 32/48 | 45/48 |
| Baseline | 31/48 against Utility | 37/48 by the rule-based player |

Both roles selected update 96. All guard candidates faced the same earlier frozen PPO player, so the first column measures changes in guard checkpoint performance. The per-match `guard_decisions` column records PPO requests separately for guards 01, 02, and 03.

## Held-out results against the selected PPO player

| Map | Escapes against three Utility guards | Escapes against three PPO guards |
| --- | ---: | ---: |
| Substation | 48/48 | 41/48 |
| Rail Depot | 44/48 | 46/48 |
| Overall | 92/96 | 87/96 |

The PPO squad defeated the player nine times and the Utility squad defeated the player four times. Neither setup had a timeout. In nine paired scenarios only Utility allowed an escape, and in four only PPO allowed an escape. The escape rate was 5.21 percentage points lower against PPO, with a paired 95% interval of −12.50 to +2.08 points for PPO minus Utility. The observed advantage came from Substation. Utility stopped two more escapes on Rail Depot.

Against Utility, 95 runs reached one or more terminals and 94 reached both. Against PPO, 88 reached one or more and 88 reached both. The largest gap in mission progress appeared at the first terminal milestone.

[Raw matches](../../Artifacts/guard-rl/ppo-benchmark-3-guards/matches.csv) · [Summary](../../Artifacts/guard-rl/ppo-benchmark-3-guards/summary.json) · [Slide charts](../../Artifacts/guard-rl/ppo-benchmark-3-guards/slides)

## God View demo

Both clips use Substation seed 1310044 and the frozen update-96 player. In both clips the player restored two terminals. The player escaped against Utility and was defeated against PPO. This seed was chosen to show a contrast. The full benchmark measures how often that outcome occurred.

[Side-by-side video](../../Artifacts/guard-rl/ppo-benchmark-3-guards/demo/side-by-side.mp4)

## Reproduce

Close the Unity Editor for this project and run these commands from the project root.

```powershell
$rlPython = '.\Artifacts\guard-rl\.venv\Scripts\python.exe'
$rlUnity = 'D:\Unity\Hub\Editor\6000.6.0f1\Editor\Unity.exe'
$rlRun = 'Artifacts/guard-rl/joint-20261130T213220203353Z'
$rlReference = 'Artifacts/guard-rl/joint-20261130T194357627612Z/update-010/player_ppo.zip'
$rlBenchmark = 'Artifacts/guard-rl/ppo-benchmark-3-guards-rerun'

& $rlPython -B -u ML/guard_rl/eval_joint.py --unity $rlUnity --run $rlRun --reference-player $rlReference --ppo-guards 3 --output $rlBenchmark
& $rlPython -B ML/guard_rl/plot_ppo_benchmark.py $rlBenchmark
```

For another video capture, use an FFmpeg executable with H.264 support and a fresh video output folder.

```powershell
& $rlPython -B -u ML/guard_rl/record_ppo_benchmark.py $rlBenchmark --unity $rlUnity --ffmpeg (Get-Command ffmpeg).Source --output "$rlBenchmark/demo-replay"
```

[Benchmark artifacts](../../Artifacts/guard-rl/ppo-benchmark-3-guards)
