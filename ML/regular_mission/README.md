# Regular-mission action model

This selector scores the existing legal actions on Substation and Rail Depot. It uses the same Utility AI choice as its baseline and chooses a different action only when the model predicts an advantage above the validation threshold. Squad coordination and mandatory rules remain in charge.

## Reproducing the model

Unpack the action data handoff, then run this command from the repository root with the handoff's pinned Python packages.

```sh
python ML/regular_mission/train_action_policy.py --data Artifacts/MissionActionData --output Assets/TacticalGame/Resources/ML --report Artifacts/MissionActionData/regular-mission-training.json
```

The data folder needs `mission-action-trials.parquet`, `mission-action-raw.parquet`, and `feature-spec.json`. The exporter writes the experimental `mission_action_model.json` and its `mission_action_parity.json` fixture. The model stores hashes of those three input files. The Unity squad demo retains its separate assets.

## Model choice and offline evidence

Models train on the 228 matched groups from the Substation training split. Each group has equal total fit weight. The team target rewards damage to the player and penalizes all squad damage, all guard deaths, and objective progress. Training subtracts the mean outcome of the legal choices in each group. The comparison also fits the original focal-guard target to measure its effect on validation.

Model and margin selection use the 144 grouped Substation validation starts. Candidates must reduce or preserve guard deaths and completed terminals, show a positive lower bound in an exploratory layout bootstrap, and override no more than half of validation starts. To qualify for experimental use, the candidate has to train on the team target and override to at least two different actions, each observed at least six times in validation. The selected tree uses depth five, at least twelve rows per leaf, a score margin of 12, and a maximum three-second override. A legal-action mask must also appear in training. Every abstention in the offline comparison uses the matched **free-running** Utility AI outcome.

| Candidate frozen by Substation validation | Substation team reward change per start | Rail Depot team reward change per start |
| --- | ---: | ---: |
| Selected team-centered shallow tree, margin 12 | +8.72 [2.53, 15.67] | +3.18 [−0.39, 6.72] |
| Shallow tree with focal target, margin 20 | +7.82 [2.64, 13.83] | +2.66 [−0.64, 5.90] |
| Random forest with focal target, margin 16 | +9.49 [3.64, 16.15] | +1.07 [−2.54, 4.56] |

The bracketed ranges are 95% resampling intervals over encounter layouts. Substation was used for tuning, so its numbers are selection evidence. Rail Depot was evaluated after these candidates were frozen. The selected tree had 60 interventions on Substation, including 50 Take Cover and 10 Investigate. On Rail Depot, it had 156 interventions, including 138 Take Cover, 14 Fire, and 4 Investigate. The data records seven learnable actions, with reliable interventions concentrated in the decisions above. Export parity was exact in the Python evaluator across all 2,948 action rows.

The result applies to three-second, one-guard interventions at scripted starts. Rail Depot's interval spans zero. The short rollouts leave open effects from repeated decisions, more varied opponents, and full objectives.
