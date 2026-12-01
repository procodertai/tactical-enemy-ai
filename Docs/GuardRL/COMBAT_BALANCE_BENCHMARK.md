# Three PPO guards under the shared combat balance

This evaluation uses Ngan's combat balance from commit `60bb047`. Guards deal 25 damage per hit, fire up to seven shots per second after a 0.5-second warning, and use up to four degrees of spread. The saved PPO checkpoints were trained under the earlier combat settings. All three PPO guards share one checkpoint and make their own masked decisions.

## How the matchup was selected

1. Screen the starting PPO player and updates 32, 64, 96, and 128 against Utility on 24 cases per map. Include the rule-based player. Shortlist up to two PPO players within two escapes of the strongest PPO player and at or above the rule-based player. If none meet the rule-based baseline, advance the strongest PPO player.
2. On a separate set of 24 cases per map, evaluate each shortlisted player against all five three-guard PPO checkpoints and the Utility squad. Select each player's strongest guard checkpoint by fewest escapes, then most defeats, then earliest checkpoint. Select the pairing with the largest reduction in escapes relative to Utility, using the player-screen ranking to break ties.
3. Freeze that pair and run 48 fresh matched scenarios per map. Both guard squads face the same PPO player. Compare escapes, defeats, timeouts, and terminal progress.

The same two maps, mixed scenarios, and 90-second horizon apply to both policy arms. Player-screen seeds start at 1,510,000, guard-selection seeds at 1,610,000, and final-test seeds at 1,710,000. Rail Depot adds 1,000 in each phase. The charts for learning use fixed scenarios and cumulative training decisions. Use the held-out comparison to judge the selected matchup. The selection process favors an opponent against whom PPO guards performed well, so this test evaluates that pairing.

## Checkpoint selection results

| Checkpoint | Escapes by the PPO player against Utility | Escapes against three PPO guards |
| --- | ---: | ---: |
| Start | 17/48 | 17/48 |
| Update 32 | 14/48 | 17/48 |
| Update 64 | 16/48 | 16/48 |
| Update 96 | 15/48 | 16/48 |
| Update 128 | 16/48 | 14/48 |
| Baseline | 19/48 by the rule-based player | 18/48 against Utility |

The strongest PPO player was the checkpoint at the start of the 128-update run. It was two escapes behind the rule-based player on the screen and was the only checkpoint advanced. With that opponent fixed, update 128 was the strongest guard checkpoint. The selection result measures how these previously trained checkpoints handle the new balance.

## Held-out results

| Map | Player escapes against Utility | Player escapes against three PPO guards |
| --- | ---: | ---: |
| Substation | 17/48 | 15/48 |
| Rail Depot | 23/48 | 18/48 |
| Overall | 40/96 | 33/96 |

The PPO squad defeated the player 63 times and Utility defeated the player 56 times. There were zero timeouts. In 12 paired scenarios only Utility allowed an escape, and in five only PPO allowed an escape. The escape rate was 7.29 percentage points lower against PPO. The 95% paired interval for PPO minus Utility was −15.62 to +1.04 points.

Against Utility, 41 runs reached at least one terminal and 40 reached both. Against PPO, 38 reached at least one and 33 reached both. Every player who restored both terminals then escaped. The largest difference appeared by the second terminal.

[Raw match data](../../Artifacts/guard-rl/ppo-benchmark-3-guards-combat-balance/matches.csv) · [Summary](../../Artifacts/guard-rl/ppo-benchmark-3-guards-combat-balance/summary.json) · [Slide charts](../../Artifacts/guard-rl/ppo-benchmark-3-guards-combat-balance/slides)

## God View demo

Substation seed 1710027 was selected to illustrate a difference in outcomes. The frozen player restored both terminals and escaped against Utility. Against three PPO guards, the same player was defeated before completing a terminal. The capture reproduced the measured outcomes and terminal counts in both arms.

[Side-by-side video](../../Artifacts/guard-rl/ppo-benchmark-3-guards-combat-balance/demo/side-by-side.mp4)

## Reproduce

Close the Unity Editor for this project before running these commands from the project root.

```powershell
$rlPython = '.\Artifacts\guard-rl\.venv\Scripts\python.exe'
$rlUnity = 'D:\Unity\Hub\Editor\6000.6.0f1\Editor\Unity.exe'
$rlRun = 'Artifacts/guard-rl/joint-20261130T213220203353Z'
$rlBenchmark = 'Artifacts/guard-rl/ppo-benchmark-3-guards-combat-balance'

& $rlPython -B -u ML/guard_rl/eval_joint.py --unity $rlUnity --run $rlRun --select-matchup --ppo-guards 3 --output $rlBenchmark
& $rlPython -B ML/guard_rl/plot_ppo_benchmark.py $rlBenchmark
& $rlPython -B -u ML/guard_rl/record_ppo_benchmark.py $rlBenchmark --unity $rlUnity --ffmpeg (Get-Command ffmpeg).Source --output "$rlBenchmark/demo-replay"
```

[Benchmark artifacts](../../Artifacts/guard-rl/ppo-benchmark-3-guards-combat-balance)
