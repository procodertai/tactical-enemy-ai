# Joint PPO checkpoint benchmark

This benchmark compares the checkpoints from before the 16-update joint run, after update 10, and after update 16. Each policy was evaluated against a fixed opponent. The matches used the 2.5-second terminal interaction, 9 damage per guard hit, a 1.5-second shot interval, and a 90-second evaluation limit.

## Selected checkpoints

- **Player** — [Update 010, 80,739 steps](../../Artifacts/guard-rl/joint-20261130T194357627612Z/update-010/player_ppo.zip)
- **Guard** — [Starting checkpoint, 66,759 steps](../../Artifacts/guard-rl/joint-20261130T193757963983Z/update-002/guard_ppo.zip)

## Candidates

| Candidate | Player steps | Guard steps | Checkpoint folder |
| --- | ---: | ---: | --- |
| Start | 34,599 | 66,759 | [Starting pair](../../Artifacts/guard-rl/joint-20261130T193757963983Z/update-002) |
| Update 010 | 80,739 | 87,567 | [Middle pair](../../Artifacts/guard-rl/joint-20261130T194357627612Z/update-010) |
| Update 016 | 109,880 | 100,039 | [Final pair](../../Artifacts/guard-rl/joint-20261130T194357627612Z/update-016) |

## Test design

| Stage | Map and role | Cases per policy | Seeds | Fixed opponent and comparison |
| --- | --- | ---: | --- | --- |
| Selection | Substation player | 48 | 1000800–1000847 | Utility guards. Compare the three PPO players with the rule-based player. Half the cases have a guard starting on the approach to a terminal or the exit. |
| Selection | Substation guard | 48 | 1000900–1000947 | The same seeded player bot. Compare the three PPO guards with Utility guard AI. There are 36 objective runs and 12 hunt runs. |
| Transfer | Rail Depot player | 24 | 1001000–1001023 | Utility guards on the authored map. Compare the selected player with the starting checkpoint and the rule-based player. |
| Transfer | Rail Depot guard | 24 | 1001100–1001123 | The same seeded player bot on the authored map. Compare the selected guard with the starting checkpoint and Utility guard AI. There are 18 objective runs and 6 hunt runs. |

Within a case, each policy uses the same starting scenario, seed, time limit, and guard slot. Policy order rotates between cases. PPO uses deterministic action selection and the game's legal-action masks. In guard runs, one guard uses the tested controller and the other guards use Utility AI.

- The player checkpoint needs to finish within one extraction of the starting checkpoint on Substation. Eligible checkpoints are ranked by the number of contested cases with at least one confirmed return-fire hit, then average final player health, then extractions.
- The guard checkpoint is selected by fewest player extractions on the Substation objective runs, then lowest average final player HP, then most survivals for the selected guard. Hunt outcomes are reported separately because the bot pursues the squad in those cases.
- Rail Depot is evaluated after selection. Its results measure transfer to the authored map with the same terminal rules. Its player cases use the normal spawn layout.

A confirmed return-fire hit is rifle damage to the guard that recently hit the player, within that guard's 2.5-second response window. Average final player HP includes defeats at zero HP.

## Substation player selection

| Player | All extractions | Contested extractions | Contested cases with a return-fire hit | Mean final HP |
| --- | ---: | ---: | ---: | ---: |
| Rule-based player | 41/48 | 19/24 | 6/24 | 63.7 |
| Start | 36/48 | 20/24 | 2/24 | 56.1 |
| **Update 010** | **36/48** | **19/24** | **5/24** | **53.2** |
| Update 016 | 33/48 | 17/24 | 4/24 | 53.9 |

**Select player update 010.** It met the 35-extraction minimum and increased the number of contested cases with a return-fire hit from two to five. Four cases changed from defeat to extraction and four changed in the other direction. The rule-based player had the strongest overall extraction and health results. [Substation player runs](../../Artifacts/guard-rl/joint-benchmark-20261130T201157Z/Substation-player/comparison.csv)

## Substation guard selection

Lower extraction and player HP favor the guard. Guard survivals refer to the one guard whose policy was being evaluated.

| Guard | Player extractions on objective runs | Mean final player HP on objective runs | Selected guard survived | Player defeats on hunt runs |
| --- | ---: | ---: | ---: | ---: |
| Utility AI | 21/36 | 46.1 | 12/36 | 4/12 |
| **Start** | **20/36** | **45.3** | **11/36** | **4/12** |
| Update 010 | 20/36 | 45.3 | 10/36 | 4/12 |
| Update 016 | 20/36 | 45.3 | 11/36 | 4/12 |

**Keep the starting guard.** All three PPO guards matched on every objective extraction outcome. The starting guard and update 016 tied on every ranking metric, so the earlier checkpoint was retained. Utility allowed one additional extraction. The eight remaining hunt cases reached the time limit for each policy. [Substation guard runs](../../Artifacts/guard-rl/joint-benchmark-20261130T201157Z/Substation-guard/comparison.csv)

## Rail Depot transfer

### Player

| Player | Extractions | Cases with a return-fire hit | Mean final HP |
| --- | ---: | ---: | ---: |
| Rule-based player | 18/24 | 10/24 | 58.1 |
| Start | 16/24 | 3/24 | 41.9 |
| **Selected update 010** | **18/24** | **7/24** | **55.5** |

Update 010 gained two net extractions and raised the number of cases with a return-fire hit from three to seven. Its extraction count matched the rule-based player, which had more return-fire cases and slightly higher final HP. The Rail Depot comparison covers the authored routes. [Rail Depot player runs](../../Artifacts/guard-rl/joint-benchmark-20261130T201157Z/RailDepot-player/comparison.csv)

### Guard

| Guard | Player extractions on objective runs | Mean final player HP on objective runs | Selected guard survived | Player defeats on hunt runs |
| --- | ---: | ---: | ---: | ---: |
| Utility AI | 15/18 | 64.8 | 4/18 | 2/6 |
| Selected starting guard | 16/18 | 67.4 | 3/18 | 2/6 |

Utility prevented one more extraction and dealt slightly more damage on objective runs. Both policies reached the time limit in four of the six hunt cases. The PPO guard's one-extraction advantage on Substation reversed on Rail Depot. [Rail Depot guard runs](../../Artifacts/guard-rl/joint-benchmark-20261130T201157Z/RailDepot-guard/comparison.csv)

## Decision

Keep update 010 as the learned player checkpoint. Keep the starting guard as the PPO reference for future experiments and Utility AI as the default guard policy. The player improved against fixed opponents on the transfer map. The three PPO guard candidates had the same objective extraction outcomes on Substation, and the selected one trailed Utility by one case on Rail Depot.

Use the rule-based player and Utility AI as fixed baselines for future comparisons. Further guard training should target preventing objective completion using multiple fixed player behaviors. The selected checkpoint ZIPs came from different updates and were scored against fixed opponents. A head-to-head run with the selected pair would measure how they play together.

The machine-readable report contains the seeds, metrics, checkpoint paths, and SHA-256 checksums. All four comparison CSVs are in the local artifact directory. [Benchmark summary](../../Artifacts/guard-rl/joint-benchmark-20261130T201157Z/summary.json)

## Slide figures

The plotting script renders 16:9 charts in 1920 × 1080 PNG and vector SVG. Run it from the repository root with the existing training environment.

```powershell
$python = ".\Artifacts\guard-rl\.venv\Scripts\python.exe"
& $python -B ML/guard_rl/plot_joint_benchmark.py --benchmark "Artifacts/guard-rl/joint-benchmark-20261130T201157Z"
```

The player chart shows mission extractions against the same Utility guards. The guard chart shows player defeats in objective matches against the same rule-based player. Bar labels show match counts and the axes show rates. [Slide figures folder](../../Artifacts/guard-rl/joint-benchmark-20261130T201157Z/presentation)
