# ML data v2: design for higher-quality training data

Status: draft for review (2026-11-29). Builds on `Docs/superpowers/specs/2026-11-28-ml-enemy-ai-design.md` and replaces its data-collection part. The evidence behind every change is in `2026-11-29-ml-data-v2-findings.md`.

## Intent

We want trained models for the guard's **action** choice and the squad's **strategy** (play) choice that can beat the Utility AI in the in-game comparison. On the first 300-round dataset the action model could not learn which action is better: the option effect was ~4 hp against ~60 hp of noise. The audit traced this to the data, not the model:
- the label double-counts guard death and ignores damage to the player;
- exploration is skewed (half the actions are never tried);
- one outcome is shared by ~15 overlapping rows;
- an explored action is held 1 s but scored over 3 s;
- every round is Easy;
- the 4× time scale was never validated.

The user's priority is **data quality first**, and volume only once quality is proven.

## Goals
1. A reward that matches what a good guard decision is. Decided by the user on 2026-11-29:
   - **Action reward** per decision window: `damage dealt to the player − 0.5 × damage the guard took − 50 if the guard died`. Death is counted once. All components are logged separately as well.
   - **Strategy reward** per play segment: the same formula summed over the squad, plus a round-outcome term (guards win vs player wins).
2. **Action data from controlled trials** (user's choice, "direction 3"). Repeated, parameterised encounters where the same starting situation is played once per available action, so actions are compared on equal footing (paired design).
3. **Strategy data from natural bot rounds**, with the audit's defects fixed. Plays need a whole-round context, so they can't be staged.
4. **Validity gates before any bulk collection.** The time-scale check and the bot tier sanity check must pass, and a pilot run must show the action effect is measurable.
5. The training pipeline (convert → prepare → search → evaluate → export → parity → in-game comparison) keeps working on the new data.

## Non-goals
- No change to `UtilityScorer`'s scores or to the Utility AI's behaviour outside collection mode.
- No NavMesh, ML-Agents or new packages; Unity 6000.6 only.
- Old v1 data is kept but never mixed with v2. The schemas differ.
- No online or reinforcement learning. This stays offline supervised learning on logged outcomes.

## Anti-goals (this would count as failure even if it runs)
- Trials so artificial that the learned action preferences don't hold in real rounds. Trial starting states must come from situations that occur in real play.
- A paired design where the "same situation" isn't really the same (unseeded randomness, leftover state from the previous trial). That would silently fake the action effect.
- Collecting many hours of data before the pilot proves the signal exists.

## Constraints
- Runs unattended in Unity batch mode on the user's Mac (`-executeMethod`, exits by itself). Only one Unity instance at a time. Long runs are acceptable but heavy, so the user should know the expected wall time before starting.
- Bot rules are unchanged: the player bot uses only the real player controls, never `Health.TakeDamage` directly.
- Data stays under `Artifacts/` (git-ignored). The user commits code themselves.

## Approaches considered
| | Approach | Trade-off | Picked? |
|---|---|---|---|
| 1 | Controlled trials for actions and strategy | Cleanest signal for actions. Plays need a full-round context that trials can't stage. | No |
| 2 | Natural rounds only, with fixes and heavier exploration (40–50%) | Simplest and most realistic. Needs roughly 2–3k rounds (~15–20 h at 4×) to reach a usable signal, and the state confounding stays. | No |
| 3 | **Trials for actions, natural rounds for strategy** | Each level gets the design that suits it. Costs a new trial runner. | **Yes**, by the user |

## Design

### A. Action trials
- **Trial.** One guard engages the player bot from a sampled starting situation.
  - At t0 the guard's action is forced to option *a* and held for the whole window, `H = 3 s`. Commit and window are the same length.
  - Reward components accumulate over exactly that window, then the trial ends.
- **Trial group (pair).** The same starting situation and the same RNG seeds (bot aim, AI noise), replayed once per **available** option at t0. All trials in a group share a `group_id`. The group is the unit for train/test splitting.
- **Starting situations** are sampled from distributions **fitted to the v1 natural data**, so they reflect real play rather than a hand-made grid:
  - guard health, ammo/reserve, contact distance and visibility, cover nearby, teammates present and their count;
  - player bot tier (Pro/Amateur/Casual) and its sampled profile;
  - difficulty (Easy/Medium/Hard, rotating);
  - map position: spawn points chosen from walkable cells the v1 data actually visited.
- **Reset between trials** must restore everything the outcome depends on: positions, health, ammo, AI timers and memory, bot memory, projectiles. The builder chooses in-place reset or a scene reload. A scene reload is slower but safer.
  - A **determinism check** is required: replaying the same (situation, option, seed) twice gives the same reward components within a small tolerance. Otherwise the pairing is invalid.
- **Exploration is uniform** by construction: every available option is tried in every group. Availability flags for all 8 actions are logged per group.
- **Other squad members** (when present) run the normal Utility AI during the trial. Their own decisions are not logged as trials.
- **Output:** `trials.csv`, one row per trial, with these columns:
  - session, group_id, seed, scenario parameters;
  - the full state feature set at t0 (same feature definitions as v1 `actions.csv`, so the in-game encoder still applies);
  - the forced option and the 8 availability flags;
  - reward components (dmg_to_player, dmg_taken, died) and `reward`;
  - `window_complete`.

### B. Strategy rounds (natural)
Same as v1 natural collection, with these fixes:
- **Reward per segment:** the squad sum of (dmg to player − 0.5·dmg taken − 50·deaths), stored with its components.
- **Round-outcome term:** the round's outcome (guards win / player wins / timeout) is logged on every segment. Training target = `reward_per_s + outcome_bonus / round_duration`, with `outcome_bonus = +100` for a guard win, `−100` for a player win and 0 for a timeout. *(Claude's call; the bonus size is tunable and logged separately so it can be recomputed.)*
- **Exploration:** uniform among available plays at **30%** (up from 20%), with propensities logged. *(Claude's call: more coverage per round, still mostly realistic.)*
- **Coverage:** difficulty rotates Easy/Medium/Hard; bot tiers stay balanced.
- One row per segment (already the case).

### C. Validity gates (in order, before bulk collection)
1. **Time-scale check** (`PlayerBotChecks.RunTimeScaleBatch`, up to ~4 h) and **tier sanity check** (`RunTierBatch`, up to ~3 h). Both exist but have never run.
   - If 4× fails, collect at the fastest scale that passes.
2. **Determinism check** for trials (see A).
3. **Pilot:** about 1 h of trials plus ~30 natural rounds. From the pilot:
   - measure the variance of within-group reward differences;
   - compute the number of groups needed to detect a **5-point** difference between two actions (α 0.05, power 0.8);
   - report the projected wall time to the user before the bulk run.
   - If the pilot shows no measurable action effect at all, stop and revisit the design. Don't scale up.

### D. Pipeline changes
- `convert_logs.py`: a v2 schema for `trials.csv` and the extended `strategy.csv`, plus validation that rejects v1/v2 mixing.
- `prepare.py`:
  - **Actions:** GroupKFold by `group_id`, holding out 20% of groups.
  - **Target:** the reward, plus an optional within-group-centred target (reward − group mean). The paired design makes this the natural "advantage".
  - **Strategy:** the new target, still grouped by round.
- Search (TPOT → GridSearchCV on Kaggle/Colab), evaluate, export, parity and the in-game comparison are unchanged in structure.
- Evaluation adds a **pairwise ranking metric** for actions: within held-out groups, how often the model ranks the better of two options higher. This is the metric that matters for argmax, next to RMSE.

## Decisions from the builder check (Claude's calls unless marked)
- **Determinism fallback:**
  - Pass when the reward components of two replays agree within 1 point in ≥ 95% of replays.
  - If that fails, run each (situation, option) **K = 3** times. The trial value is the mean; the group stays paired by situation and seeds. The within-group-centred target uses those means. Report the replicate variance in the pilot.
  - If even averaged replays are unstable (replicate SD larger than the 5-point effect), drop the pairing and treat the trials as uniform-random. Report this before the bulk run.
- **Time scale:**
  - The determinism check runs at every candidate scale.
  - Trials default to 1×. A faster scale is used only if both the time-scale check and the determinism check pass at it.
  - The wall-time projection is made after the gates.
- **Bot placement:**
  - Teleporting the player bot, the guard and teammates and resetting their state is allowed **for trial setup at t0 only**.
  - From t0 on, everything runs through the normal controls and AI. The "never call `Health.TakeDamage` / never bypass `Rifle.TryFire`" rule still holds.
  - Bot awareness of the guard (has contact, memory age) is a sampled starting variable.
- **Situation coverage:**
  - Medium and Hard reuse the Easy situation fit with only the difficulty changed.
  - Rare-availability situations (Reload, TakeCover, FallBack, Support) are **oversampled** so each option is available in at least 10% of groups wherever the game allows it. If Support can't be made available, log why.
  - Sampling weights are logged so the training can reweight.
- **Pilot pass rule:**
  - Proceed to the bulk run only if the groups needed for a 5-point difference (α 0.05, power 0.8) fit within **24 h** of wall time.
  - Otherwise stop and report the numbers to the user.
- **Round outcome:** already logged as `outcome` in `BotRoundCsv`. Strategy rows take it from the same source.
- **Commit timing (user's decision, 2026-11-29: option 1):**
  - In **ML mode**, a guard commits to the action the model picks for the full window `H = 3 s`, so play matches how the trials were scored.
  - The only early exit is the existing immediate interrupt, when the action becomes unavailable or invalid.
  - The Utility AI and Explore modes keep their current commit behaviour.
  - This change is in scope: it touches the ML-mode path of `MLPolicy` / the demo controller's commit handling, and the in-game comparison uses it.
  - Rejected alternatives:
    - shorter 1 s trials (weak signal, which is the v1 problem again);
    - accepting the mismatch (the model is used differently from how it was measured).

## Time budget (user's decision, 2026-11-29): about 3.5 h of machine time in total
This overrides the larger gate and volume figures above where they conflict.

| Step | Budget | What it does |
|---|---|---|
| Quick time-scale check | ~20 min | The same seeds at 1× and 4× on ~10 trial groups. If the reward components match within the determinism tolerance, use 4×; otherwise fall back to 1× and halve the trial volume. The full `RunTimeScaleBatch` (~4 h) and `RunTierBatch` (~3 h) are **not** run. |
| Determinism check | ~10 min | As in the decisions above. |
| Trials, with a built-in pilot | ~2 h at 4×, ~1200 groups | After the first ~20 min, compute the paired-difference variance and the required groups. If there is no measurable action effect, stop and report. Otherwise continue to the 2 h cap. |
| Strategy | ~45 min of new natural rounds (Medium/Hard) | Plus **v1's 4,355 segments re-labelled** with the new reward from their logged components (`dmg_dealt`, `dmg_taken`, `deaths`) and round `outcome`. This uses no machine time. |

Accepted costs:
- About 1200 groups resolves action differences of roughly **8 points**, not 5.
- Bot tiers are not proven distinct.
- Strategy data stays mostly Easy.
- More trials can be appended later in the same schema.

## Fixed-step simulation (Claude's call while planning, 2026-11-29)
All gameplay logic runs in `Update` with `Time.deltaTime`. There is no `FixedUpdate` anywhere, so behaviour depends on frame length, and v1's 4× collection clamped `maximumDeltaTime` to 0.1.

Trials and the strategy top-up instead run with **`Time.captureDeltaTime = 0.02`** and `timeScale = 1`. The world advances exactly 20 ms per frame, as fast as the CPU allows. This brings three things:
- every frame has the same dt, a precondition for determinism;
- no time-scale distortion, since it equals 1× play at 50 fps;
- speed, because batch mode doesn't render.

The "quick time-scale check" becomes a **step-resolution check**: the same seeds at dt 0.02 and 0.01 on ~10 groups must agree within the determinism tolerance in ≥ 80% of trials. If they don't, use 0.01.

`UnityEngine.Random.InitState(seed)` is called at every trial setup, because perception error and the cover/hunt pick draw from it. The scene is reloaded for every trial (`GameSession.Restart`), which resets `Time.time`, every private AI timer, perception memory and weapon state.

## Left to the builder
- Trial-runner architecture, and in-place reset vs scene reload, as long as the determinism check passes.
- How starting-situation distributions are fitted from v1 data, provided they are logged and reproducible.
- Batch entry points and argument names, following the existing `CollectBatch` style.
- How many trials run per hour, within the pilot-then-bulk structure.
