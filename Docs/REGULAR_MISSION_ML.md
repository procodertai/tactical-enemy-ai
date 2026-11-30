# Learned guard actions in regular missions

At the Substation or Rail Depot briefing, choose **Squad** with **F6** and press **F8** to toggle the learned action selector. Fresh missions start with Utility AI. During a mission, **F2** shows Guard 01's current action, scored decisions, and learned overrides. The existing **V** and **F7** views show the squad's movement, reports, roles, and perception.

The selector reads the same guard observations and legal options as Utility AI. It predicts the outcome of each legal action and compares the best prediction with Utility AI's current choice. Only a prediction gain above the validation threshold starts a learned override. Mode, model compatibility, legal masks, and starting-state coverage can each send the decision back to Utility AI.

The training rollouts changed one guard at a time. The game permits one learned commitment per squad in each three-second intervention window. Losing a legal action or the last known target, a mandatory rule, a teammate going down, or fresh contact can release the commitment. Reloads finish on the existing weapon system. The normal mission coordinator, roles, sight sharing, patrols, and movement remain active.

The point of comparison is a policy choice at the decision point. A choice that agrees with Utility AI lets Utility AI continue at its usual decision cadence. See the [training and offline comparison](../ML/regular_mission/README.md) for the team reward, selection threshold, held-out map, and model reproduction.

## Unity checks

In **Tactical Game → ML Data**, **Check regular-mission policy parity** verifies the frozen Python fixture against the C# encoding and evaluator. **Tactical Game → AI Evaluation → Run regular-mission ML comparison** starts matched runs from the normal scenes with the same seeded opponent for Utility and learned actions.

The batch entry points below take the usual Unity `-batchmode -nographics -projectPath <path> -executeMethod <entry-point> -logFile <path>` arguments.

| Check | Entry point |
| --- | --- |
| Export and feature parity | `TacticalGame.Editor.RegularMissionMLParity.CheckBatch` |
| Short repeated comparison | `TacticalGame.Editor.RegularMissionMLComparison.RunSmokeBatch` |
| Full regular missions | `TacticalGame.Editor.RegularMissionMLComparison.RunBatch` |
| Both maps' normal gameplay | `TacticalGame.Editor.PlayChecks.Run` |

The full comparison defaults to 12 seeds per map and the authored mission time limit. `-missionMlPairsPerMap` and `-missionMlSeed` choose the sample and starting seed. `-missionMlHorizonSeconds` sets an optional shorter horizon. Each run writes a manifest, per-arm outcomes, paired differences, and a paired summary to `Artifacts/regular-mission-ml/`.

## Full-mission results

Unity 6000.6.0f1 completed 48 matched pairs with 24 seeds per map and the normal mission timer. Both arms ran with 60 Hz frame and physics steps. Every pair used the same initial scene, bot seed, skill, and goal. All pairs had matching starting snapshots. The scored decisions produced 73 learned overrides across the 48 learned-mode runs.

| Outcome | Utility AI | Learned actions |
| --- | ---: | ---: |
| Player extractions on Substation | 10 / 24 | 9 / 24 |
| Player extractions on Rail Depot | 10 / 24 | 11 / 24 |
| Player extractions overall | 20 / 48 | 20 / 48 |
| Total guards alive at the end | 24 | 25 |
| Mean squad health at the end | 38.54 | 48.96 |
| Mean measured guard decision time per mission | 0.98 ms | 1.69 ms |

The mean paired squad-health difference was +10.42 HP with an exploratory 95% interval of −2.60 to +24.48. The paired extraction-rate interval was −6.25 to +6.25 percentage points. Utility remains the default and the learned selector stays experimental. The timing measures the guard decision code in the headless runs. Human playtesting and overall frame timing are separate measurements.

The policy matched all 46 Unity parity fixtures exactly. The short same-seed replays reproduced the measured gameplay outcomes on both maps. The ordinary gameplay suites and Thien's existing demo logic and 505-row parity check also passed.

## Longer training outcomes

An additional 244 Substation layouts supplied 1,112 action and control rows. The combined varied dataset had 160 training, 105 validation, and 43 Rail Depot transfer groups after excluding mandatory and single-option decisions. Comparing checkpoints from the same replays, 255 of 860 informative action pairs changed order from three to twelve seconds.

The strongest twelve-second candidate was a random forest trained against the free-running Utility control. On the fixed Substation validation split it improved team reward by 13.77 points per start and reduced guard deaths by 16. It also allowed one additional player extraction, so it failed the mission-outcome validation gate. In that replay, the learned choice and Utility control had the same composite team reward even though only the learned choice allowed extraction. The project keeps the tested experimental tree and Utility default. The analysis and exact replay rows are in `Artifacts/MissionLongHorizon/resumed-analysis/`.
