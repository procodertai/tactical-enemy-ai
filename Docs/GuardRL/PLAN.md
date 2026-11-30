# Last Light guard reinforcement learning

Test whether a learned guard action selector improves regular missions compared with the Utility AI on `main`. Start with one learned guard per episode and rotate the controlled guard so the policy encounters different squad roles. The other guards and the squad coordinator keep running their existing logic. The policy selects high-level actions. Unity handles perception, shared sightings, navigation, reservations, movement, and weapon execution.

The initial experiment uses Substation. Reserve Rail Depot for final transfer evaluation after freezing the observation, reward, and model selection procedure.

## 1. Verify the training environment

- Run the headless smoke procedure in the [handoff](HANDOFF.md). Check that the real mission starts with a vulnerable player, three registered guards, and coordination enabled.
- Verify that the same seed and guard index select the same scenario for every policy. Repeat several Utility rounds with identical settings and compare the results. Record any nondeterminism before comparing policies.
- Verify that no policy can fire at an unseen or blocked target, move to an unavailable tactical destination, skip a mandatory reload or retreat, or turn a teammate's report into a live position. Exercise these cases explicitly in controlled scenarios.
- Record episode outcomes, decisions per second, and the fraction of decisions with more than one allowed action. Break down the available masks by role and scenario before paying for a long run. A policy cannot improve decisions where the rules always force one action.
- Run the original chase-only versus squad comparison as a regression check when shared simulation code changes.

## 2. Build a varied training curriculum

- Keep the two authored objective routes for integration checks and an initial checkpoint.
- Calibrate the seeded combat PlayerBot, which uses the normal player controls and can return fire. Check its navigation, perception, reload, and ability to finish the mission.
- Give the opponent several distinct play styles. Include players who rush objectives, retreat after losing health, play slowly, and actively seek engagements. Vary terminal order, route, reaction time, accuracy, and controlled guard. Preserve legal spawn locations and game rules.
- Build a scenario manifest before tuning. Use disjoint Substation scenarios for training and development, plus a final Substation test set and a Rail Depot transfer set. Different RNG seeds for the same fixed route are repeats. Hold out actual behaviors and route combinations.
- Inspect episode failures. Track opponent stalls and harness errors separately from player defeat and mission timeout. Report exclusions with the reason and corresponding seed, and apply the same criteria to all policies.

## 3. Train and diagnose MaskablePPO

- Start with the pilot reward and observation layout in the [handoff](HANDOFF.md). Keep the feature order, action indices, reward version, simulation step, and scenario manifest with each checkpoint.
- Use the same legality mask for learning, evaluation, and eventual inference. Keep clear-shot, squad-role, and claim checks in Unity.
- Run a small training job and inspect action use, cumulative return, player outcomes, and checkpoint changes. Check for passive waiting, repeated reloads, guards abandoning jobs, and rewards earned primarily through teammates. Compare to both Utility and masked random.
- When learning stalls, identify which observation and action opportunities are missing before changing hyperparameters. Test one reward or observation change at a time. Possible experiments include stricter credit for damage caused by the selected guard, removing damage shaping, and adding recent action or observation history. Never expose the true player position when the guard has no current legal source.
- Train the player separately against Utility guards and keep both independent checkpoints. In a follow-up experiment, warm-start the two policies in a joint training loop and compare both sides against fixed opponents. See the [training guide](TRAINING.md) for the independent jobs.
- Once the curriculum gives the agent meaningful choices, budget up to roughly 500,000 decisions per training run across at least three seeds, with periodic checkpoints. Use development results to select the training budget and checkpoint. Record actual steps per second to budget additional runs.

## 4. Compare Utility AI with the frozen RL policy

- Pair identical scenarios for original Utility, masked random, and RL. Use the same mission, opponent behavior, seed, controlled guard, weapons, coordination settings, and time limit for each pair. Rotate arm order and record a start-state fingerprint.
- Use player extraction rate as the primary mission metric. Report paired differences with uncertainty and break them down by player profile and map. Use player damage, guard survival, terminals completed, and time to outcome as secondary metrics.
- Track coordination and fairness with shared-sighting use, time to react to reports, route or claim conflicts, failed movement, and illegal-action attempts. Test occlusion and expired sighting behavior directly.
- Measure frame time, p95 decision time, CPU usage, and memory allocations in comparable Windows builds. The Editor's Python-bridge throughput is a training measurement.
- Keep Utility as the default unless the model beats masked random, demonstrates an improvement over Utility on matched missions, and passes the fairness and performance checks. Report uncertainty, weak transfer, and any scenarios where Utility performs better.

## 5. Integrate for the game demo

- Export the chosen network and its schema. Try a small deterministic C# inference implementation or a supported Unity inference package. Compare its logits and selected actions against Python for saved observations and masks before applying the model in the game.
- Add an explicit Utility/RL mode switch and a fallback to Utility if the model or schema is missing or incompatible. Preserve the current player control, camera modes, F7 awareness and role display, teammate sightings, patrols, and round resets.
- Demo the policies in the same scenario using god view and the F7 overlay. Show a guard acting on a teammate's last known player location and verify the behavior in a Windows build.

## Suggested ownership

| Owner | ML work | Evidence to hand back |
| --- | --- | --- |
| Tai | Guard observations, legal action mask, and Unity/Python inference parity | Observation schema, occlusion tests, and matching predictions |
| Thien | PPO training, reward experiments, and checkpoint selection | Configs, learning curves, action distributions, and selected checkpoint |
| Ngan | Opponent curriculum, scenario sampling, and transfer evaluation | Scenario manifest, opponent calibration, and held-out runs |
| All | Design the paired comparison, playtest both policies, and measure performance | A single report with results, limitations, and whether to ship the RL mode |
