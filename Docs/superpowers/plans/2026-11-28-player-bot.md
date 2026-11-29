# Player Bot Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** A human-like player bot with three skill tiers (Pro, Amateur, Casual). It plays `SquadTacticsDemo` through the real player controls, runs rounds unattended, and passes a tier sanity check and a time-scale check.

**Architecture:** The decision logic is pure, scene-free static code (`BotProfiles`, `BotAim`, `BotBrain`), tested by an editor "Check bot logic" menu, like `UtilityScorer` and `UtilityAiDemo`. A `PlayerBot` MonoBehaviour adds vision, A* navigation and the control seam, and drives `PlayerController` and `Rifle` exactly as a human would. A static `BotRoundRunner` plus a `BotRoundDriver` component restart rounds, sample seeds, tiers and goals, and write one summary row per round. Play-mode editor checks follow the `SquadComparison.cs` pattern.

**Tech Stack:** Unity C# (Unity 6000.6 only), Built-in RP, legacy Input Manager, the project's own `AStarPathfinder`/`GridManager`. No packages.

**Spec:** `Docs/superpowers/specs/2026-11-28-ml-enemy-ai-design.md` (section "Player bot"; sub-project 1 of 4).

## Global Constraints

- Target **Unity 6000.6 only**. The user dropped 2021.3 support on 2026-11-28, so no `#if` version guards are needed for new code. Keep existing guards untouched.
- No Unity packages, NavMesh or ML-Agents. Movement uses `AStarPathfinder.Instance.FindPath(Vector3, Vector3)`.
- All code lives in `Assets/TacticalGame` (namespaces `TacticalGame` and `TacticalGame.Editor`). Keep a `.meta` file with every new asset. The agent never creates `.meta` files by hand; Unity generates them on import. Note in the hand-off that the user must open Unity once.
- **No commits or pushes.** The user commits. Every "Checkpoint" step means: list the changed files and stop for review.
- **Real rules:** the bot never calls `Health.TakeDamage` and never bypasses `Rifle.TryFire`. The player is not invulnerable while the bot drives.
- **Sees only what a human could:** a guard is known only when it is inside `player.viewCamera`'s frustum **and** a linecast from the camera reaches it, or from `GameSession.LastHitFrom` when the player is hit. No other scene queries about guard positions are allowed.
- Bot timers use `Time.deltaTime` only (no `Time.unscaledDeltaTime`), so 4× time scale gives the same game-time behavior. Clamp `dt` to at most 0.1 s per step.
- Decisions, aim and fire happen only while `GameSession.Instance.CanControl`.
- Free keys in the demo: **K** toggles the bot and **Shift+K** toggles unattended collection. The demo already uses V N O M 0–4 Tab X H B U J P L, plus F2–F7, G, R, E, WASD, Space and Shift.
- Defaults pinned by the spec:
  - tiers sampled in equal thirds;
  - goals 50/50 (Objective / Hunt);
  - time scale up to 4×;
  - 20 rounds per tier for the sanity check;
  - 20 rounds at 1× vs 20 at 4× for the time-scale check.

## Review Focus

1. **Editor loses focus during unattended collection.** `GameSession.OnApplicationFocus` pauses the game. Collection must keep running: set `Application.runInBackground = true`, and when collection is active the driver calls `Resume()` if the state is `Paused`. *Test in Task 7.*
2. **No path, or stuck:** the target is unreachable (`FindPath` returns null/empty) or the bot does not move for 3 s. Expect a re-path to a nearby walkable point. After 3 failures, switch to the next target. The bot is never stuck for the whole round. *Test in Task 6.*
3. **Round end races:** the player dies, all guards die, or the clock runs out, possibly in the same frame. Expect exactly one summary row and exactly one `Restart()` per round. *Test in Task 7.*
4. **Toggling the bot off mid-round** hands back clean human control: mouse look does not jump, human fire input works again, and `BotAiming` is cleared. *Test in Task 5.*
5. **Time scale and pause:** `Begin()`/`Resume()` reset `Time.timeScale` to 1, so the driver must re-apply the plan's scale every frame while Playing. Pause (`timeScale = 0`) must freeze reaction timers, so `dt = 0` changes nothing. *Tests in Tasks 3 and 7.*

---

### Task 1: macOS compile check

Every later task verifies with this script. Only Unity 6000.6 is supported; the user dropped 2021.3 on 2026-11-28.

**Files:**
- Create: `Tools/check-unity-compilation.sh`

**Interfaces:**
- Produces: `bash Tools/check-unity-compilation.sh`. It prints `PASS: all game and editor C# scripts compile`, or the first 20 errors and exits 1.

- [ ] **Step 1: Create the script** with exactly this content (tested against `/Applications/Unity/Hub/Editor/6000.6.0f1`):

```bash
#!/bin/bash
# macOS twin of Tools/Check-UnityCompilation.ps1: compiles Assets/TacticalGame/**/*.cs against Unity 6000.6's managed DLLs.
set -euo pipefail
S="${1:-/Applications/Unity/Hub/Editor/6000.6.0f1/Unity.app/Contents/Resources/Scripting}"
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
OUT="$ROOT/Artifacts/CompileCheck"; mkdir -p "$OUT"
RSP="$OUT/compile.rsp"
{
  echo /nologo /target:library /nostdlib+ /langversion:9
  echo "/define:UNITY_EDITOR;UNITY_EDITOR_OSX;UNITY_6000_6_OR_NEWER;UNITY_6000_0_OR_NEWER;UNITY_2023_1_OR_NEWER;UNITY_2022_2_OR_NEWER"
  echo "\"/out:$OUT/TacticalGame.CompileCheck.dll\""
  for f in "$S"/NetStandard/ref/2.1.0/*.dll "$S"/Managed/UnityEngine/*.dll; do echo "\"/reference:$f\""; done
  find "$ROOT/Assets/TacticalGame" -name '*.cs' | sed 's/.*/"&"/'
} > "$RSP"
if "$S/DotNetSdk/dotnet" "$S"/DotNetSdk/sdk/*/Roslyn/bincore/csc.dll "@$RSP" > "$OUT/log.txt" 2>&1; then
  echo "PASS: all game and editor C# scripts compile"
else
  grep "error" "$OUT/log.txt" | head -20; exit 1
fi
```

- [ ] **Step 2: Verify.** Run `bash Tools/check-unity-compilation.sh`. Expected: the PASS line.
- [ ] **Step 3: Probe Unity batch mode** (decides how later Unity steps run). Run `/Applications/Unity/Hub/Editor/6000.6.0f1/Unity.app/Contents/MacOS/Unity -batchmode -quit -projectPath "$PWD" -logFile Artifacts/unity-probe.log` with a 10-minute timeout. Record whether it exits 0. If it fails (license, broken install), every later "Run in Unity" step becomes a hand-off item for the user.
- [ ] **Step 4: Checkpoint.** List the changed files and the probe result.

### Task 2: Skill profiles (pure)

**Files:**
- Create: `Assets/TacticalGame/Scripts/PlayerBot/BotProfile.cs`
- Create: `Assets/TacticalGame/Editor/PlayerBotChecks.cs` (menu `Tactical Game/Player Bot/Check bot logic`, pattern of `UtilityAiDemo.CheckDecisionScenarios`: assert, then `Debug.Log("PASS: ...")`). Expose `public static void CheckLogic()` and `public static void CheckLogicBatch()`; the batch one calls `CheckLogic` then `EditorApplication.Exit(0|1)`.

**Interfaces:**
- Produces:
  - `public enum BotSkill { Pro, Amateur, Casual }`
  - `public enum BotGoal { Objective, Hunt }`
  - `public struct BotProfile { public BotSkill Skill; public float ReactionSeconds, AimErrorDegrees, Overshoot, TurnSpeedDegrees, BurstPause, ReloadBelow, CoverChance, PeekSeconds, Aggression, MemorySeconds; public int BurstShots; }`
  - `public static class BotProfiles { public static BotProfile Mean(BotSkill s); public static BotProfile Sample(BotSkill s, System.Random rng); public static BotSkill PickSkill(System.Random rng); public static BotGoal PickGoal(System.Random rng); }`

Mean values. These are the spec's grounded directions; the exact numbers are design starting points and are documented as such in Task 8.

| Field | Pro | Amateur | Casual | Sample SD | Clip |
|---|---|---|---|---|---|
| ReactionSeconds | 0.20 | 0.27 | 0.35 | 0.03 / 0.05 / 0.07 | [0.12, 0.8] |
| AimErrorDegrees | 0.6 | 1.5 | 3.0 | 20% of mean | [0.1, 8] |
| Overshoot (fraction of turn) | 0.05 | 0.15 | 0.30 | 20% | [0, 0.6] |
| TurnSpeedDegrees (°/s) | 600 | 400 | 250 | 10% | [100, 900] |
| BurstShots | 3 | 5 | 10 | none | — |
| BurstPause (s) | 0.25 | 0.35 | 0.15 | 20% | [0.05, 1] |
| ReloadBelow (fraction of mag) | 0.5 | 0.35 | 0.0 | none | — |
| CoverChance | 0.9 | 0.6 | 0.2 | none | — |
| PeekSeconds | 0.6 | 1.0 | 1.6 | 20% | [0.3, 3] |
| MemorySeconds | 6 | 4 | 2.5 | 15% | [1, 10] |
| Aggression | U(0.2, 0.9) in every tier | | | | |

Sampling uses a Box–Muller normal from `System.Random` (seeded, so a round replays exactly). `PickSkill` is uniform over the 3 tiers; `PickGoal` is 50/50.

- [ ] **Step 1: Write failing checks in `CheckLogic`.**
  - `Mean(Pro).ReactionSeconds < Mean(Amateur).ReactionSeconds < Mean(Casual).ReactionSeconds`, and the same ordering for `AimErrorDegrees`.
  - `Sample(s, new Random(7))` is identical across two calls (determinism).
  - 1,000 samples of each field stay inside the clip range.
  - The mean over 1,000 samples is within 5% of `Mean`.
  - 3,000 `PickSkill` draws give each tier 1,000 ± 90.
  - 2,000 `PickGoal` draws give 1,000 ± 90 each.
- [ ] **Step 2: Run** `bash Tools/check-unity-compilation.sh 6000`. Expected: FAIL (`BotProfiles` not defined).
- [ ] **Step 3: Implement `BotProfile.cs`** per the table.
- [ ] **Step 4: Verify.** The compile check passes. Then run the logic check:
  - with batch mode working: `Unity -batchmode -projectPath "$PWD" -executeMethod TacticalGame.Editor.PlayerBotChecks.CheckLogicBatch -logFile Artifacts/bot-logic.log`. Expected: exit 0 and `PASS: player bot profiles` in the log.
  - otherwise: a hand-off item (menu `Tactical Game/Player Bot/Check bot logic`).
- [ ] **Step 5: Checkpoint.**

### Task 3: Aim model (pure)

**Files:**
- Create: `Assets/TacticalGame/Scripts/PlayerBot/BotAim.cs`
- Modify: `Assets/TacticalGame/Editor/PlayerBotChecks.cs` (add the aim checks to `CheckLogic`)

**Interfaces:**
- Consumes: `BotProfile` (Task 2).
- Produces:
  - `public struct AimState { public float ReactLeft; public Vector2 Offset; public Vector2 Overshoot; public bool Settled; }`
  - `public static class BotAim`:
    - `public static AimState Acquire(Vector2 currentYawPitch, Vector2 targetYawPitch, BotProfile p, System.Random rng)`
    - `public static Vector2 Step(ref AimState s, Vector2 currentYawPitch, Vector2 targetYawPitch, BotProfile p, float dt)` returns the yaw/pitch delta to apply this frame.
    - `public static bool OnTarget(Vector2 currentYawPitch, Vector2 targetYawPitch, AimState s, float toleranceDegrees)`

Behavior:
- `Acquire` sets `ReactLeft = p.ReactionSeconds`. It samples `Offset` ~ N(0, `AimErrorDegrees`) per axis, and sets `Overshoot = (target − current) × p.Overshoot`.
- `Step` returns zero while `ReactLeft > 0` (decrementing by `dt`).
- After that, it first moves toward `target + Offset + Overshoot`. Once within 0.5°, it sets `Overshoot = 0` and corrects back toward `target + Offset`.
- Each step's delta magnitude is ≤ `TurnSpeedDegrees × dt`. Slow down linearly inside the final 5°, which gives the accelerate-decelerate-fire shape from the spec. `Settled` becomes true once within 0.5° of `target + Offset`.
- Yaw deltas wrap through ±180°.

- [ ] **Step 1: Write failing checks.**
  - **No move during reaction:** with `ReactionSeconds = 0.3`, `Step` at dt 0.1 returns `Vector2.zero` 3 times, then non-zero.
  - **Speed cap:** every step's `|delta| ≤ TurnSpeedDegrees × dt + 1e-4`.
  - **Converges:** from (0,0) to (40,−5), simulating with dt 0.02, ends `Settled` with `|final − (target+Offset)| < 0.5`.
  - **Overshoot:** with `Overshoot = 0.3`, peak yaw exceeds 40 + Offset.x before settling.
  - **Pro is faster:** with `Mean` profiles and offsets forced to zero, time-to-settle is Pro < Amateur < Casual.
  - **Scale invariance:** one run at dt 0.02 vs dt 0.08 (4× scaled frames) settle within 0.1 s of each other in game time.
  - **Pause:** `Step` with dt 0 returns zero and leaves `ReactLeft` unchanged.
  - **Wrap:** from yaw 170 to −170 the first moving delta is positive (+20° path).
- [ ] **Step 2: Run the compile check.** Expected: FAIL (`BotAim` missing).
- [ ] **Step 3: Implement `BotAim.cs`.**
- [ ] **Step 4: Verify** (compile + logic check, as in Task 2). Expected: `PASS: player bot aim`.
- [ ] **Step 5: Checkpoint.**

### Task 4: Decision brain (pure)

**Files:**
- Create: `Assets/TacticalGame/Scripts/PlayerBot/BotBrain.cs`
- Modify: `Assets/TacticalGame/Editor/PlayerBotChecks.cs`

**Interfaces:**
- Consumes: `BotProfile`, `BotGoal`.
- Produces:
  - `public enum BotIntent { Advance, Engage, Reload, TakeCover, Search }`
  - `public struct BotSenses { public bool SeesGuard, HasMemory, IsReloading, CoverAvailable, InCover, UnderFire; public float MemoryAge, Health01; public int Ammo, Magazine, Reserve; public BotGoal Goal; }`
  - `public static class BotBrain { public static BotIntent Decide(BotSenses s, BotProfile p, double coverRoll); }`

`coverRoll` ∈ [0,1) is drawn by the caller **once per threat episode** (when `SeesGuard` turns true after being false), not per tick, so cover choice does not flicker.

Rules, first match wins:
1. `IsReloading` → `TakeCover` if `CoverAvailable && coverRoll < CoverChance`, else `Reload`.
2. `Ammo == 0 && Reserve > 0` → `TakeCover` if `SeesGuard && CoverAvailable && coverRoll < CoverChance`, else `Reload`.
3. `SeesGuard && (Health01 < 0.35 || UnderFire && !InCover) && CoverAvailable && coverRoll < CoverChance` → `TakeCover`.
4. `SeesGuard && Ammo > 0` → `Engage`.
5. `!SeesGuard && Reserve > 0 && Ammo < ReloadBelow × Magazine` → `Reload`.
6. `!SeesGuard && HasMemory && MemoryAge < MemorySeconds && (Goal == Hunt || Aggression > 0.5)` → `Search`.
7. Otherwise → `Advance`.

- [ ] **Step 1: Write failing checks,** one per rule plus these cases:
  - **Casual never tactical-reloads:** `ReloadBelow 0`, ammo 1 of 24 → not `Reload`.
  - **Pro tactical-reloads:** ammo 11 of 24, no guard seen → `Reload`.
  - **Low health:** Pro at 0.3 health seeing a guard with roll 0.5 → `TakeCover`; Casual at the same roll → `Engage`.
  - **No reserve:** empty magazine and no reserve while seeing a guard → `Engage` is not returned. Fall through to `Advance` or `TakeCover` per the rules. The bot does not stand still "firing" an empty gun.
- [ ] **Step 2: Run the compile check.** Expected: FAIL.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Verify.** Expected: `PASS: player bot brain`.
- [ ] **Step 5: Checkpoint.**

### Task 5: Player and rifle control seam

**Files:**
- Modify: `Assets/TacticalGame/Scripts/PlayerController.cs`
- Modify: `Assets/TacticalGame/Scripts/Rifle.cs`

**Interfaces:**
- Produces:
  - **On `PlayerController`:**
    - `public bool BotDriven { get; set; }`
    - `public float Pitch => pitch;`
    - `public void BotLook(float yawDelta, float pitchDelta)`: rotates the transform by yaw and clamps pitch to ±82; the camera local rotation uses the same formula as the mouse path, kick included.
  - **When `BotDriven` is true:**
    - `Update` skips all `Input` reads (mouse look, G key, map aim), but keeps kick recovery.
    - `ApplyControls` uses the transform axes (first-person basis) even if `DemoMapCamera` is set, and finds `Focus` with `FindInteractable(viewCamera.transform.forward)`.
    - `AimDirection` returns `viewCamera.transform.forward`.
  - **On `Rifle`:**
    - `public bool BotAiming { get; set; }`
    - When `player.BotDriven`: `IsAiming = game.CanControl && BotAiming && !IsReloading`, and the `R` / mouse-fire `Input` reads are skipped. The bot calls `TryFire()` and `TryReload()` itself.
  - **Setting `BotDriven = false`:** `pitch` is kept (no jump) and `BotAiming` is reset to false.

- [ ] **Step 1: Implement the seam.** Human-path behavior must be byte-for-byte unchanged when `BotDriven` is false; review the diff for that.
- [ ] **Step 2: Verify** the compile check passes.
- [ ] **Step 3: Run the existing checks in Unity** (or hand off): `Tactical Game/Run gameplay smoke checks` and `Utility AI/Check decision scenarios`. Expected: unchanged PASS. This proves the human path is intact.
- [ ] **Step 4: Checkpoint.**

The play-mode test for Review Focus 4 (toggle off mid-round) lives in Task 7's check.

### Task 6: Vision, navigation and the `PlayerBot` component

**Files:**
- Create: `Assets/TacticalGame/Scripts/PlayerBot/BotVision.cs`
- Create: `Assets/TacticalGame/Scripts/PlayerBot/PlayerBot.cs`
- Modify: `Assets/TacticalGame/Scripts/UtilityAI/SquadDemo/SquadDemoDirector.cs`. Add the **K** toggle: ensure `SetManualControl(true)`, then add or enable `PlayerBot`. Add the key-help line `K  Bot: <tier> / <goal>`, following the existing key-help style.

**Interfaces:**
- Consumes: Tasks 2–5. Also `AStarPathfinder.Instance.FindPath(Vector3, Vector3)` (returns `List<Vector3>`, null/empty when none), `GridManager.TryRandomWalkable(Vector3 center, float minRadius, float maxRadius, out Vector3 point)`, `GameSession.objectives` / `exitGate` / `ExitUnlocked` / `targets` / `LastHitFrom` / `LastHitTime`, `TacticalMarker` with `MarkerKind.Cover`, and `ObjectiveTerminal.Completed`.
- Produces:
  - `public sealed class BotVision { public BotVision(PlayerController player); public void Tick(IReadOnlyList<TargetDummy> guards, float now, float memorySeconds); public TargetDummy Visible { get; } public Vector3? LastKnown { get; } public float LastSeenAt { get; } }`
    - `Visible` is the nearest guard passing the frustum test plus `Physics.Linecast(camera, chest bounds center, ~(1<<2), Ignore)` hitting that guard.
    - Being hit sets `LastKnown = LastHitFrom`.
    - Memory expires after `memorySeconds`.
  - **`public sealed class PlayerBot : MonoBehaviour`:**
    - fields: `public BotProfile Profile; public BotGoal Goal; public BotIntent Intent { get; private set; }`
    - setup: `public void Configure(BotProfile p, BotGoal g, int seed)`
    - stats read by Task 7: `public float FirstShotDelaySum { get; private set; } public int Engagements { get; private set; }` (the reaction sample is the time from a guard first becoming `Visible` to the first `TryFire` returning true).
    - `OnEnable` sets `player.BotDriven = true`; `OnDisable` sets it false.

Behavior per frame, only while `CanControl`:
- **Vision:** tick it.
- **Decisions:** re-decide every 0.1 s via `BotBrain.Decide`.
- **Targets:**
  - `Advance` with Objective: the nearest incomplete terminal, then `exitGate` once `ExitUnlocked`. Interact when `Focus` equals the target.
  - `Advance` with Hunt: a random walkable point within 15 m, kept until reached.
  - `Search`: `LastKnown`.
  - `TakeCover`: the nearest `Cover` marker or random walkable point (tried in that order, up to 8 candidates) where a linecast from `LastKnown` is blocked.
  - Peek: in cover with ammo, step back toward the last exposed spot for `PeekSeconds`, then return.
- **Movement:**
  - re-path every 1 s or when the target changes;
  - follow waypoints with `ApplyControls(local move, Vector2.zero, sprint, false, interact, dt)`, where `local = transform.InverseTransformDirection(dir)`;
  - sprint when `Advance`, no guard is visible, and `Aggression > 0.5`.
- **Look:**
  - `Engage` → `BotAim` toward the guard's chest (`Acquire` on a new target);
  - otherwise look along the path, or at the interact target within 4 m.
- **Fire:**
  - `Engage` and `OnTarget(tolerance = max(1, 1.5 × AimErrorDegrees))` → fire bursts of `BurstShots`, then pause `BurstPause`;
  - `BotAiming = true` while engaging and the target is farther than 8 m.
- **Stuck:** moved less than 0.3 m in 3 s while moving → re-path to `TryRandomWalkable(target, 1, 4)`. After 3 failures, change target (next terminal, or a new hunt point).

- [ ] **Step 1: Implement `BotVision` and `PlayerBot`.**
- [ ] **Step 2: Verify** the compile check passes.
- [ ] **Step 3: Add the play-mode check `Tactical Game/Player Bot/Run bot smoke check`** to `PlayerBotChecks.cs`. Use the `SquadComparison.Run/Tick` pattern: disable domain reload, a wall-time limit, and restore settings in `finally`. Open `SquadTacticsDemo`, `Begin()`, enable the bot as Pro/Objective with seed 1, run up to 120 game-seconds at time scale 4, and assert:
  - the bot fired at least one shot;
  - at least one terminal is `Completed`, or the bot engaged at least once;
  - its position changed by more than 5 m;
  - no 10-s window without movement while `Intent` ≠ `Engage`/`TakeCover` (Review Focus 2: stuck recovery);
  - `player.health.invulnerable == false` the whole run.

  Write `Artifacts/bot-checks/smoke.txt`. Log `PASS: player bot smoke`.
- [ ] **Step 4: Run it in Unity** (batch mode with `-executeMethod TacticalGame.Editor.PlayerBotChecks.RunSmokeBatch`, or hand off). Expected: PASS.
- [ ] **Step 5: Checkpoint.**

### Task 7: Unattended rounds and the round summary

**Files:**
- Create: `Assets/TacticalGame/Scripts/PlayerBot/BotRoundRunner.cs` (static plan/state plus the `BotRoundDriver` MonoBehaviour)
- Modify: `SquadDemoDirector.cs`. **Shift+K** toggles `BotRoundRunner.Active` with the default plan. On each scene load, if `Active`, add `BotRoundDriver`.
- Modify: `PlayerBotChecks.cs` (Review Focus checks below)

**Interfaces:**
- Consumes: `PlayerBot.Configure`, `BotProfiles.Sample/PickSkill/PickGoal`, `GameSession.Begin/Restart/Resume/State/Outcome/ShotsFired/ShotsHit/TargetsDown/Elapsed`.
- Produces:
  - `public struct BotRunPlan { public int Rounds; public int BaseSeed; public float TimeScale; public float MaxRoundSeconds; public BotSkill? ForceSkill; public BotGoal? ForceGoal; public string OutputPath; }` Defaults: Rounds 0 = unlimited, TimeScale 1, MaxRoundSeconds 180, OutputPath `Artifacts/bot-rounds/rounds.csv` in the editor and `Application.persistentDataPath/bot-rounds/rounds.csv` in builds.
  - `public static class BotRoundRunner { public static bool Active; public static BotRunPlan Plan; public static int RoundIndex; public static event System.Action Finished; public static void Start(BotRunPlan plan); public static void Stop(); }`
  - CSV header (exact): `round_id,seed,time_scale,bot_skill,bot_goal,reaction_s,aim_error_deg,overshoot,turn_speed_deg,burst_shots,burst_pause_s,reload_below,cover_chance,peek_s,aggression,memory_s,outcome,duration_s,shots,hits,damage_dealt,damage_taken,guards_killed,terminals_done,engagements,mean_first_shot_delay_s`
    - `outcome` ∈ `Won|Lost|Timeout`.
    - `damage_dealt` = the sum of guard `Health.Damaged` amounts this round.
    - `damage_taken` = the sum of player `Health.Damaged` amounts.
    - Use invariant-culture formatting.

Driver per scene load:
- `Application.runInBackground = true`.
- `seed = BaseSeed + RoundIndex`.
- Draw skill, goal and profile from `new System.Random(seed)`.
- Jitter the spawn with `TryRandomWalkable(spawn, 0, 2)` from the same seed.
- `Begin()`, `SetManualControl(true)`, add `PlayerBot` and `Configure`.
- Every frame while Playing: set `Time.timeScale = Plan.TimeScale`; if `Paused` while Active, `Resume()`.
- Round end: on `Won`/`Lost`, or `Elapsed ≥ MaxRoundSeconds` (call `Finish(false, "Bot round timeout")` and record `Timeout`), write exactly one row. Wait 1 s of `Time.unscaledDeltaTime` (the only allowed unscaled use), then `RoundIndex++`. If `Rounds > 0 && RoundIndex ≥ Rounds`, then `Stop()`, raise `Finished` and restore `Time.timeScale = 1`. Otherwise `Restart()`. Statics survive the scene reload because the checks disable domain reload.

- [ ] **Step 1: Implement `BotRoundRunner.cs`.**
- [ ] **Step 2: Verify** the compile check passes.
- [ ] **Step 3: Add `Tactical Game/Player Bot/Run round runner check`** (play mode, same pattern). Run `Start(Rounds 3, BaseSeed 100, TimeScale 4, MaxRoundSeconds 40)`, and assert:
  - **Review Focus 3:** `rounds.csv` gains exactly 3 rows, with `round_id` 0, 1, 2 and seeds 100, 101, 102, with no duplicate rows.
  - **Review Focus 1:** in round 1, call `game.Pause()` from the check (simulating focus loss). Within 0.5 s it is `Playing` again.
  - **Review Focus 5:** `Time.timeScale == 4` sampled mid-round after `Begin()`, and `Time.timeScale == 1` after `Finished`.
  - **Determinism:** re-running seed 100 for one round gives the same `bot_skill`, `bot_goal` and profile columns.
  - **Review Focus 4:** during round 2, the check disables `PlayerBot`. Afterwards `player.BotDriven == false` and `rifle.BotAiming == false`, and the pitch changed by less than 0.01° across the toggle.

  Log `PASS: player bot rounds`.
- [ ] **Step 4: Run it in Unity** (batch `RunRoundsBatch`, or hand off). Expected: PASS.
- [ ] **Step 5: Checkpoint.**

### Task 8: Tier sanity check, time-scale check, docs

**Files:**
- Modify: `Assets/TacticalGame/Editor/PlayerBotChecks.cs`
- Create: `Docs/PLAYER_BOT.md`
- Modify: `Docs/RUNNING.md`, `Docs/VERIFICATION.md`, `CLAUDE.md` (Architecture: one "Player bot" bullet; Build/check: the new menus and the mac compile script; Version compatibility: replace the 6000.6 + 2021.3 rule with "Unity 6000.6 only (2021.3 dropped 2026-11-28)")

**Interfaces:**
- Consumes: `BotRoundRunner.Start` with `ForceSkill` and `ForceGoal`, plus the `rounds.csv` columns from Task 7.

- [ ] **Step 1: Add `Run tier sanity check`.** It runs 20 rounds per tier, with `ForceGoal` alternating Objective/Hunt by round, `TimeScale 4`, `MaxRoundSeconds 180`, `BaseSeed 1000`. It then reads the CSV and asserts on the tier means:
  - hit rate (`hits/shots`): Pro > Amateur > Casual;
  - `mean_first_shot_delay_s`: Pro < Amateur < Casual;
  - `damage_dealt − damage_taken`: Pro > Amateur > Casual.

  Write a table to `Artifacts/bot-checks/tiers.txt`. Log PASS/FAIL and print the failing comparison.
- [ ] **Step 2: Add `Run time-scale check`.** It runs the same 20 seeds (`BaseSeed 2000`, tiers from the seed) at `TimeScale 1` and `TimeScale 4`. For each tier, compare hit rate and mean swing: PASS if |mean₁ − mean₄| ≤ 2 × pooled standard error. Write `Artifacts/bot-checks/timescale.txt`. On FAIL, print "collect at 1×" (the spec's rule).
- [ ] **Step 3: Verify** the compile check passes. Run both checks in Unity, or hand off. These are long runs: about 60 rounds, and 40 rounds at 1× (up to ~2 h). Record the actual results.
- [ ] **Step 4: Write `Docs/PLAYER_BOT.md`.** Include:
  - what the bot is and why (from the spec);
  - the profile table from Task 2;
  - the sources:
    - [EurekAlert, Sheffield CS](https://www.eurekalert.org/news-releases/1150255) for reaction;
    - [AAAI Quake bots](https://aaai.org/?p=64983) for decision time, aim and aggression;
    - [Frontiers 2022](https://www.frontiersin.org/journals/human-neuroscience/articles/10.3389/fnhum.2022.979293/full) for aim motion;
    - [PsyPost](https://www.psypost.org/experienced-fps-gamers-show-faster-more-efficient-eye-movements-during-aiming-tasks-study-finds/) for re-peek speed;
  - the explicit statement: **cover use, peeking and fire-discipline values have no source; they are design guesses**;
  - keys (K, Shift+K), menus, output files and CSV columns.

  Update `RUNNING.md` (keys and collection), `VERIFICATION.md` (what was actually run and in which editor, honestly including hand-offs) and `CLAUDE.md`.
- [ ] **Step 5: Checkpoint.** List all files changed in the sub-project, the check results, and every hand-off item for the user (open Unity once for `.meta` generation, plus any check that could not run in batch mode).
