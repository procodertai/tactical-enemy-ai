# ML Enemy AI (SquadTacticsDemo) — Design

Date: 2026-11-28 · Owner: Thien · Status: draft for approval

## Intent

Replace the hand-tuned Utility AI in `SquadTacticsDemo` with learned models that make **better** decisions than it, at two levels:

1. **Strategy model** — the squad picks a `SquadPlay` (Freestyle, PinAndFlank, BoundingAdvance, CoveredRetreat, SplitSearch, Contain).
2. **Action model** — each guard picks an `EnemyAction`. It uses the strategy and role from level 1 as features.

"Better" means a higher **health swing**: damage the guards deal to the player minus damage they take, with a heavy penalty when a guard dies. The user chose this target because it is the easiest result to demo: anyone can read "who lost less health" off a scoreboard.

Second goal: find out **which algorithm fits this problem best**. The user expects tree models (DecisionTree, RandomForest, XGBoost, LightGBM) to fit, and wants an unrestricted TPOT run to check that guess.

## Goals

- Build a **human-like player bot** with three skill tiers (pro, amateur, casual). It plays `SquadTacticsDemo` through the real player controls. All training data comes from bot play. The user does not play for data, and no teammate data is collected. Every value is read from the running game. Nothing is pre-filled or invented.
- Game writes CSV. A Python script converts it to Parquet.
- Train both models on outcome labels. Compare algorithms with the search flow below (approach C).
- Run the chosen tree models inside Unity in hand-written C#: export trees to JSON, evaluate in C#. No packages.
- Demo: Utility AI vs ML on the same `ScriptedIntruder` scenarios, with a scoreboard of damage dealt, damage taken, swing and guard deaths.

## Non-goals

- The main maps (Substation, RailDepot) keep the current Utility AI. Strategy does not exist there (the squad only assigns Attacker/Flanker/Support roles).
- No porting of `SquadTactician` into the main maps.
- No imitation learning ("copy what Utility AI chose"). It is rejected because its ceiling is the Utility AI itself.
- No NavMesh, ML-Agents, Barracuda/Sentis, ONNX or any Unity package (project rule).
- This deviates from `milestone-2-plan.md` (learned cover selection). That plan file is not edited here.

## Anti-goals (would be a failure even if it "works")

- Any feature or label value that is hard-coded, defaulted to fake values, or synthesized. Missing values stay missing (NaN/empty), never 0-filled at log time.
- Features that leak the future: the hidden player position, later damage, or arrival results put into decision-time columns.
- An offline score that looks great but the in-game ML squad does not beat Utility AI on the scoreboard. The in-game comparison is the real test, and it is reported honestly even if ML loses.
- Train/test split by random rows. Rows from the same session must stay together.

## How the game decides today (facts the builder needs)

- `SquadTactician.Think()` runs every 0.25 s (0.15 s Hard, 0.35 s Easy). It builds a `SquadSnapshot`, then `SquadTactics.Evaluate` (availability + fixed scores), then `SquadTactics.Select` (min hold + switch margin, CoveredRetreat interrupts). After that, `SquadTactics.Assign` gives each member a `TacticRole` and destination.
- `UtilityEnemyController.UpdateDemo` (in `UtilityEnemyController.Demo.cs`) runs **every frame**. It scores four options:
  - the role's move action (FallBack / TakeCover / Flank / Investigate),
  - Reload,
  - Fire,
  - Hold (fallback).

  It then calls `UtilityScorer.Select` with zero hold.
- The scene starts in manual control. The player has a rifle and is not invulnerable. `V` toggles manual/scripted. In scripted mode the player is invulnerable, but `Health.Damaged` still fires. `ScriptedIntruder` never takes a guard below 15% health, so guards do not die in scripted runs.
- Pause sets `Time.timeScale = 0`. The demo also has `P` (freeze) and `L` (slow).
- Used demo keys: V N O M 0–4 Tab X H B U J P L, plus F2–F7 globally. Pick an unused key for the AI toggle.

## Approaches considered (search flow)

- **A.** TPOT free run, then GridSearchCV widened around the winning pipeline only. Fastest, but loses the per-algorithm comparison.
- **B.** GridSearchCV on all 4 tree algorithms, plus an independent TPOT run. Fairest comparison, roughly 2× the cost.
- **C (chosen).** TPOT free run first. Build the comparison table from TPOT's log of every pipeline it evaluated, using the best score per algorithm family. Then run GridSearchCV with a wider range on at most two things:
  1. TPOT's winning pipeline;
  2. the best tree model among the 4 in TPOT's log.

  If the winner already is (or contains) that tree model, run one grid search only.

  Why C: close to A's speed while keeping a comparison table. The trade-off is that per-family scores from TPOT are less thorough than B's.

Done once per model, so twice in total (strategy, action).

## Decisions made with the user

- **Scope:** both models live in `SquadTacticsDemo` (option a). The action model chooses among the 4 demo options.
- **Model structure:** two stacked models, not a joint strategy×action label (48 mostly-impossible classes, mixed squad/guard granularity).
- **Label:** outcome-based, not the chosen action.
  - Action model: health swing within **3 s** after the decision.
  - Strategy model: squad total health swing from play start until the play changes.
- **Exploration:** during data collection about **20%** of decisions take a random **available** option. A column marks them. Without this there is no data on "what if it chose differently".
- **Data:** CSV from the game, Parquet via Python. Feature types per the draft table below.
- **Search:** approach C. TPOT runs **unrestricted**: any estimator, preprocessing or stacking. Report both the best overall pipeline and the best single-estimator pipeline.
- **Deployment:** only tree models go in game, via JSON + C#. If TPOT's overall winner is not exportable (e.g. KNN), it is reported as the upper bound. The results state how far the in-game model is from it.
- **Compute:** Google Colab.
  - GPU priority: **G4**; if none within 20 min, **A100**; then **L4**.
  - Separate CPU notebook for CPU-only work (TPOT, DecisionTree, RandomForest, sklearn grid search) and GPU notebook for XGBoost/LightGBM grids.
  - Budget is meant to be large ("use the compute units").
- **Who runs it:** Claude orchestrates. Sonnet 5.5 subagents write the scripts and notebooks, drive Colab through the browser (Playwright; the user logs in to Google once) and wait for GPUs. The user commits and pushes; agents only change files.

## Sub-project order

1. Player bot (below). It must work before any data exists.
2. Data logging and Parquet.
3. Colab search (TPOT, then GridSearchCV).
4. C# export, the in-game ML mode, and the demo.

Each sub-project gets its own plan, executed in this order.

## Player bot

The user chose a new bot over hand play and over `ScriptedIntruder`, because they are not an expert player. `ScriptedIntruder` is also unsuitable: it deals damage directly, is invulnerable, and never takes a guard below 15%.

- **Drives the real player.** It uses `PlayerController.ApplyControls(move, pointer, sprint, jump, interact, dt)`, `Rifle.TryFire()` and `Rifle.TryReload()`. Look (yaw/pitch) and aim-down-sights are read straight from `Input` today, so add a small seam: e.g. `PlayerController.BotLook(yawDelta, pitchDelta)` and a `Rifle` aim override. Human input is ignored while the bot is active.
- **Normal rules apply.** The player is not invulnerable, guards can die, and damage, recoil and reload are the same as for a human.
- **Sees only what a human could.** A guard is known only if it is inside the camera frustum and an unobstructed raycast reaches it. Otherwise the bot uses only memory of where it last saw or heard guards, which decays. No wallhacks.
- **Goal per round** (user chose the mix): each round samples one goal.
  - **Objective:** activate both terminals, then the exit gate, and fight when engaged.
  - **Hunt:** seek and fight guards.

  The default split is 50/50 (my call). Logged as `bot_goal`.
- **Movement:** A* on the existing `GridManager` grid (the project's own pathfinder) to reach goals and cover.
- **Skill tiers** differ only by parameters. Each round samples values around the tier's mean (my call: normal distribution, clipped), so no two rounds are identical. The tier mix defaults to equal thirds (my call). Logged as `bot_skill` plus the sampled values.

| Parameter | Grounding | Pro → Casual direction |
|---|---|---|
| Reaction / decision time to a newly seen guard | Sheffield CS study: semi-pro/pro decide ~89 ms faster than novices ([EurekAlert](https://www.eurekalert.org/news-releases/1150255)); Quake bot study: decision time and aim skill drive human-likeness ([AAAI](https://aaai.org/?p=64983)) | fast → slow (exact means are the builder's, starting near typical human visual RT of ~250 ms and offset by tier) |
| Aim error and overshoot | Aim motion: accelerate toward target, decelerate, fire near stop ([Frontiers 2022](https://www.frontiersin.org/journals/human-neuroscience/articles/10.3389/fnhum.2022.979293/full)) | small error, little overshoot → large error, overshoot and correction |
| Re-peek speed (shooting a guard that ducks out from cover) | Experienced players' edge is speed, not accuracy ([PsyPost](https://www.psypost.org/experienced-fps-gamers-show-faster-more-efficient-eye-movements-during-aiming-tasks-study-finds/)) | fast → slow |
| Fire discipline | No source found; my call | taps/bursts and reloads behind cover → sprays and reloads in the open |
| Cover use and peeking | No source found; my call | uses cover, peeks → stands in the open |
| Aggression | AAAI Quake study lists it as a parameter | sampled per round in all tiers |

No study found compares cover/movement habits by skill level. Those rows are design guesses and the docs say so.

- **Unattended running:** a "Data collection" mode in `SquadTacticsDemo`.
  - Rounds auto-restart.
  - Each round records a `seed` that drives spawn jitter, bot goal, tier and parameters.
  - Guard AI mode is Explore.
  - `Time.timeScale` may go up to 4× for speed (my call), with a check before mass collection: per-tier hit rate and mean swing at 1× vs 4× over 20 rounds must match within noise. Otherwise collect at 1×.
- **Bot sanity check** (editor menu, before collection): per-tier stats over N rounds, such as reaction time, hit rate, rounds won and time alive. These must be ordered pro > amateur > casual, or the tiers are not real.

## Data logging

New component(s) in `Assets/TacticalGame/Scripts/` (e.g. `MLDataLogger`). It is attached by `SquadDemoDirector` and on by default in the demo scene, behind a toggle.

- **Where:** `Artifacts/ml-logs/<session>/actions.csv` and `strategy.csv` in the editor (ignored folder). `Application.persistentDataPath` in builds.
- **When:** log only while `GameSession.State == Playing` (pause freezes everything). Windows are measured in game time (`Time.time`), so pause is excluded.
- **IDs:** `session_id` (start timestamp + GUID, one per Play-mode run) and `round_id` (unique per round, together with its `seed`). Rounds are independent episodes, so grouping for CV and the held-out split uses `round_id`.
- **Context columns** (filters, not features): `player_control` (bot/manual/scripted), `bot_skill`, `bot_goal`, the bot's sampled parameters, `player_invulnerable`, `time_scale`, `difficulty`, `ai_mode` (UtilityAI / ML / Explore). Training uses only bot rows. Train with and without `bot_skill` as a feature; the model must not need it in game, so the final model excludes it unless it is shown to be harmless.

### Action rows (one per guard decision)

`UpdateDemo` scores every frame. Sample a decision row on a fixed **0.2 s** tick per guard.

Exploration: on 20% of ticks pick a random available option and **commit to it for 1.0 s**, so it has an effect. (Shortcut: the commit length is a builder default; tune it if it is too short to change outcomes.)

| Column | Type | Source |
|---|---|---|
| guard_id | nominal (ID only, not trained on) | `Id` |
| difficulty | ordinal Easy<Medium<Hard | `DemoDifficulty` |
| current_play | nominal (6) | tactician `CurrentPlay` |
| role | nominal (`TacticRole`, 11) | `Role` |
| health01 | numerical | `Health01` |
| ammo, magazine_size, reserve | numerical (counts) | `EnemyWeapon` |
| is_reloading | binary | `weapon.IsReloading` |
| sees_player, has_clear_shot | binary | `ReadDemoObservation`, `DemoHasClearShot` |
| has_contact | binary | `demoContact.HasValue` |
| contact_distance | numerical (empty if no contact) | flat distance to contact point |
| contact_age_s | numerical (empty if none) | now − `ContactTime` |
| heard_noise | binary | tactician `HeardContact` |
| planned_movement, arrived, blocked, cover_required, covered_by_partner, in_shelter, can_move | binary | locals in `UpdateDemo` |
| own_signal, partner_signal | nominal (`SquadSignal`, 7) | `Signal`, `DemoCoverPartner.Signal` |
| alive_teammates, teammates_seeing | numerical (counts) | snapshot |
| prev_action | nominal (8) | `CurrentAction` before decision |
| held_s | numerical | time in current action |
| avail_move, avail_reload, avail_fire | binary | `ActionScore.Available` (Hold is always available) |
| utility_choice | nominal (8) | what Utility AI picked (kept for analysis) |
| chosen_action | nominal (8) — **model input** | the action actually taken |
| explored | binary | random pick or not |
| dmg_dealt_3s, dmg_taken_3s, died_3s | numerical / binary — **outcome** | `Health.Damaged` / `Died` events in the window |
| label_swing | numerical — **target** | `dmg_dealt − dmg_taken − died × guard max health` |

Damage credit: player `Health.Damaged` caused by this guard's `EnemyWeapon` shot counts as dealt. Damage on this guard's `Health` counts as taken. Rows whose 3 s window is cut off (round end, scene exit) keep the partial window and are flagged `window_complete = false`.

### Strategy rows (one per play segment)

A segment starts when `Select` changes the play, and ends at the next change or at round end. Exploration: 20% of play changes pick a random **available** play, held at least `MinHold`.

Features are taken at segment start:
- availability of each of the 6 plays (binary);
- `prev_play` (nominal);
- `knows_target`, `heard_noise` (binary);
- `contact_age_s` (numerical);
- alive count, min/mean health, total ammo, count seeing player, count with clear shot, count can-cover, count needs-cover (numerical);
- `difficulty` (ordinal).

Raw positions are excluded (map overfit; my call).

Then: `utility_choice`, `chosen_play`, `explored`, `duration_s`, squad `dmg_dealt`, `dmg_taken`, `deaths`. Target: `label_swing_per_s = swing / duration_s`. Swing per second is used because segment lengths vary (my call; also keep raw swing).

### Parquet conversion

`ML/convert_logs.py`:
- reads all session CSVs;
- validates the schema (column set, types, no out-of-range values, every row has a session);
- writes `actions.parquet` and `strategy.parquet`;
- prints row counts, explored share, and label distribution.

It refuses to write if validation fails.

## Training and search

All Python lives under `ML/` (notebooks + scripts, committed). Data goes to Google Drive for Colab, never committed.

- **Problem shape:** regression on the label, with the candidate action/play one-hot as an input.
  - In game the model scores each available option and picks the max.
  - Ties go to the Utility AI's choice.
  - Hard `Rule` cases stay rules: empty-mag reload, Shelter/Retreater move.
- **Split:** hold out ~20% of **rounds** as the final test, untouched until the end. `GroupKFold` by `round_id` for all CV. Same splits for TPOT and GridSearchCV.
- **Offline metric:** CV RMSE on `label_swing` (primary) and MAE. Also an off-policy check on explored rows: mean realized swing when the model's top choice equals the action taken, vs the same for Utility AI's choice.
- **TPOT:** unrestricted regressor with a large time budget. Save every evaluated pipeline with its score (for the family table), plus the best overall and the best single-estimator pipeline.
- **GridSearchCV (wider ranges):** on TPOT's winner and the top tree family. Ranges are wide on high-impact hyperparameters and coarse on the rest.
  - Before launching, print the total fit count. With cv=5, 1M combinations is 5M fits, so the grid must be sized to the budget.
  - Split the grid into chunks and checkpoint results to Drive after each chunk, so a Colab disconnect only loses one chunk.
- **Notebooks:**
  - `ML/notebooks/cpu_search.ipynb`: TPOT, DecisionTree and RandomForest grids.
  - `ML/notebooks/gpu_search.ipynb`: XGBoost (`device="cuda"`) and LightGBM grids. LightGBM GPU needs a GPU-enabled build; if that fails on Colab, run LightGBM on CPU and say so.
  - Each notebook prints the GPU it got and pins library versions in its first cell.
- **Outputs:**
  - a results table (algorithm family × {TPOT best, GridSearch best}, CV score, test score);
  - the exported winner model JSON;
  - a short report in `Docs/ML_AI.md`.

## In-game deployment

- `ML/export_trees.py` writes one JSON per model to `Assets/TacticalGame/Resources/ML/` (or a `TextAsset` reference). The JSON holds feature order, encoding maps (categories → one-hot index), and the trees as flat arrays: feature, threshold, left, right, value; base score / learning rate for boosted models.
- The C# evaluator is a pure static class (scene-free, like `UtilityScorer`). It targets Unity 6000.6 only (2021.3 dropped 2026-11-28). Use flat arrays, because `JsonUtility` cannot nest arrays.
- **Parity check:** an editor menu item evaluates ~1,000 exported test rows in C# and compares with the Python predictions (tolerance 1e-4). It logs PASS/FAIL like `UtilityAiDemo` checks.
- **AI mode toggle** in the demo (unused key): Utility AI / ML / Explore (data collection).
  - ML replaces only the *scores*. Availability gates and `Assign` (roles and destinations) are unchanged.
  - ML still respects pause and overview (`CanControl`).

## Demo / evaluation

- Run each `ScriptedIntruder` scenario (Exposed, Hide, Ambush) N times per AI mode. The same scenario is used for both modes; the seed is recorded.
- Show the on-screen scoreboard: damage dealt to intruder, damage taken, swing, guard deaths. Write a results CSV to `Artifacts/`.
- Scripted mode makes the intruder invulnerable. Damage still counts via `Health.Damaged`, so the scoreboard works.

## Docs to update

- New `Docs/ML_AI.md`: data columns, label, how to collect, how to train, results.
- `Docs/RUNNING.md`: new key and collection steps.
- `Docs/VERIFICATION.md`: what was actually run, in which editor.
- `CLAUDE.md`: add the ML section.

## Calls made after the builder check (Claude's, correctable)

- **Propensity:** log a `propensity` column on every row: the probability the taken option had under the logging policy (e.g. 0.8 + 0.2/k for the Utility AI choice, 0.2/k for others, where k = number of available options). Compare plain regression vs inverse-propensity-weighted regression in CV and keep the better one. A separate model per action is not needed; the action one-hot stays.
- **Overlapping 3 s windows** on a 0.2 s tick are accepted. `GroupKFold` by round already keeps correlated rows on the same side of every split, so CV is not inflated by overlap.
- **Explore mode** is only selectable in `SquadTacticsDemo`, via the AI-mode toggle. Guards visibly acting a bit randomly there is expected.
- **Minimum data before training:** at least 300 rounds and 2,000 strategy rows. Hold out 20% of rounds as the final test. Bots make volume cheap, so collect more if the learning curve is still rising.
- **Both models ship.** Strategy falls back to Utility AI only if the ML strategy loses to it on the held-out test. That is reported as a result, not hidden.
- **Compute budget: 97.05 Colab compute units.** Workers read the live CU/hour rate shown in Colab when they connect; the rates are not verified here. The split (my call):
  - ~10 CU reserve, never spent automatically;
  - ~25 CU TPOT (strategy + action);
  - ~55 CU GridSearchCV refinements;
  - ~7 CU smoke runs and retries.

  Before each launch, the worker estimates CU = rate × expected hours from a timed 1% sample of the grid, and stops if the estimate exceeds that bucket.
- **Demo success:** N = 10 runs per scenario per AI mode. Report the mean swing with a bootstrap 95% CI. "ML better" means the CI of (ML − Utility AI) is above 0. A negative or inconclusive result is reported as-is and still counts as done.
- **Export:** plain tree models only. Port only column selection and one-hot encoding to C#. Trees need no scaling, so a scaler in a TPOT pipeline is dropped at export. Any other preprocessing means that pipeline is not exported and is reported as the upper bound.
- **Colab fallback:** if browser automation breaks (login, captcha), the agent prepares the notebook and data on Drive, and the user clicks Run. If no GPU at all is available, run XGBoost and LightGBM on CPU and record that.

## Left to the builder

- Exact grid ranges and TPOT settings, within the budget rule above.
- Logger class layout, CSV writing details, JSON schema details.
- Toggle key choice (unused key).
- The scoreboard's look (follow `SquadTacticsOverlay` style).
- Library versions (pin them).

## Open risks

- **Bot realism:** the models learn to beat these bots, not real people. If the bots are unlike humans, the gains may not carry over to a human player. The bot sanity check and the cited parameters reduce this risk but do not remove it.
- **Strategy data volume:** one row per play segment. Mitigated by unattended bot collection, at the cost of local machine hours.
- **Colab:** "G4" availability on Colab is not verified. Browser-driving Colab is fragile (login, captchas, idle disconnects).
- **Label noise:** 3 s outcomes are noisy. The demo may need many runs to show a real difference.
