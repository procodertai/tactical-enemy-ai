# Guard RL work log

## Branch and first implementation

- Fetched `origin/main`, switched to `main` at `57fc9a5`, and created `codex/guard-rl`. Existing untracked workspace files stayed in place.
- Reused the original squad benchmark's scripted objective route in the headless Unity environment. The same route helper now drives both benchmarks.
- Added an Editor-only action selector for one guard, a versioned observation and mask, and episode reward and reset handling.
- Added a CPU MaskablePPO trainer, CSV and JSON run records, and matched Utility, masked random, and checkpoint evaluation.
- Compiled the game and Editor C# scripts against Unity 6000.6.0f1.

## First connection smoke test

A headless Substation run with seeds 42 and 43 completed four episodes across Utility and masked random. The bridge processed 251 decisions in 5.92 seconds after Editor startup. Of those, 67 offered more than one action. One route extracted in both arms. The other stalled after the first terminal in both arms. The result verifies communication, reset, and masking and exposes a limitation of the scripted opponent.

## First PPO checkpoint

Commit `0cd667b` completed a CPU MaskablePPO run on Substation with seed 42. It collected **4,096 decisions in 40.34 seconds** after Editor startup. **1,073 decisions (26.2%)** offered a choice. Fifty-six episodes finished across guards 01, 02, and 03. The player extracted in 43 and the scripted route stalled in 13. None of the guards took damage in this setup.

The run records are in `Artifacts/guard-rl/train-20261130T145600735095Z` on the training machine. Its `ppo.zip` was moved to `Artifacts/guard-rl/archived-checkpoints/train-20261130T145600735095Z` and has SHA-256 `ed514fa838f52774a51b3ea08b75b9017d906ceab5cf30d517c3a1753cd7c751`. The measured 101.53 decisions per second projects to roughly 82 minutes for 500,000 decisions in this same setup. Measure throughput again after changing the opponent or curriculum.

## First matched checkpoint evaluation

Ran the three policies on six Substation cases with seeds 1,000,100 through 1,000,105, rotating the controlled guard and the evaluation order. Full rows are in `Artifacts/guard-rl/eval-20261130T145707293837Z/comparison.csv`.

| Policy | Player extractions | Scripted route stalls | Mean final player HP |
| --- | ---: | ---: | ---: |
| Utility | 5 / 6 | 1 | 77.3 |
| Masked random | 6 / 6 | 0 | 73.3 |
| PPO | 5 / 6 | 1 | 84.0 |

The player had more health left against this PPO checkpoint than against Utility. The two stalls happened on different seeds. One case had zero decisions with multiple actions in every arm. These results do not establish a PPO improvement. The opponent's limited behavior and route stalls make this a check of the training and evaluation pipeline.

The next implementation task is a shooting opponent with recovery when a route is blocked. After adding it, rerun the matched Utility and masked-random scenarios before selecting a longer training budget. Rail Depot remains reserved for the transfer check.

## Existing comparison check

The original chase-only versus Squad tool completed all eight runs across Substation and Rail Depot with the shared route helper. The aggregate extraction counts matched the archived run (four Chase Only and three Squad). The stalled route and Squad convergence counts differed. Compare against fresh repeated runs on `main` before treating these metrics as a regression signal. The new CSVs and the prior reports are saved under `Artifacts/guard-rl/regression-20261130-215813` on the training machine.

## Independent guard and player jobs

- Reused the combat player bot from the earlier ML branch. Added temporary cooldowns for blocked objectives so they can be retried. Guard trainers can select this opponent with `--opponent bot`. The older walking opponent remains available for reproducing earlier results.
- Added `--agent player` with a separate action mask and reward. Player jobs face the original Utility squad. See the [training guide](TRAINING.md) for Windows and Apple Silicon commands.
- Compiled against Unity 6000.6.0f1 and trained both roles for 1,024 decisions on Windows. The combat-opponent guard run offered 380 policy choices and the player run offered 1,014. Both produced a final `ppo.zip` and were reloaded in a three-case paired evaluation.
- In the player check, PPO and the rule-based bot each extracted in all three cases. Masked random extracted in none. The PPO pilot rushed objectives without firing in those cases. In the guard check, Utility, PPO, and masked random each allowed two extractions, and the third case reached the time limit. These small runs verify the two training and evaluation paths.
- Run folders on the verification machine are `Artifacts/guard-rl/train-player-20261130T153600752498Z`, `train-guard-20261130T153633249049Z`, `eval-player-20261130T153755471728Z`, and `eval-guard-20261130T153816234811Z` under the same root. Mac validation and joint training remain project tasks.

## Return-fire player pilot

Added the optional combat style and mixed Substation scenarios. The style lets an engagement finish and rewards a hit on a guard who recently damaged the player. The original checkpoint remains usable with the same action and observation layout.

Trained a new player checkpoint for 8,192 decisions with seed 43. It took 78.48 seconds after Editor startup. The checkpoint is `Artifacts/guard-rl/train-player-20261130T162928124932Z/ppo.zip`. Evaluated it and the original 8,192-step player checkpoint on the same 12 held-out cases with seeds 1,000,300 through 1,000,311. Six had a guard relocated to the approach to a terminal or the exit. The result rows are in `Artifacts/guard-rl/eval-player-20261130T163110598503Z/comparison.csv`.

| Policy | Extractions | Return-fire responses | Return-fire hits | Mean final player HP |
| --- | ---: | ---: | ---: | ---: |
| Original PPO | 9 / 12 | 0 / 37 | 0 | 59.7 |
| Combat PPO | 11 / 12 | 16 / 48 | 8 | 43.7 |
| Rule-based player bot | 11 / 12 | 23 / 42 | 26 | 54.3 |
| Masked random | 8 / 12 | 19 / 61 | 54 | 36.0 |

Both PPO checkpoints extracted in five of the six pressure cases. The combat checkpoint returned fire in 9 of 25 pressure windows, with zero hits on the attacker within those windows. Its eight timely hits came from the standard cases. The pilot gives the team separate combat and rush-style checkpoints for future opponent comparisons.

## Joint PPO trainer

Added `ML/guard_rl/train_joint.py` to warm-start two MaskablePPO policies and collect separate player and guard rollouts from each shared Substation match. It keeps the policies fixed for a batch of complete matches, updates both, and saves a pair of checkpoints under the same update directory.

The Windows smoke run used the local 32,768-step player and 1,024-step guard checkpoints. It ran four matches and saved two pairs. The player gained 321 decisions and the guard gained 201. Both models changed weights after each update and reloaded with their optimizer state and correct step counters. The matches also passed a check of both independent reward totals. This run verifies training and saving both roles. It is too small to measure whether joint training improved either policy. The run is in `Artifacts/guard-rl/joint-20261130T171620296709Z`.
