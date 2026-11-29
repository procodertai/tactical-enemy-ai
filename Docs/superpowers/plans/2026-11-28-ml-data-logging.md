# ML Data Logging Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** While guards play `SquadTacticsDemo` (against the player bot), write one CSV row per guard decision tick and one per squad play segment, with real in-game features, an exploration policy with logged propensity, and outcome labels; then convert the CSVs to validated Parquet.

**Architecture:** Small hooks in existing code expose what the decision code already computes (`EnemyWeapon.DamageDealt`, `UtilityEnemyController.LastDemoDecision` + an exploration override, `SquadTactician.PlayDecided` + play exploration). Pure, scene-free helpers in `Scripts/MLData/` do exploration picks, propensity, labels and CSV formatting. One `MLDataLogger` MonoBehaviour (attached by `SquadDemoDirector`) ticks guards every 0.2 s of game time, holds rows until their 3 s window closes, tracks play segments and writes `Artifacts/ml-logs/<session>/actions.csv` and `strategy.csv`. `ML/convert_logs.py` validates and writes Parquet.

**Tech Stack:** Unity 6000.6 C# (no packages), Python 3.12 via `uv` with pinned pandas/pyarrow/pytest.

**Spec:** `Docs/superpowers/specs/2026-11-28-ml-enemy-ai-design.md` (sections "Data logging", "Calls made after the builder check").

## Global Constraints

- Unity 6000.6 only; no `#if` version guards in new code. No packages, no NavMesh/ML-Agents.
- Every logged value is read from the running game. Missing values are written as an empty cell, never 0-filled. No future leakage in decision-time columns (no hidden player position, no later damage).
- Log only while `GameSession.Instance.State == RoundState.Playing`. All windows and timers use game time (`Time.time` / `Time.deltaTime`), so pause and freeze are excluded.
- Action tick: every **0.2 s** of game time per alive guard. Outcome window: **3 s**. Exploration rate: **0.2**. Exploration commit: **1.0 s**.
- Propensity: Utility AI choice `0.8 + 0.2/k`, any other available option `0.2/k` (k = number of available options); `1` in UtilityAI mode and on forced rows.
- `label_swing = dmg_dealt − dmg_taken − died × guard max health`. Strategy: also `label_swing_per_s = label_swing / duration_s`.
- Hard rules are never overridden by exploration: `weapon.IsReloading`, and any available `ActionPriority.Rule` option (empty-mag reload, Shelter/Retreater move). Such rows have `forced = 1`.
- CSV: invariant culture, `,` separator, `\n` line ends, header first line, binary as `1`/`0`, no quoting (values never contain commas).
- Editor output under `<project>/Artifacts/`; builds use `Application.persistentDataPath`.
- Agents never commit or push; they only change files. Never run "Rebuild starter scenes".
- Compile check: `bash Tools/check-unity-compilation.sh` must print `PASS`. Unity itself cannot be launched by agents (the user has the project open); Unity menu checks are user hand-offs.

## Review Focus

1. Scene reload or round end in the middle of a 3 s window (bot `Restart`, Won/Lost): pending rows are written once with `window_complete = 0`, the files are flushed and closed, and nothing throws in `OnDestroy`. — Task 3 smoke check asserts every row count matches ticks and no row is duplicated.
2. Pause/freeze (`P`, Esc) mid-window: no rows are produced while paused, and the window does not end early. — Task 3: ticks and windows advance only on `Time.time`, `Paused` is not a round end, and the report quotes the gating lines. (The smoke check cannot pause: `BotRoundDriver` resumes a paused round on purpose.)
3. An explored action becomes unavailable during its 1 s commit (Fire after sight is lost): the override is dropped that same frame and Utility AI's choice runs. — Task 2 logic, Task 1 check `ExploreOverrideDropsWhenUnavailable` (pure helper `MLExplore.KeepOverride`).
4. Non-English OS locale (comma decimal separator): numbers still use `.`. — Task 1 check formats `1.5f` under `de-DE` current culture.
5. An existing CSV with an older header: it is renamed to `<name>.old-<yyyyMMddHHmmss>.csv`, never appended to. — Task 3 logger, Task 4 smoke check pre-creates a bad-header file.

---

### Task 1: Pure helpers and logic check

**Files:**
- Create: `Assets/TacticalGame/Scripts/MLData/MLExplore.cs`, `Assets/TacticalGame/Scripts/MLData/MLCsv.cs`
- Create: `Assets/TacticalGame/Editor/MLDataChecks.cs` (menu `Tactical Game/ML Data/Check logging logic` + batch entry `CheckLogicBatch`)

**Interfaces:**
- Produces (namespace `TacticalGame`, no `UnityEngine` dependency in these two files):
  - `public struct MLPick { public int Index; public bool Explored; public float Propensity; }`
  - `public static class MLExplore`
    - `public const float Rate = 0.2f, CommitSeconds = 1f, TickSeconds = 0.2f, WindowSeconds = 3f;`
    - `public static MLPick Choose(bool[] available, int utilityIndex, System.Random rng, float rate)` — `rate <= 0` → `{utilityIndex, false, 1}`. Otherwise one `rng.NextDouble() < rate` roll; if exploring, uniform over available indices (second `rng.Next(k)`), `Explored = true`. Propensity of the returned index per Global Constraints (index == utility → `(1-rate) + rate/k`, else `rate/k`). Throws `ArgumentException` if `available[utilityIndex]` is false.
    - `public static bool KeepOverride(bool forced, float now, float until, bool overrideAvailable)` → `!forced && now < until && overrideAvailable`.
    - `public static float Swing(float dealt, float taken, bool died, float maxHealth)`.
  - `public static class MLCsv`
    - `public static readonly string[] ContextColumns, ActionColumns, StrategyColumns;` (exact lists below; `ActionColumns`/`StrategyColumns` start with all of `ContextColumns`).
    - `public static string Header(string[] columns)`; `public static string Row(string[] columns, string[] cells)` — throws `ArgumentException` if `cells.Length != columns.Length` or any cell contains `,` `\n` `\r`.
    - `public static string F(float? v)` (null or NaN → `""`, else `v.Value.ToString("0.######", CultureInfo.InvariantCulture)`), `F(float v)`, `B(bool v)` → `"1"/"0"`, `B(bool? v)` (null → `""`), `I(int v)`, `S(string v)` (null → `""`).

`ContextColumns` (in order):
`session_id, round_id, seed, t_s, player_control, player_invulnerable, time_scale, difficulty, ai_mode, bot_skill, bot_goal, reaction_s, aim_error_deg, overshoot, turn_speed_deg, burst_shots, burst_pause_s, reload_below, cover_chance, peek_s, aggression, memory_s`

`ActionColumns` = Context +
`guard_id, current_play, role, move_action, health01, ammo, magazine_size, reserve, is_reloading, sees_player, has_clear_shot, has_contact, contact_distance, contact_age_s, heard_noise, planned_movement, arrived, blocked, cover_required, covered_by_partner, in_shelter, can_move, own_signal, partner_signal, alive_teammates, teammates_seeing, prev_action, held_s, avail_move, avail_reload, avail_fire, utility_choice, forced, chosen_action, explored, propensity, commit_age_s, dmg_dealt_3s, dmg_taken_3s, died_3s, window_complete, label_swing`

`StrategyColumns` = Context +
`segment_index, prev_play, avail_freestyle, avail_pin_and_flank, avail_bounding_advance, avail_covered_retreat, avail_split_search, avail_contain, knows_target, heard_noise, contact_age_s, alive_count, min_health, mean_health, total_ammo, count_seeing, count_clear_shot, count_can_cover, count_needs_cover, utility_choice, chosen_play, explored, propensity, duration_s, dmg_dealt, dmg_taken, deaths, end_reason, label_swing, label_swing_per_s`

- [ ] **Step 1: Write `MLDataChecks.CheckLogic()`** following `PlayerBotChecks.CheckLogic` (per-area `PASS ml-explore` / `PASS ml-csv` lines, `ML-LOGIC-BEGIN`/`END` markers, `FAIL <reason>` + non-zero exit in batch). Cases:
  - `Choose` with rate 0 → utility index, not explored, propensity 1.
  - `Choose` with `available = {T,T,F,T}`, utility 0, `new System.Random(7)`, rate .2, 100,000 calls: explored share in [0.19, 0.21]; never returns index 2; each returned propensity equals `0.8+0.2/3` for index 0 and `0.2/3` otherwise (1e-6).
  - Propensities over the distinct available indices sum to 1 (1e-6).
  - `Choose` with `available[utilityIndex] == false` throws.
  - `ExploreOverrideDropsWhenUnavailable`: `KeepOverride(false, 1f, 2f, false) == false`; `KeepOverride(true, 1f, 2f, true) == false`; `KeepOverride(false, 2f, 2f, true) == false`; `KeepOverride(false, 1f, 2f, true) == true`.
  - `Swing(10, 4, true, 100) == -94`; `Swing(10, 4, false, 100) == 6`.
  - With `CultureInfo.CurrentCulture = new CultureInfo("de-DE")`: `F(1.5f) == "1.5"`, `F((float?)null) == ""`, `F(float.NaN) == ""` (restore culture in `finally`).
  - `ActionColumns.Length == 22 + 42`, `StrategyColumns.Length == 22 + 30`, no duplicate names in either; `Row` throws on wrong count and on a cell containing `,`.
- [ ] **Step 2: Implement `MLExplore.cs` and `MLCsv.cs`.**
- [ ] **Step 3: Out-of-Unity run.** Copy the pattern of the scratchpad harness `bothost` (a `dotnet` console project referencing `UnityEngine.CoreModule.dll` from `/Applications/Unity/Hub/Editor/6000.6.0f1/Unity.app/Contents/Resources/Scripting/Managed/UnityEngine/`) into a new scratchpad folder `mlhost` that compiles the two pure files plus a `Host.cs` running the same cases. Expected: all cases print PASS.
- [ ] **Step 4: Run** `bash Tools/check-unity-compilation.sh` → `PASS`.

### Task 2: Game hooks (weapon, guard, tactician)

**Files:**
- Modify: `Assets/TacticalGame/Scripts/UtilityAI/EnemyWeapon.cs`
- Modify: `Assets/TacticalGame/Scripts/UtilityAI/SquadDemo/UtilityEnemyController.Demo.cs`
- Modify: `Assets/TacticalGame/Scripts/UtilityAI/SquadTactician.cs`

**Interfaces:**
- Consumes: `MLExplore.KeepOverride`, `MLExplore.Choose` (Task 1).
- Produces:
  - `EnemyWeapon.DamageDealt { get; private set; }` (float, cumulative): in `TryFire`, add `damage` only when `game.player.health.IsAlive` right before `TakeDamage` (invulnerable players still count, matching `Health.Damaged`).
  - In `UtilityEnemyController` (demo partial):
    - `public struct DemoDecision { public bool SeesPlayer, HasClearShot, PlannedMovement, Arrived, Blocked, CoverRequired, Covered, InShelter, CanMove, AvailMove, AvailReload, AvailFire, Forced; public EnemyAction MoveAction, UtilityChoice; public float Time; }`
    - `public DemoDecision LastDemoDecision { get; private set; }` — filled every `UpdateDemo` frame that reaches scoring (from the existing locals; `Forced = weapon.IsReloading || any available Score with Priority == Rule`; `UtilityChoice` = the value `UtilityScorer.Select` (or the reload lock) returned, before any override).
    - `public Vector3? DemoContact => demoContact;`, `public float DemoActionHeld => Time.time - demoActionSince;` (set `demoActionSince = Time.time` whenever `CurrentAction` changes in `UpdateDemo`).
    - `public EnemyAction? DemoOverride { get; private set; }`, `public void ForceDemoAction(EnemyAction action, float seconds)` (sets override + `until = Time.time + seconds`), `public void ClearDemoOverride()`.
    - In `UpdateDemo`, after computing the utility choice: `next = utility`; if an override is set, keep it only while `MLExplore.KeepOverride(forced, Time.time, until, <override's Score.Available, Hold always true>)`, else clear it. `next` then drives the existing movement/fire/reload code unchanged.
  - In `SquadTactician`:
    - `public float ExploreRate { get; set; }` (default 0), `public System.Random ExploreRng { get; set; }`.
    - `public SquadSnapshot LastSnapshot { get; private set; }`, `public SquadPlay UtilityPlay { get; private set; }`, `public SquadPlay? PreviousPlay { get; private set; }`, `public bool PlayExplored { get; private set; }`, `public float PlayPropensity { get; private set; }`.
    - `public event System.Action PlayDecided;` — raised inside `Think()` after `CurrentPlay` is set, on the first `Think()` after `Initialize` (`PreviousPlay = null`, explored false, propensity 1) and on every change.
    - On a change (`chosen != CurrentPlay`) with `ExploreRate > 0 && ExploreRng != null`: candidates = available plays other than `CurrentPlay`; call `MLExplore.Choose(mask, (int)chosen, ExploreRng, ExploreRate)`; if the pick differs from `CurrentPlay`, it becomes `chosen`. With rate 0: propensity 1. The existing `Select` min-hold keeps an explored play for at least `minHold`; add nothing else.
- Behavior with no logger (ExploreRate 0, no override) must be identical to today.

- [ ] **Step 1:** Implement the three changes.
- [ ] **Step 2:** Read back `UpdateDemo` and confirm by inspection: with `DemoOverride == null` every branch takes the same path as before the change (state this in the report, quoting the before/after `next` lines).
- [ ] **Step 3:** `bash Tools/check-unity-compilation.sh` → `PASS`.

### Task 3: MLDataLogger and director wiring

**Files:**
- Create: `Assets/TacticalGame/Scripts/MLData/MLDataLogger.cs`
- Modify: `Assets/TacticalGame/Scripts/UtilityAI/SquadDemo/SquadDemoDirector.cs`
- Modify: `Assets/TacticalGame/Scripts/PlayerBot/BotRoundCsv.cs`, `Assets/TacticalGame/Scripts/PlayerBot/BotRoundRunner.cs` (add a 28th column `difficulty` at the end of the rounds header; `BotTierStats` reads by name, so it keeps working; the old-header rename already handles the change)

**Interfaces:**
- Consumes: Tasks 1–2; `BotRoundRunner.Active/Plan/RoundIndex/SessionId`; `PlayerBot.enabled/Profile/Goal`; `GameSession.Instance.State/player`.
- Produces:
  - `public enum MLAiMode { UtilityAI, Explore }` (ML is added in sub-project 4).
  - `[DefaultExecutionOrder(100)] public sealed class MLDataLogger : MonoBehaviour` with statics surviving scene reload: `public static MLAiMode Mode = MLAiMode.UtilityAI; public static bool Enabled = true;` (reset in a `[RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]` method), `public static string LogDirectory` (last directory written), and instance `public int ActionRows, StrategyRows` (counters for checks).
  - Director: `public bool Manual => manual; public PlayerBot Bot => bot;`, adds the logger in `StartDemo` (`TryGetComponent` then `AddComponent`, never `??`), key **I** cycles `MLDataLogger.Mode`, key **Y** toggles `MLDataLogger.Enabled`, hint line gains `   ·   I AI: <Mode>   ·   Y Log: on/off`. Before using I/Y, grep `Assets/TacticalGame/Scripts` for `KeyCode.I` / `KeyCode.Y`; if either is taken, use the first free of `T`, `Z`, `C` and say which in the report.
  - While `BotRoundRunner.Active`: `Mode` is forced to `Explore` and `Enabled` to true.

Logger rules (decisions — implement exactly):
- **IDs** are captured once when the round's logging starts and never re-read (the driver increments `RoundIndex` right after the round ends, before pending rows are flushed). If `BotRoundRunner.Active`: `session_id = BotRoundRunner.SessionId`, `round_id = BotRoundRunner.RoundIndex` (the current round while Playing), `seed = Plan.BaseSeed + RoundIndex`. Otherwise a static per-Play-mode session id `yyyyMMddTHHmmssZ-<guid8>` (same format as `BotRoundRunner.Start`), `round_id` = static counter incremented each time a logger starts a round, `seed` empty.
- **Files:** `<project>/Artifacts/ml-logs/<session_id>/actions.csv` and `strategy.csv` (`Application.persistentDataPath/ml-logs/...` in builds). Append; write header when the file is new; if the first line differs from the current header, rename the file to `<name>.old-<yyyyMMddHHmmss>.csv` first. Flush after each round and in `OnDestroy`. Exploration RNG: `new System.Random(seed ^ 0x5bd1e995)` when seeded, else `Environment.TickCount`.
- **Context cells** (every row, read at row time = tick or segment start): `t_s` = game seconds since this round's logging started; `player_control` = `bot` (manual and `Bot` enabled) / `manual` / `scripted`; `player_invulnerable`; `time_scale`; `difficulty` = `Tactician.Difficulty` name; `ai_mode`; bot columns from `Bot.Profile`/`Bot.Goal` only when `player_control == bot`, else empty.
- **Action tick** (in `LateUpdate`, only while `Enabled`, `State == Playing`, `Time.deltaTime > 0`): each alive guard has its own next-tick time, every `MLExplore.TickSeconds` of game time. On a tick, read `LastDemoDecision`; skip if its `Time` is not this frame. If `Mode == Explore`, not `Forced`, and no `DemoOverride` is active: `pick = MLExplore.Choose(avail, utilityIndex, rng, MLExplore.Rate)` over options `{MoveAction, Reload, Fire, Hold}` (Hold always available); if `pick.Explored`, call `ForceDemoAction(option, MLExplore.CommitSeconds)` and remember pick time and propensity. Row values: `chosen_action` = the override if active else the utility choice; `explored` = override active; `propensity` = the pick's propensity while committed, `(1-Rate)+Rate/k` for a non-explored Explore-mode tick, `1` in UtilityAI mode or when `Forced`; `commit_age_s` = now − pick time while committed, else empty.
- **Feature cells:** per the Action column list; `prev_action` = this guard's `chosen_action` on its previous row this round (empty on the first); `contact_distance` = flat distance to `DemoContact` (empty if none); `contact_age_s` = `Time.time − Tactician.ContactTime` when `DemoContact` has a value, else empty; `heard_noise` = `Tactician.HeardContact`; `partner_signal` empty without a partner; `alive_teammates`/`teammates_seeing` from the other guards' `Alive` and `LastDemoDecision.SeesPlayer`.
- **Outcome window:** a row waits `MLExplore.WindowSeconds` of game time. Dealt = this guard's `DamageDealt` delta; taken = sum of this guard's `Health.Damaged` amounts in the window; `died_3s` = its `Health.Died` fired in the window; `label_swing = MLExplore.Swing(..., target.health.maximum)`. When the round reaches `Won`/`Lost` (`Paused` is not an end) or the logger is destroyed first, write every pending row with what it has and `window_complete = 0`. Unsubscribe events in `OnDestroy`.
- **Strategy segments:** subscribe `Tactician.PlayDecided`; on each call, close the open segment (`end_reason = play_change`) and open a new one with features from `LastSnapshot`/`PlayScores` (min/mean health over alive members, empty if none alive; `contact_age_s` empty when `!KnowsTarget`). Squad dealt/taken/deaths accumulate from all guards. At round end / destroy, close with `end_reason = round_end`. `label_swing_per_s` empty when `duration_s == 0`. While `Mode == Explore`, keep `Tactician.ExploreRate = MLExplore.Rate` and `ExploreRng` = the logger RNG; else `ExploreRate = 0`.

- [ ] **Step 1:** Implement `MLDataLogger.cs` and the director/rounds changes.
- [ ] **Step 2:** `bash Tools/check-unity-compilation.sh` → `PASS`.
- [ ] **Step 3:** In the report, list for each Review Focus item 1, 2 and 5 the exact code lines that handle it.

### Task 4: Logging smoke check (Unity, user-run)

**Files:**
- Modify: `Assets/TacticalGame/Editor/MLDataChecks.cs` — menu `Tactical Game/ML Data/Run logging smoke check` + `RunSmokeBatch`, same structure as `PlayerBotChecks.RunRoundsCheck` (DisableDomainReload, wall-clock limit 20 min, settings restored in `finally`).

**Interfaces:**
- Consumes: Task 3 (`MLDataLogger.LogDirectory`, counters, CSV layout), `BotRoundRunner`.

- [ ] **Step 1:** Implement the check. First, the header-rename case: the logger's file-open helper is `internal static StreamWriter OpenCsv(string path, string header)`; call it on a temp path that already holds `bad,header` and assert a `.old-*.csv` sibling exists and the new file's first line is the header. Then open `SquadTacticsDemo`, enter Play mode, start `BotRoundRunner` with 2 rounds, seed 300, time scale 4, `MaxRoundSeconds = 60`. After both rounds, read both CSVs from `MLDataLogger.LogDirectory` and write `Artifacts/ml-checks/logging-smoke.txt` with PASS/FAIL lines:
  - both files exist; header lines equal `MLCsv.Header(...)`; `ActionRows > 0`, `StrategyRows >= 2`;
  - every row: same cell count as header, `session_id` non-empty, `ai_mode == Explore`, `player_control == bot`;
  - among action rows with `forced == 0` and `commit_age_s` empty or `0`: explored share in [0.10, 0.35];
  - every action row's `label_swing` equals the formula from its own cells (1e-3) using the guards' max health from the scene;
  - `window_complete == 0` only on rows with `t_s` ≥ that round's last `t_s` − 3.05;
  - `round_id` values are exactly `{0, 1}` in both files;
  - no duplicate `(round_id, guard_id, t_s)` action rows.
- [ ] **Step 2:** `bash Tools/check-unity-compilation.sh` → `PASS`.

### Task 5: Parquet conversion and docs

**Files:**
- Create: `ML/convert_logs.py`, `ML/requirements.txt`, `ML/tests/test_convert_logs.py`, `ML/README.md` (3–5 lines: how to run)
- Create: `Docs/ML_AI.md` (data part: columns + types, label, propensity, how to collect)
- Modify: `Docs/RUNNING.md` (keys I/Y, collection steps), `Docs/VERIFICATION.md` (new checks, "not yet run" in Unity; pytest result), `CLAUDE.md` (MLData bullet + ML/ folder + new menu items), `.gitignore` only if `Artifacts/` is not already ignored.

**Interfaces:**
- Consumes: the CSV layout from Task 1 (column lists are the contract; copy them into `convert_logs.py` as `ACTION_COLUMNS` / `STRATEGY_COLUMNS`, in the same order).
- Produces: `python ML/convert_logs.py [--logs Artifacts/ml-logs] [--out Artifacts/ml-data]` → `actions.parquet`, `strategy.parquet`; exit code 0 on success, 1 on any validation failure (and writes nothing). Functions: `load(kind: str, logs_dir: Path) -> pd.DataFrame`, `validate(df: pd.DataFrame, kind: str) -> list[str]` (list of error strings), `to_typed(df, kind) -> pd.DataFrame`, `main(argv) -> int`.

Rules:
- Reads `<logs>/*/actions.csv` and `<logs>/*/strategy.csv`; ignores `*.old-*.csv`. All cells read as strings first (`dtype=str, keep_default_na=False`), then typed.
- Types: binary → pandas `boolean`; ordinal `difficulty` → ordered categorical `Easy<Medium<Hard`; nominal (`player_control, ai_mode, bot_skill, bot_goal, current_play, role, move_action, own_signal, partner_signal, prev_action, utility_choice, chosen_action, prev_play, chosen_play, end_reason`) → categorical; `session_id`, `guard_id` → string; everything else → float64 (empty → NaN).
- Adds `round_key = session_id + ":" + round_id`.
- Validation (each failure is an error string naming file/column/row): exact column set and order; non-empty `session_id`, `round_id`, `t_s`; binaries only `0/1` (or empty where the column allows: `bot`-only columns and the outcome columns never empty for actions); nominal values within the C# enum names (`EnemyAction`, `TacticRole`, `SquadSignal`, `SquadPlay`, `MLAiMode`, `BotSkill`, `BotGoal`, `DemoDifficulty`, `player_control ∈ {bot, manual, scripted}`, `end_reason ∈ {play_change, round_end}`); `health01, min_health, mean_health ∈ [0,1]`; `propensity ∈ (0,1]`; counts and damages ≥ 0; `label_swing` equals its formula where max health is unknown → only check `label_swing <= dmg_dealt_3s - dmg_taken_3s + 1e-3`; no duplicate rows.
- Prints per kind: row count, rounds, explored share, `label_swing` describe(); for strategy also `label_swing_per_s`.
- `ML/requirements.txt` pins `pandas==2.2.3`, `pyarrow==18.1.0`, `pytest==8.3.4`.

- [ ] **Step 1: Tests first** (`ML/tests/test_convert_logs.py`, fixtures are tiny hand-written CSVs created in `tmp_path` — test-only, never used for training): valid two-session action+strategy logs convert and round-trip through Parquet with the right dtypes and `round_key`; an unknown column, a `propensity` of `0`, a `health01` of `1.2`, a binary `2`, an empty `session_id`, and an unknown `chosen_action` each make `main` return 1 and write no files; `*.old-*.csv` is ignored.
- [ ] **Step 2:** Run `uv run --python 3.12 --with-requirements ML/requirements.txt pytest ML/tests -q` → tests fail (no module).
- [ ] **Step 3:** Implement `convert_logs.py`.
- [ ] **Step 4:** Same command → all pass.
- [ ] **Step 5:** Docs updates as listed; `VERIFICATION.md` states exactly what ran (compile check, harness, pytest) and that Unity checks are not yet run.
