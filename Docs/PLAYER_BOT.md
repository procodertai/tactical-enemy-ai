# Player bot

## What it is and why

The player bot is a human-like player that plays `SquadTacticsDemo` through the real player controls. It exists to generate training data for the ML enemy AI without anyone playing for hours. It replaces hand play and `ScriptedIntruder`: the scripted intruder deals damage directly, is invulnerable and never takes a guard below 15% health, so its data would not look like a real opponent.

The bot follows the same rules as a human:

- It drives `PlayerController.ApplyControls`, `Rifle.TryFire` and `Rifle.TryReload`. It never calls `Health.TakeDamage`. The player is not invulnerable and can die.
- It sees only what a human could. A guard is known when it is inside the player camera's view and a line from the camera reaches it, or from where the last hit came from. Otherwise the bot uses a decaying memory of the last sighting.
- It moves with the project's own A* pathfinder.
- Each round samples one goal: **Objective** (both terminals, then the exit, fighting when engaged) or **Hunt** (seek and fight guards). The split is 50/50.
- Each round samples a skill tier (equal thirds) and then draws every parameter from a clipped normal distribution around the tier's mean, so no two rounds are identical. One seed per round drives tier, goal, parameters and spawn jitter, so a round can be replayed.

## Skill tiers

Mean values (`BotProfiles.Mean`). Aggression is drawn per round in all tiers (0.2 to 0.9).

| Parameter | Pro | Amateur | Casual |
| --- | ---: | ---: | ---: |
| Reaction to a newly seen guard (s) | 0.20 | 0.27 | 0.35 |
| Aim error (deg) | 0.6 | 1.5 | 3.0 |
| Overshoot | 0.05 | 0.15 | 0.30 |
| Turn speed (deg/s) | 600 | 400 | 250 |
| Burst shots | 3 | 5 | 10 |
| Burst pause (s) | 0.25 | 0.35 | 0.15 |
| Tactical reload below (fraction of magazine) | 0.5 | 0.35 | 0 |
| Cover chance | 0.9 | 0.6 | 0.2 |
| Peek time (s) | 0.6 | 1.0 | 1.6 |
| Memory (s) | 6 | 4 | 2.5 |

## Sources and what has none

| Parameter | Source |
| --- | --- |
| Reaction | [EurekAlert, Sheffield CS](https://www.eurekalert.org/news-releases/1150255): semi-pro and pro players decide about 89 ms faster than novices. The absolute means start near a typical visual reaction of 250 ms and are offset by tier; those offsets are the builder's choice. |
| Decision time, aim skill, aggression | [AAAI Quake bots](https://aaai.org/?p=64983): decision time and aim skill drive how human a bot feels, and aggression is a parameter. |
| Aim motion (overshoot, deceleration, fire near stop) | [Frontiers 2022](https://www.frontiersin.org/journals/human-neuroscience/articles/10.3389/fnhum.2022.979293/full) |
| Re-peek speed | [PsyPost](https://www.psypost.org/experienced-fps-gamers-show-faster-more-efficient-eye-movements-during-aiming-tasks-study-finds/): experienced players' edge is speed, not accuracy. |

**Cover use, peeking and fire-discipline values (burst, pause, reload threshold, cover chance, peek time) have no source. They are design guesses.** No study found compares cover or movement habits by skill level. The tier sanity check below tests only that the tiers behave differently in the expected order, not that they match real players.

## Use

Keys in `SquadTacticsDemo`:

- **K** toggles the bot on and off. Switching it off hands control back to you cleanly.
- **Shift+K** starts or stops unattended collection. It starts immediately and restarts the round after each one, at the plan's time scale. The game keeps running when the editor loses focus.

Menus under **Tactical Game → Player Bot** (stop Play mode first, scenes are saved first):

| Menu | What it does | Output |
| --- | --- | --- |
| Check bot logic | Pure checks of profiles, aim and brain rules. | Console |
| Run bot smoke check | 120 game seconds of one Pro bot at 4x; it must move, shoot and not get stuck. | `Artifacts/bot-checks/smoke.txt` |
| Run round runner check | Three rounds plus a seed-100 replay; also checks time scale, focus-loss resume and toggling the bot off. | `Artifacts/bot-checks/rounds.txt` |
| Run tier sanity check | 20 rounds per tier at 4x, goal alternating Objective/Hunt by round. | `Artifacts/bot-checks/tiers.txt` |
| Run time-scale check | The same 20 seeds at 1x and 4x. | `Artifacts/bot-checks/timescale.txt` |

The tier and time-scale checks are long (the tier check has up to 3 hours of wall time, the time-scale check up to 4 hours). Each writes its own CSV in `Artifacts/bot-checks/` and deletes it first, so earlier collection rows never mix into the statistics.

### Tier sanity check

Tier means must be ordered Pro > Amateur > Casual for hit rate (`hits / shots`) and for `damage_dealt - damage_taken`, and Pro < Amateur < Casual for `mean_first_shot_delay_s`. Rounds with no shots are left out of the hit rate, and rounds with no engagement are left out of the delay mean. A tier with no usable rows for a metric fails; it is never counted as 0. Win rate and mean duration are listed in the table but not asserted.

### Time-scale check

For each tier, hit rate and mean `damage_dealt - damage_taken` at 1x and 4x must agree: PASS if `|mean1 - mean4| <= 2 * SE`, with `SE = sqrt(var1/n1 + var4/n4)` from the sample variances. If any comparison fails, collect at 1x.

## Collected rounds

Collection appends one row per round to `Artifacts/bot-rounds/rounds.csv` (`Application.persistentDataPath/bot-rounds/rounds.csv` in a build). Columns, in order (the 28th column, `difficulty`, was added for ML logging; older rows lack it):

`session_id, round_id, seed, time_scale, bot_skill, bot_goal, reaction_s, aim_error_deg, overshoot, turn_speed_deg, burst_shots, burst_pause_s, reload_below, cover_chance, peek_s, aggression, memory_s, outcome, duration_s, shots, hits, damage_dealt, damage_taken, guards_killed, terminals_done, engagements, mean_first_shot_delay_s`

`session_id` (UTC timestamp plus 8 hex chars) is new per collection run, so `(session_id, round_id)` is unique and Shift+K uses a fresh random base seed each run; group cross-validation folds by it. A file whose header differs from the current one is renamed to `rounds.old-<timestamp>.csv` instead of being appended to. While collecting, `Time.maximumDeltaTime` is held at 0.1 s so the world and the bot clamp dt identically (restored on stop).

`outcome` is Won, Lost or Timeout. `mean_first_shot_delay_s` is empty when the round had no engagement: no engagement means no measurement, not 0.
