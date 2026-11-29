using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace TacticalGame.Editor
{
    static class MLActionComparison
    {
        const string ScenePath = "Assets/TacticalGame/Scenes/SquadTacticsDemo.unity";
        const string ArtifactRoot = "Artifacts/ml-action-comparison";
        const string ModelPath = "Assets/TacticalGame/Resources/ML/action_model.json";
        const string ParityPath = "Assets/TacticalGame/Resources/ML/action_parity.json";
        const string ModelHash = "60b7539e885f2c0fe471a2d068389f43c79ec48e5956f3ef1163d902b5bed285";
        const string ParityHash = "624fa0074be4e14e45db1302a8b8291eaeb76a90a0974cf60211dd4947376ce5";
        const string DifficultyPref = "SquadDemoDifficulty";
        const int FramesPerSecond = 60;
        const float Step = 1f / FramesPerSecond;
        const int MainSeconds = 40, SmokeSeconds = 20;
        const int FirstEvaluationSeed = 29731001, SmokeSeed = 29731111;
        const int BootstrapSeed = 29731223, BootstrapDraws = 10000;
        const int MainWallSeconds = 20 * 60, SmokeWallSeconds = 5 * 60, InstalledWallSeconds = 90;

        static readonly MLActionSelector[][] Orders =
        {
            new[] { MLActionSelector.Utility, MLActionSelector.FireFirst, MLActionSelector.Learned },
            new[] { MLActionSelector.FireFirst, MLActionSelector.Learned, MLActionSelector.Utility },
            new[] { MLActionSelector.Learned, MLActionSelector.Utility, MLActionSelector.FireFirst },
            new[] { MLActionSelector.Utility, MLActionSelector.Learned, MLActionSelector.FireFirst },
            new[] { MLActionSelector.FireFirst, MLActionSelector.Utility, MLActionSelector.Learned },
            new[] { MLActionSelector.Learned, MLActionSelector.FireFirst, MLActionSelector.Utility },
        };

        sealed class Scenario
        {
            public int Seed;
            public BotSkill Skill;
            public BotGoal Goal;
        }

        sealed class Run
        {
            public Scenario Scenario;
            public MLActionSelector Selector;
            public int Triplet;
            public bool Substitute;
        }

        sealed class Row
        {
            public Run Run;
            public string Effective, End, Reason, StartSnapshot;
            public int Frames, Deaths, Objectives, Active, Decisions, Opportunities, Scored, Learned, Changed, Forced, Fallbacks, Unsupported;
            public float Elapsed, Dealt, Taken;
            public float Reward => MLReward.Squad(Dealt, Taken, Deaths);
            public bool Valid => IsMeasurementEnd(End) && Fallbacks == 0 && Effective == Label(Run.Selector);
        }

        static List<Run> plan;
        static readonly List<Row> Rows = new List<Row>();
        static readonly Dictionary<int, string> Snapshots = new Dictionary<int, string>();
        static MLTreeModel candidate;
        static GameSession game, oldGame;
        static SquadDemoDirector director;
        static MLPolicy policy;
        static Health[] guardHealth;
        static EnemyWeapon[] weapons;
        static Row live;
        static StreamWriter trace;
        static float traceStartTime;
        static int traceFrame;
        static bool running, smoke, installed, diagnostic, singleDecision, traceEnabled, sawPlay, applied;
        static MLActionDiagnostics diagnostics;
        static string branchControlPrefix;
        static string output;
        static int index;
        static double started;
        static float taken;
        static int deaths;
        static bool prevOptionsEnabled, prevBackground, hadDifficulty, prevLogging;
        static EnterPlayModeOptions prevOptions;
        static int prevCaptureFramerate, prevDifficulty;
        static float prevCaptureDt, prevFixedDt, prevMaxDelta, prevScale;
        static MLAiMode prevMode;

        public static void StartBatch(bool smokeRun, bool installedMode = false, bool diagnosticReplay = false, bool branchReplay = false)
        {
            try { Start(smokeRun, installedMode, diagnosticReplay, branchReplay); }
            catch (Exception e) { Debug.LogError("FAIL Action comparison: " + e); EditorApplication.Exit(1); }
        }

        public static void CheckFrozenParityBatch()
        {
            try { LoadCandidate(out _, out _); EditorApplication.Exit(0); }
            catch (Exception e) { Debug.LogError("FAIL frozen Action parity: " + e); EditorApplication.Exit(1); }
        }

        static MLTreeModel LoadCandidate(out int n, out double max)
        {
            byte[] modelBytes = File.ReadAllBytes(ModelPath), parityBytes = File.ReadAllBytes(ParityPath);
            if (Hash(modelBytes) != ModelHash || Hash(parityBytes) != ParityHash)
                throw new InvalidOperationException("Frozen Action model or parity fixture does not match its expected SHA-256.");
            var model = MLTreeModel.FromJson(System.Text.Encoding.UTF8.GetString(modelBytes));
            if (!MLPolicy.SupportsActionModel(model))
                throw new InvalidOperationException("Frozen candidate is not an enabled chosen_action model.");
            _ = new MLFeatureEncoder(model, MLCsv.ActionColumns);
            max = MLDataChecks.VerifyParity(model, System.Text.Encoding.UTF8.GetString(parityBytes), out n);
            Debug.Log("PASS frozen Action parity n=" + n + " max_err=" + Format(max) + " sha256=" + ModelHash);
            return model;
        }

        public static void Start(bool smokeRun, bool installedMode = false, bool diagnosticReplay = false, bool branchReplay = false)
        {
            if (running || EditorApplication.isPlayingOrWillChangePlaymode || BotRoundRunner.Active || MLTrialRunner.Active)
                throw new InvalidOperationException("Stop Play mode and any existing check before starting Action comparison.");
            if (!Application.isBatchMode && !EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
            candidate = LoadCandidate(out int parityRows, out double parityError);
            smoke = smokeRun;
            installed = installedMode;
            diagnostic = diagnosticReplay;
            singleDecision = branchReplay;
            branchControlPrefix = null;
            plan = singleDecision ? BuildBranchPlan() : installed ? BuildInstalledPlan() : BuildPlan(smoke);
            traceEnabled = smoke && !installed && Environment.GetCommandLineArgs().Contains("-actionComparisonTrace");
            string id = DateTime.UtcNow.ToString("yyyyMMddTHHmmss'Z'", CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N").Substring(0, 8);
            output = Path.Combine(ArtifactRoot, (singleDecision ? "single-decision-" : diagnostic ? "decision-diagnostic-" : installed ? "installed-" : smoke ? "smoke-" : "pilot-") + id);
            Directory.CreateDirectory(output);
            WriteManifest(parityRows, parityError);
            File.WriteAllText(Path.Combine(output, "rounds.csv"), CsvHeader + "\n");
            EditorSceneManager.OpenScene(ScenePath);

            Rows.Clear(); Snapshots.Clear();
            index = 0; live = null; sawPlay = applied = false;
            game = oldGame = null;
            prevOptionsEnabled = EditorSettings.enterPlayModeOptionsEnabled;
            prevOptions = EditorSettings.enterPlayModeOptions;
            prevMode = MLDataLogger.Mode;
            prevLogging = MLDataLogger.Enabled;
            EditorSettings.enterPlayModeOptionsEnabled = true;
            EditorSettings.enterPlayModeOptions = EnterPlayModeOptions.DisableDomainReload;
            started = EditorApplication.timeSinceStartup;
            running = true;
            Debug.Log("Action comparison started " + output);
            EditorApplication.update += Tick;
            EditorApplication.isPlaying = true;
        }

        static List<Run> BuildPlan(bool smokeRun)
        {
            var result = new List<Run>();
            for (int i = 0; i < (smokeRun ? 2 : Orders.Length); i++)
            {
                var scenario = new Scenario
                {
                    Seed = smokeRun ? SmokeSeed : FirstEvaluationSeed + i,
                    Skill = smokeRun ? BotSkill.Amateur : (BotSkill)(i / 2),
                    Goal = smokeRun ? BotGoal.Hunt : (BotGoal)(i % 2),
                };
                foreach (var selector in Orders[i])
                    result.Add(new Run { Scenario = scenario, Selector = selector, Triplet = i });
            }
            return result;
        }

        static List<Run> BuildInstalledPlan()
        {
            var scenario = new Scenario { Seed = SmokeSeed, Skill = BotSkill.Amateur, Goal = BotGoal.Hunt };
            return new List<Run> { new Run { Scenario = scenario, Selector = MLActionSelector.Learned } };
        }

        static List<Run> BuildBranchPlan()
        {
            var scenario = new Scenario { Seed = FirstEvaluationSeed, Skill = BotSkill.Pro, Goal = BotGoal.Objective };
            return new List<Run>
            {
                new Run { Scenario = scenario, Selector = MLActionSelector.Learned, Triplet = 0 },
                new Run { Scenario = scenario, Selector = MLActionSelector.Learned, Triplet = 1 },
                new Run { Scenario = scenario, Selector = MLActionSelector.Learned, Triplet = 2, Substitute = true },
            };
        }

        static int WallSeconds => installed ? InstalledWallSeconds : smoke || singleDecision ? SmokeWallSeconds : MainWallSeconds;

        static void ApplyEnvironment()
        {
            prevCaptureFramerate = Time.captureFramerate; prevCaptureDt = Time.captureDeltaTime;
            prevFixedDt = Time.fixedDeltaTime;
            prevMaxDelta = Time.maximumDeltaTime; prevScale = Time.timeScale;
            prevBackground = Application.runInBackground;
            hadDifficulty = PlayerPrefs.HasKey(DifficultyPref);
            prevDifficulty = PlayerPrefs.GetInt(DifficultyPref, (int)DemoDifficulty.Medium);
            applied = true;
            Application.runInBackground = true;
            if (!installed)
            {
                Time.captureFramerate = FramesPerSecond;
                Time.captureDeltaTime = Step;
                // Keep collision transforms on the same cadence after every fresh scene load.
                Time.fixedDeltaTime = Step;
                Time.maximumDeltaTime = .1f;
            }
            Time.timeScale = 1f;
            PlayerPrefs.SetInt(DifficultyPref, (int)DemoDifficulty.Medium);
        }

        static void Tick()
        {
            try
            {
                if (EditorApplication.timeSinceStartup - started >= WallSeconds)
                    throw new TimeoutException("Action comparison reached its wall-time cap.");
                if (!EditorApplication.isPlaying)
                {
                    if (sawPlay) throw new InvalidOperationException("Play mode ended before the comparison finished.");
                    return;
                }
                sawPlay = true;
                if (!applied) ApplyEnvironment();

                if (live == null)
                {
                    var current = GameSession.Instance;
                    if (current == null || current == oldGame) return;
                    StartRound(current, plan[index]);
                    return;
                }

                Capture();
                TraceFrame();
                diagnostics?.Capture(director.ComparisonFrames, taken, deaths);
                if (policy.Fallbacks > 0)
                {
                    Record("InvalidPolicy", policy.FirstFallbackReason);
                    throw new InvalidOperationException("Learned action fallback: " + policy.FirstFallbackReason);
                }
                if (director.ComparisonEnd == null) return;
                string end = director.ComparisonEnd;
                if (singleDecision && IsMeasurementEnd(end))
                {
                    live.End = end;
                    live.Reason = director.ComparisonEndReason;
                    VerifyBranchRun();
                }
                if (IsMeasurementEnd(end) && (smoke && live.Active == 0
                    || live.Run.Selector == MLActionSelector.Learned && live.Learned != live.Decisions))
                    Record("InvalidPolicy", "Requested policy did not run for the measured round");
                else
                    Record(end, director.ComparisonEndReason);
                if (!Rows[Rows.Count - 1].Valid)
                    throw new InvalidOperationException("Round invalid: " + Rows[Rows.Count - 1].Reason);
                index++;
                if (index == plan.Count)
                {
                    if (installed) VerifyInstalledMode();
                    else if (smoke) VerifySmokeReplay();
                    Finish(null);
                    return;
                }
                oldGame = game;
                UnityEngine.Random.InitState(plan[index].Scenario.Seed);
                game.Restart();
            }
            catch (Exception e) { Finish(e.ToString()); }
        }

        static void StartRound(GameSession current, Run run)
        {
            game = current;
            director = UnityEngine.Object.FindFirstObjectByType<SquadDemoDirector>();
            if (director == null || game.State != RoundState.Briefing)
                throw new InvalidOperationException("Action comparison requires the demo director in a fresh scene briefing.");

            if (installed && MLDataLogger.Mode != MLAiMode.UtilityAI)
                throw new InvalidOperationException("Default policy was not Utility AI at normal Play startup.");
            MLDataLogger.Enabled = false;
            MLDataLogger.Mode = run.Selector == MLActionSelector.Learned ? MLAiMode.MLAction : MLAiMode.UtilityAI;
            UnityEngine.Random.InitState(run.Scenario.Seed);
            var rng = new System.Random(run.Scenario.Seed);
            var profile = BotProfiles.Sample(run.Scenario.Skill, rng);

            live = new Row { Run = run };
            taken = 0f; deaths = 0;
            MLActionSelector? explicitSelector = installed ? null : run.Selector;
            policy = director.BeginBotEvaluation(game, explicitSelector, installed ? null : candidate, profile, run.Scenario.Goal,
                run.Scenario.Seed, smoke ? SmokeSeconds : MainSeconds, installed ? 0f : Step);
            guardHealth = director.Guards.Select(g => g.GetComponent<TargetDummy>().health).ToArray();
            weapons = director.Guards.Select(g => g.GetComponent<EnemyWeapon>()).ToArray();
            foreach (var health in guardHealth)
            {
                health.Damaged += OnGuardDamaged;
                health.Died += OnGuardDied;
            }

            var bot = director.Bot;
            if (guardHealth.Length == 0 || !director.Manual || bot == null || !bot.enabled || !game.player.BotDriven
                || game.player.health.invulnerable || director.Tactician.Difficulty != DemoDifficulty.Medium
                || !policy.UsesUtilityStrategy || director.Tactician.ScoreOverride != null || policy.ComparisonSelector != explicitSelector)
                throw new InvalidOperationException("Action comparison scene setup invariant failed.");
            live.StartSnapshot = Snapshot(game, director, bot);
            live.Effective = run.Selector == MLActionSelector.Learned && policy.ActionMissing ? "UtilityFallback" : Label(run.Selector);
            if (live.Effective == "UtilityFallback")
            {
                Record("InvalidPolicy", "Frozen Action model missing or disabled at runtime");
                throw new InvalidOperationException("Frozen Action model missing or disabled at runtime.");
            }
            if (Snapshots.TryGetValue(run.Scenario.Seed, out string prior) && prior != live.StartSnapshot)
                throw new InvalidOperationException("Initial state differs across policies for seed " + run.Scenario.Seed);
            Snapshots[run.Scenario.Seed] = live.StartSnapshot;
            if (diagnostic)
            {
                diagnostics = new MLActionDiagnostics(output, index, game, director, policy, guardHealth, weapons);
                if (singleDecision) diagnostics.EnableBranch(run.Substitute, branchControlPrefix);
                diagnostics.Capture(0, taken, deaths);
            }
            if (traceEnabled)
            {
                trace = File.CreateText(Path.Combine(output, "trace-" + index + ".csv"));
                trace.WriteLine("frame,time,level_time,round_time,fixed_time,fixed_delta,auto_sync,random,player_pose,camera_pose,pitch,player_health,player_ammo,player_shots,bot_intent,play,play_held,think_at_relative,contact_version,contact,policy_selections,guard0,guard1,guard2");
                traceStartTime = Time.time;
                traceFrame = -1;
                TraceFrame();
            }
        }

        static void VerifyBranchRun()
        {
            diagnostics.VerifyBranchEnd();
            if (branchControlPrefix == null) branchControlPrefix = diagnostics.BranchPrefix;
            if (index == 1 && ReplaySignature(live) != ReplaySignature(Rows[0]))
                throw new InvalidOperationException("A/A control results differ.");
        }

        static readonly System.Reflection.FieldInfo ThinkAt = typeof(SquadTactician).GetField("thinkAt",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);

        static void TraceFrame()
        {
            if (trace == null || director.ComparisonFrames == traceFrame) return;
            traceFrame = director.ComparisonFrames;
            var player = game.player;
            var squad = director.Tactician;
            var fields = new List<string>
            {
                Values(traceFrame, Time.time, Time.timeSinceLevelLoad, game.Elapsed, Time.fixedTime, Time.fixedDeltaTime,
                    Physics.autoSyncTransforms),
                Csv(JsonUtility.ToJson(UnityEngine.Random.state)), Csv(Pose(player.transform)), Csv(Pose(player.viewCamera.transform)),
                Values(player.Pitch, player.health.Current, player.rifle.Ammo, game.ShotsFired, director.Bot.Intent, squad.CurrentPlay,
                    squad.Held, (float)ThinkAt.GetValue(squad) - traceStartTime, squad.ContactVersion),
                Csv(Point(squad.SharedTarget)), Values(policy.Decisions),
            };
            for (int i = 0; i < director.Guards.Count; i++)
            {
                var guard = director.Guards[i];
                var target = guard.GetComponent<TargetDummy>();
                var p = guard.GetComponent<GuardPerception>();
                var members = squad.LastSnapshot.Members;
                var m = members == null ? default : members[i];
                fields.Add(Csv(Values(guard.Id, Pose(guard.transform), Pose(target.body), guard.Role, guard.CurrentAction,
                    guard.Ammo, target.health.Current, guard.LastDemoDecision.AvailMove, guard.LastDemoDecision.AvailFire,
                    guard.LastDemoDecision.AvailReload, guard.LastDemoDecision.Forced, p != null && p.CanSeeTarget,
                    p != null ? p.Awareness : -1f, guard.DemoDestination.HasValue ? Point(guard.DemoDestination.Value) : "",
                    m.Alive, m.HasClearShot, m.CanCover, m.NeedsCover, m.SeesPlayer, m.Ammo, m.Health,
                    m.Flank.HasValue ? Point(m.Flank.Value) : "")));
            }
            trace.WriteLine(string.Join(",", fields));
        }

        static string Point(Vector3 p) => Values(p.x, p.y, p.z);

        static string Snapshot(GameSession current, SquadDemoDirector dir, PlayerBot bot)
        {
            var player = current.player;
            var b = bot.Profile;
            var snapshot = new List<string>
            {
                Values(current.Elapsed, current.Remaining, current.Completed, current.TargetsDown, current.ShotsFired,
                    dir.Tactician.Difficulty, dir.Tactician.CurrentPlay, b.Skill, bot.Goal, b.ReactionSeconds,
                    b.AimErrorDegrees, b.Overshoot, b.TurnSpeedDegrees, b.BurstShots, b.BurstPause, b.ReloadBelow,
                    b.CoverChance, b.PeekSeconds, b.Aggression, b.MemorySeconds, player.health.Current, player.health.maximum,
                    player.rifle.Ammo, player.rifle.Reserve, player.rifle.IsReloading, Pose(player.transform)),
            };
            foreach (var guard in dir.Guards)
            {
                var target = guard.GetComponent<TargetDummy>();
                var weapon = guard.GetComponent<EnemyWeapon>();
                snapshot.Add(Values(guard.Id, target.health.Current, target.health.maximum, guard.Role, guard.Signal,
                    weapon.Ammo, weapon.Reserve, weapon.IsReloading, Pose(guard.transform), Pose(target.body)));
            }
            return string.Join("|", snapshot);
        }

        static string Pose(Transform transform)
        {
            var p = transform.position;
            var r = transform.rotation;
            return Values(p.x, p.y, p.z, r.x, r.y, r.z, r.w);
        }

        static void OnGuardDamaged(float amount) { taken += amount; }
        static void OnGuardDied() { deaths++; }

        static void Unhook()
        {
            diagnostics?.Dispose();
            diagnostics = null;
            if (trace != null)
            {
                trace.Dispose();
                trace = null;
            }
            if (guardHealth == null) return;
            foreach (var health in guardHealth)
            {
                if (health == null) continue;
                health.Damaged -= OnGuardDamaged;
                health.Died -= OnGuardDied;
            }
            guardHealth = null;
            weapons = null;
        }

        static void Capture()
        {
            live.Dealt = weapons.Sum(w => w.DamageDealt);
            live.Taken = taken;
            live.Deaths = deaths;
            live.Objectives = game.Completed;
            live.Elapsed = game.Elapsed;
            live.Frames = director.ComparisonFrames;
            live.Active = policy.ActiveFrames;
            live.Decisions = policy.Decisions;
            live.Opportunities = policy.ChoiceOpportunities;
            live.Scored = policy.ScoredOptions;
            live.Learned = policy.LearnedChoices;
            live.Changed = policy.DifferentFromUtility;
            live.Forced = policy.ForcedFrames;
            live.Fallbacks = policy.Fallbacks;
            live.Unsupported = policy.UnsupportedOptions;
            if (live.Fallbacks > 0) live.Effective = "MLActionWithUtilityFallback";
        }

        static string Label(MLActionSelector selector) => selector == MLActionSelector.Learned ? "MLAction" : selector.ToString();

        static bool IsMeasurementEnd(string end) =>
            end == "HorizonReached" || end == "Won" || end == "Lost" || end == "MissionTimeout";

        const string CsvHeader = "triplet,seed,bot_skill,bot_goal,requested_policy,effective_policy,end,end_reason,valid,frames,game_elapsed_s,dealt,taken,guard_deaths,objectives,reward,active_guard_frames,selections,multi_option_selections,options_scored,learned_selections,choices_different_from_utility,forced_frames,fallbacks,unsupported_options,start_snapshot";

        static void Record(string end, string reason)
        {
            live.End = end;
            live.Reason = reason;
            var r = live;
            var s = r.Run.Scenario;
            var row = Values(r.Run.Triplet, s.Seed, s.Skill, s.Goal, Label(r.Run.Selector), r.Effective, r.End, Csv(r.Reason),
                r.Valid ? 1 : 0, r.Frames, r.Elapsed, r.Dealt, r.Taken, r.Deaths, r.Objectives, r.Reward,
                r.Active, r.Decisions, r.Opportunities, r.Scored, r.Learned, r.Changed, r.Forced, r.Fallbacks, r.Unsupported, Csv(r.StartSnapshot));
            File.AppendAllText(Path.Combine(output, "rounds.csv"), row + "\n");
            Rows.Add(r);
            live = null;
            Unhook();
            Debug.Log("Action comparison " + Rows.Count + "/" + plan.Count + " " + r.Run.Selector + " seed=" + s.Seed
                + " end=" + end + " reward=" + Format(r.Reward) + " score_options=" + r.Scored + " fallbacks=" + r.Fallbacks);
        }

        static string Csv(string value) => "\"" + (value ?? "").Replace("\"", "\"\"") + "\"";
        static string Format(double value) => value.ToString("G17", CultureInfo.InvariantCulture);
        static string Values(params object[] values) => string.Join(",", values.Select(v =>
            v is float f ? f.ToString("R", CultureInfo.InvariantCulture) : Convert.ToString(v, CultureInfo.InvariantCulture)));

        static string Hash(byte[] bytes)
        {
            using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
        }

        static string SourceFingerprint()
        {
            var paths = Directory.EnumerateFiles("Assets/TacticalGame/Scripts", "*.cs", SearchOption.AllDirectories)
                .Concat(diagnostic ? new[] { "Assets/TacticalGame/Editor/MLActionDiagnostics.cs" } : Array.Empty<string>())
                .Concat(new[] { "Assets/TacticalGame/Editor/MLActionComparison.cs", "Assets/TacticalGame/Editor/MLDataChecks.cs",
                    "ProjectSettings/ProjectSettings.asset", "ProjectSettings/TimeManager.asset", "Packages/manifest.json" });
            var index = paths.OrderBy(p => p, StringComparer.Ordinal).Select(p => p + " " + Hash(File.ReadAllBytes(p)));
            return Hash(System.Text.Encoding.UTF8.GetBytes(string.Join("\n", index)));
        }

        static void WriteManifest(int parityRows, double parityError)
        {
            var lines = new List<string>
            {
                "experiment=action-selector-pilot-v1",
                "mode=" + (singleDecision ? "post-pilot-single-decision" : diagnostic ? "post-pilot-decision-diagnostic" : installed ? "installed-mode-smoke" : smoke ? "repeatability-smoke" : "pilot"),
                "unity=" + Application.unityVersion,
                "scene=" + ScenePath,
                "scene_sha256=" + Hash(File.ReadAllBytes(ScenePath)),
                "source_index_sha256=" + SourceFingerprint(),
                "model=" + ModelPath,
                "model_sha256=" + ModelHash,
                "parity=" + ParityPath,
                "parity_sha256=" + ParityHash,
                "parity_rows=" + parityRows,
                "parity_max_error=" + Format(parityError),
                "difficulty=Medium",
                "time_scale=1",
                "capture_framerate=" + (installed ? "ordinary" : FramesPerSecond.ToString(CultureInfo.InvariantCulture)),
                "step_s=" + (installed ? "ordinary" : Format(Step)),
                "physics_fixed_step_s=" + (installed ? "ordinary" : Format(Step)),
                "horizon_s=" + (smoke ? SmokeSeconds : MainSeconds),
                "wall_cap_s=" + WallSeconds,
                "trace=" + traceEnabled,
                "decision_diagnostics=" + diagnostic,
                "strategy=Utility",
                "fire_first=legal Fire else Utility",
                "hold_s=" + Format(MLExplore.HoldSeconds),
                "hold_interruptions=hard-rule,illegal-held-action",
                "reward=dealt - 0.5 * taken - 50 * guard_deaths",
                "bootstrap_draws=" + BootstrapDraws,
                "bootstrap_seed=" + BootstrapSeed,
                "triplet,seed,bot_skill,bot_goal,requested_policy",
            };
            lines.AddRange(plan.Select(r => Values(r.Triplet, r.Scenario.Seed, r.Scenario.Skill, r.Scenario.Goal, Label(r.Selector))));
            if (singleDecision)
                lines.Add("single_decision=control A/A then replace ML Hold with legal Utility Investigate at seed=29731001,decision=4,frame=181,guard=03");
            File.WriteAllLines(Path.Combine(output, "manifest.txt"), lines);
        }

        static bool LearnedScoredMultipleOptions(Row r) => r.Run.Selector == MLActionSelector.Learned && r.Valid
            && r.Opportunities > 0 && r.Learned > 0 && r.Scored > r.Learned;

        static void VerifyInstalledMode()
        {
            if (Rows.Count != 1 || !LearnedScoredMultipleOptions(Rows[0]))
                throw new InvalidOperationException("Installed MLAction did not exercise a learned choice among multiple legal options.");
        }

        static void VerifySmokeReplay()
        {
            if (!Rows.Any(LearnedScoredMultipleOptions))
                throw new InvalidOperationException("Smoke did not exercise a learned choice among multiple legal options.");
            foreach (MLActionSelector selector in Enum.GetValues(typeof(MLActionSelector)))
            {
                var pair = Rows.Where(r => r.Run.Selector == selector).ToArray();
                if (pair.Length != 2 || !pair.All(r => r.Valid))
                    throw new InvalidOperationException("Smoke requires two valid replays for " + Label(selector));
                string first = ReplaySignature(pair[0]);
                string second = ReplaySignature(pair[1]);
                if (first != second)
                    throw new InvalidOperationException("Smoke same-seed replay differs for " + Label(selector)
                        + " (end/reason/frames/elapsed/dealt/taken/deaths/objectives/active/selections/opportunities/scored/learned/changed/forced) "
                        + first + " vs " + second);
            }
        }

        static string ReplaySignature(Row r) => Values(r.End, r.Reason, r.Frames, r.Elapsed, r.Dealt, r.Taken, r.Deaths,
            r.Objectives, r.Active, r.Decisions, r.Opportunities, r.Scored, r.Learned, r.Changed, r.Forced);

        static List<Row[]> ValidTriplets(IEnumerable<Row> rows)
        {
            return rows.GroupBy(r => r.Run.Triplet)
                .Where(g => g.Count() == 3 && g.Select(r => r.Run.Selector).Distinct().Count() == 3 && g.All(r => r.Valid))
                .Select(g => g.OrderBy(r => r.Run.Selector).ToArray()).ToList();
        }

        static List<string> Summary(string failure)
        {
            var lines = new List<string>
            {
                failure == null ? "DONE" : "INTERRUPTED " + failure,
                "Wall seconds " + Format(EditorApplication.timeSinceStartup - started),
                "Valid rows " + Rows.Count(r => r.Valid) + "/" + plan.Count,
            };
            foreach (MLActionSelector selector in Enum.GetValues(typeof(MLActionSelector)))
            {
                var rows = Rows.Where(r => r.Run.Selector == selector && r.Valid).ToArray();
                lines.Add(Label(selector) + " valid=" + rows.Length
                    + " ends=" + string.Join(",", rows.GroupBy(r => r.End).Select(g => g.Key + "=" + g.Count()))
                    + " dealt_mean=" + Format(MLStats.Mean(rows.Select(r => (double)r.Dealt).ToArray()))
                    + " taken_mean=" + Format(MLStats.Mean(rows.Select(r => (double)r.Taken).ToArray()))
                    + " deaths_mean=" + Format(MLStats.Mean(rows.Select(r => (double)r.Deaths).ToArray()))
                    + " reward_mean=" + Format(MLStats.Mean(rows.Select(r => (double)r.Reward).ToArray()))
                    + " learned=" + rows.Sum(r => r.Learned) + " multi_option=" + rows.Sum(r => r.Opportunities)
                    + " different_from_utility=" + rows.Sum(r => r.Changed));
            }
            if (installed)
            {
                lines.Add(failure == null ? "Utility default verified. Installed MLAction scored legal choices with Utility strategy."
                    : "Installed MLAction check did not pass.");
                return lines;
            }
            if (smoke)
            {
                lines.Add(failure == null ? "Same-seed replay matched for all three policies." : "Same-seed replay check did not pass.");
                return lines;
            }

            if (diagnostic)
            {
                lines.Add(singleDecision
                    ? "One-decision diagnostic on previously evaluated seed 29731001."
                    : "Diagnostic replay of the six previously evaluated seeds.");
                return lines;
            }

            var triplets = ValidTriplets(Rows);
            lines.Add("Complete matched seed triplets " + triplets.Count + "/" + Orders.Length);
            lines.Add("Pilot at a 40-second common horizon. Paired reward differences and exploratory percentile intervals.");
            if (!triplets.Any(t => LearnedScoredMultipleOptions(t[2])))
            {
                lines.Add("No complete triplet exercised the learned policy on a multi-option decision.");
                return lines;
            }
            if (triplets.Count < 2) return lines;
            for (int baseline = 0; baseline < 2; baseline++)
            {
                double[] a = triplets.Select(t => (double)t[2].Reward).ToArray();
                double[] b = triplets.Select(t => (double)t[baseline].Reward).ToArray();
                MLStats.BootstrapDiffCI(a, b, BootstrapDraws, BootstrapSeed, out double lo, out double hi);
                lines.Add("MLAction minus " + Label(triplets[0][baseline].Run.Selector) + " mean=" + Format(MLStats.Mean(a) - MLStats.Mean(b))
                    + " paired_95_percent_interval=[" + Format(lo) + "," + Format(hi) + "]");
            }
            return lines;
        }

        static void Finish(string failure)
        {
            EditorApplication.update -= Tick;
            running = false;
            try
            {
                if (live != null) Record("Interrupted", failure);
                var summary = Summary(failure);
                File.WriteAllLines(Path.Combine(output, "summary.txt"), summary);
                Debug.Log(string.Join("\n", summary));
            }
            catch (Exception e) { failure = e.ToString(); }
            finally
            {
                Unhook();
                if (game != null && game.State == RoundState.Playing) game.Pause();
                if (applied)
                {
                    if (hadDifficulty) PlayerPrefs.SetInt(DifficultyPref, prevDifficulty);
                    else PlayerPrefs.DeleteKey(DifficultyPref);
                    Application.runInBackground = prevBackground;
                    if (!installed)
                    {
                        Time.captureFramerate = prevCaptureFramerate;
                        Time.captureDeltaTime = prevCaptureDt;
                        Time.fixedDeltaTime = prevFixedDt;
                        Time.maximumDeltaTime = prevMaxDelta;
                    }
                    Time.timeScale = prevScale;
                }
                EditorApplication.isPlaying = false;
                EditorSettings.enterPlayModeOptionsEnabled = prevOptionsEnabled;
                EditorSettings.enterPlayModeOptions = prevOptions;
                MLDataLogger.Mode = prevMode;
                MLDataLogger.Enabled = prevLogging;
                if (failure != null) Debug.LogError("FAIL Action comparison: " + failure);
                if (Application.isBatchMode) EditorApplication.delayCall += () => EditorApplication.Exit(failure == null ? 0 : 1);
            }
        }

        public static void CheckLogic()
        {
            var full = BuildPlan(false);
            Require(full.Count == 18 && full.Select(r => r.Scenario.Seed).Distinct().Count() == 6
                && full.Select(r => (r.Scenario.Skill, r.Scenario.Goal)).Distinct().Count() == 6, "balanced independent seed triplets");
            foreach (var g in full.GroupBy(r => r.Triplet))
                Require(g.Select(r => r.Scenario.Seed).Distinct().Count() == 1 && g.Select(r => r.Selector).Distinct().Count() == 3,
                    "three distinct policies share the same seed");
            var rows = full.Take(3).Select(r => new Row { Run = r, Effective = Label(r.Selector), End = "HorizonReached" }).ToArray();
            rows[0].End = "Lost";
            rows[1].End = "Won";
            Require(ValidTriplets(rows).Count == 1, "early terminal rows remain in paired evaluation");
            rows[1].End = "Interrupted";
            Require(ValidTriplets(rows).Count == 0, "interruption invalidates its pair");
            rows[1].End = "MissionTimeout";
            rows[2].Fallbacks = 1;
            Require(ValidTriplets(rows).Count == 0, "learned fallback invalidates its pair");
            rows[2].Fallbacks = 0;
            rows[2].Effective = "UtilityFallback";
            Require(ValidTriplets(rows).Count == 0, "missing model cannot masquerade as ML");
            Require(!MLPolicy.SupportsActionModel(null), "null action model unavailable");
            Require(MLPolicy.HasFrozenTrainingSupport(EnemyAction.Flank) && !MLPolicy.HasFrozenTrainingSupport(EnemyAction.Support),
                "frozen candidate rejects actions outside training support");
            var d = new UtilityEnemyController.DemoDecision { UtilityChoice = EnemyAction.Investigate, AvailFire = true };
            Require(MLPolicy.FireFirst(d) == EnemyAction.Fire, "Fire-first chooses legal Fire");
            var commit = new MLActionCommit { Action = EnemyAction.Fire, Until = 3f };
            Require(MLPolicy.KeepCommit(d, commit, 2.99f) && !MLPolicy.KeepCommit(d, commit, 3f), "common commitment expires at 3 seconds");
            d.Forced = true;
            Require(MLPolicy.FireFirst(d) == d.UtilityChoice && !MLPolicy.KeepCommit(d, commit, 1f), "forced rule supersedes selection and hold");
            d.Forced = d.AvailFire = false;
            Require(MLPolicy.FireFirst(d) == d.UtilityChoice && !MLPolicy.KeepCommit(d, commit, 1f), "illegal Fire clears hold and falls back");
        }

        static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException("Action comparison logic: " + message);
        }
    }
}
