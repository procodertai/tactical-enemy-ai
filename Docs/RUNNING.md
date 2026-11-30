# Run the game, step by step

## 1. Install the project editor

Install Unity **6000.6.0f1** through Unity Hub. Include **Windows Build Support** to make a standalone executable. If Unity reports a missing Package Manager or build tool, repair that editor installation through Hub, then reopen the project.

## 2. Add this project to Unity Hub

1. Open **Unity Hub → Projects**.
2. Select **Add**, then **Add project from disk** (wording may differ slightly by Hub version).
3. Choose **`D:\Machine Learning Module\tactical-enemy-ai`**. It contains `Assets`, `Packages`, and `ProjectSettings`.
4. Select **6000.6.0f1** as its editor version, then open the project.
5. Wait for the progress indicator and script compilation to finish. The first import takes longer than later opens.

The required Multiplayer FPS template art is already included. Do not install its full DOTS/networking dependency stack to run this single-player adaptation. The project remains on the Built-in Render Pipeline; see `TEMPLATE_ASSETS.md` for exactly which template assets are used.

## 3. Open the first scene

In Unity's **Project** panel (usually at the bottom):

1. Expand **Assets → TacticalGame → Scenes**.
2. Double-click **Substation**.
3. Click the triangular **Play** button at the top of the editor.
4. Select the **Game** tab if Unity is showing the Scene tab.
5. Choose a **16:9** Game view or **Free Aspect**. A larger Game view makes the tutorial text easier to read.
6. Click **Begin Mission**. The game captures the mouse for first-person look.

The Play button runs a temporary instance inside Unity. Press the same button again to stop. Changes to objects during Play mode generally disappear when you stop, which is useful for experimentation.

## 4. Finish a first round

1. Use **WASD** to move. Move the mouse to look. **Shift** sprints; **Space** jumps.
2. Walk around the central transformer island. On Substation, the control room on the left contains **A / Main breaker**. The right maintenance area contains **B / Power relay**.
3. Get within about three metres of a terminal and look directly at its console. When the interaction prompt appears, press **E** once. Its screen and status text change to green.
4. Restore the other terminal. Order does not matter.
5. The exit is at the far north wall, opposite the starting position. Its red light changes to green when both terminals are online.
6. Walk close, look at the gate and press **E**. The extraction results screen appears.
7. Choose **Retry Mission** to reset, or **Play Rail Depot** to switch maps.

Defeating the orange armored guards is optional, but they can shoot you. Their warning lights give you time to move behind solid cover. Use **left click** to fire and hold **right click** to aim. Four hits disable a 100-health guard because the rifle does 25 damage. Use **R** to reload; ammunition transfers from reserve into the 24-round magazine. Orange supply boxes add reserve ammunition when you look at them and press **E**. Hold **T** when you need objective directions; floating markers are hidden during normal aiming.

Your health starts at 100. The **red floor plate with yellow stripes in the southeast corner** deals damage while you stand on it. It is an optional electrical hazard. The white medical kit nearby restores up to 50 health. A full-health player leaves the kit available.

**V** switches between first person and **God View**, an angled 3D camera that keeps the arena in frame as your player and the guards move. **Tab** opens the overhead map, where the cyan marker shows your player. Press **Tab** again to return to the view you were using.

In either external view, **WASD** or the arrow keys move in screen directions. Move the mouse to aim, use **left click** to fire, and point at a nearby terminal, supply crate, or exit before pressing **E**. You can still sprint, jump, and reload. Walls block shots and interactions, guards stay active, and the mission clock continues. **Escape** pauses the game and opens the pause menu. Switching away from the game also pauses it.

## 5. Run without the editor

With Unity 6000.6.0f1 and Windows Build Support installed, close the project in Unity and run this from the repository root:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\Tools\Build-Windows.ps1
```

The command opens Unity in batch mode and publishes a verified build to `Builds/LastLight`. It preserves the previous build in a timestamped folder. If Unity is installed elsewhere, pass `-UnityExe "C:\path\to\Unity.exe"`. Build logs are written to `Logs`.

To build from the Unity editor:

1. Stop Play mode and save your scenes.
2. Select **Tactical Game → Build Windows game**.
3. Wait for the build to finish.
4. Open `Builds/LastLight/LastLight.exe`.

Keep the entire `Builds/LastLight` folder together, including the `LastLight_Data` directory and Unity DLLs. Copy the whole folder when sharing the playable game. The build packages the branch you have checked out. The output is ignored by Git because it can be regenerated.

On the briefing screen, press **F6** to choose Squad or Chase Only before starting the mission.

On the Substation or Rail Depot briefing screen, press **F8** in Squad mode to toggle experimental learned guard actions. The mission starts with Utility AI selected. The learned policy can choose a different legal action for one guard at a time. F2 shows the number of model overrides and scored decisions for Guard 01. See the [regular-mission ML guide](REGULAR_MISSION_ML.md) for the comparison and reproduction commands.

To watch live coordination, start in Squad mode and press **V**. Guard labels show their current action. Blue lines show current A* routes, green lines connect guards to claimed positions, and amber shows where the squad last saw you and which guards are using that report. Rail Depot's canopies cut away so you can follow the guards on the platforms. Let a guard spot you long enough to share a sighting. The other guards can use a confirmed report even after hearing a more recent sound. Press **F3** for the detailed squad panel or **F2** for Guard 01's decision scores. **F4** opens a separate example in the squad panel.

Press **F7** to show or hide awareness bars, assigned roles, vision cones, and last known positions. These details start hidden in first person, on the overhead map, and in God View. A glimpse raises a guard's awareness. An alerted guard with a clear view shares your position. Teammates keep the confirmed location long enough to approach it, and God View marks that location as remembered after the live report expires.

You can also use **File → Build Profiles**, choose Windows and check that **Substation** and **RailDepot** are both in the scene list. Substation should be first. Unity documents the build process in its [Unity 6000.6 build script guide](https://docs.unity.com/en-us/engine/6000.6/manual/building-and-publishing/build-customize-build-pipeline/build-script-build).

If a compatibility executable exists at `Builds/Compatibility2021/LastLight.exe`, it is a separate convenience build made with **2021.3.45f2**. It is not a Unity 6000.6 build and does not replace testing in your requested editor.

## Player bot

In `SquadTacticsDemo`, press **K** to let the player bot take over (press it again to take control back). Press **Shift+K** for unattended collection: rounds restart on their own and one row per round is appended to `Artifacts/bot-rounds/rounds.csv`. Collection keeps running if the editor loses focus. Press Shift+K again to stop. The checks, tiers and CSV columns are described in [the player bot guide](PLAYER_BOT.md).

## ML data logging

Press **I** to cycle the guards' AI mode (UtilityAI, Explore or ML; ML scores options with the exported models in `Resources/ML` and falls back to the Utility AI when a model file is missing). **F8** shows the AI scoreboard (dealt / taken / deaths / swing since the last scripted scenario). In Explore, about 20% of decisions are a random available option, so the data contains choices the Utility AI would not make. Press **Y** to turn logging on or off. Shift+K bot collection forces Explore mode and turns logging on. Logs go to `Artifacts/ml-logs/<session_id>/actions.csv` and `strategy.csv`; logging only runs while the round is Playing.

To collect and convert: play or let the bot collect, stop Play mode, then run `uv run --python 3.12 --with-requirements ML/requirements.txt python ML/convert_logs.py`. It writes `Artifacts/ml-data/actions.parquet` and `strategy.parquet`, or writes nothing and exits 1 if validation fails. Columns and meaning are in [the ML data guide](ML_AI.md). Checks: **Tactical Game → ML Data → Check logging logic** and **Run logging smoke check** (writes `Artifacts/ml-checks/logging-smoke.txt`). Unattended bot collection (no Shift+K): **Tactical Game → ML Data → Collect bot data (300 rounds)**, or in batch mode (no `-quit`; the method exits itself, 0 = all rounds done, 1 = error or wall limit):

```
/Applications/Unity/Hub/Editor/6000.6.0f1/Unity.app/Contents/MacOS/Unity -batchmode -projectPath <repo> -executeMethod TacticalGame.Editor.MLDataChecks.CollectBatch -rounds 300 -logFile Logs/collect.log
```

Optional args `-rounds N` (300), `-timeScale X` (4), `-seed S`, `-wallHours H` (8). Progress lines go to `Artifacts/ml-checks/collect-progress.txt`, the result to `Artifacts/ml-checks/collect.txt`; partial logs are kept on failure.

Action trials (ML data v2): `TacticalGame.Editor.MLTrialChecks.TrialsBatch -groups 12 -seed 2 -wallHours 0.2 -situations Artifacts/ml-data/trial_situations.json -logFile Logs/trials.log` writes `Artifacts/ml-logs/<session>/trials.csv` and `Artifacts/ml-checks/trials.txt` (about 2 s per trial). `DeterminismBatch -groups 10` and `StepResolutionBatch -groups 10` are the validity gates. Details in [the ML data guide](ML_AI.md).

## Troubleshooting

| Symptom | What to check |
| --- | --- |
| Package Manager missing / editor immediately exits | Repair the incomplete editor installation described above. |
| Cannot move or mouse stays visible | Click Begin Mission, then click inside the Game view. Press Escape to resume if paused. |
| Mouse is trapped | Press Escape; in the editor you can also stop Play mode. |
| Input exception about active input handling | **Edit → Project Settings → Player → Other Settings → Active Input Handling** should be **Input Manager (Old)** or **Both**. Restart if prompted. This project intentionally uses built-in input with no downloaded input package. |
| Pink objects | Use the Built-in Render Pipeline. In Graphics settings leave the scriptable render pipeline asset empty, and check the Quality override too. Do not convert these Standard materials to URP just to run the starter. |
| Blank scene | Double-click `Assets/TacticalGame/Scenes/Substation.unity`. |
| No interaction prompt | Get closer and point at the actual terminal, gate, or supply box. Walls block interactions. |
| Gun does not fire | Begin or resume the round, then reload with R if the magazine is empty. |
| Medical kit cannot be collected | Health is already full. The kit stays available for later. |
| Next map cannot load | Both scenes must be in Build Profiles / scene list; the supplied build tool sets them. |
| Build target not supported | Add Windows Build Support to the same editor installation in Unity Hub. |
| Guards wait in place | In Squad mode, guards pause to scan between patrol legs. Chase Only guards wait for a local observation. Press F3 to inspect live squad state. |
| Guards are too difficult | Increase Warning Seconds or Shot Interval on their Basic Guard components; see `BASIC_GUARDS.md`. |
| Red Console error | Read the first red error in the Console. Check Unity Hub for missing modules if the error names an editor tool. |

Unity calls this input API [Legacy Input](https://docs.unity.com/en-us/engine/6000.6/manual/input/legacy). The self-contained starter uses it to avoid an additional package and input-action setup; you can learn the new Input System separately later.

To compare the Utility AI with the ML policy: export the models (Docs/ML_AI.md), stop Play mode, run **Tactical Game → ML Data → Run AI comparison**. It plays Exposed, Hide and Ambush, 10 runs per scenario per mode, 40 game seconds each at time scale 4, and writes `Artifacts/ml-eval/comparison.csv` and `comparison.txt`. The menu item refuses to start when `action_model.json` is missing; the "smoke, allow missing model" item runs anyway and labels the rows `ML(missing action)`. The seed only fixes the starting random state; runs diverge afterwards (4x frame timing, different decisions).
