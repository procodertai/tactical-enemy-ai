using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace TacticalGame.Editor
{
    // Matched player-bot playthroughs of both built-in missions, with the same live coordination in both arms.
    public static class RegularMissionMLComparison
    {
        const string ArtifactRoot = "Artifacts/regular-mission-ml";
        const int FramesPerSecond = 60;
        const float Step = 1f / FramesPerSecond;
        const int SmokeSeed = 29321001;
        const int FullSeed = 29322001;
        const int BootstrapSeed = 29323001, BootstrapDraws = 10000;
        static readonly string[] Maps = { "Substation", "RailDepot" };
        static readonly BotSkill[] Skills = { BotSkill.Pro, BotSkill.Amateur, BotSkill.Casual };
        static readonly BotGoal[] Goals = { BotGoal.Objective, BotGoal.Hunt };
        static readonly List<Run> Plan = new List<Run>();
        static readonly List<Row> Rows = new List<Row>();
        static readonly Dictionary<string, string> Starts = new Dictionary<string, string>(StringComparer.Ordinal);
        static string output, model;
        static GameSession game, previousGame;
        static UtilityEnemyController[] guards;
        static EnemyWeapon[] weapons;
        static Health[] guardHealth;
        static int runIndex, firstFrame, maxFrames, lastFrame, checkedFrames;
        static int seedBase, pairsPerMap, horizonSeconds;
        static double started, wallSeconds;
        static float guardDamage, playerDamage;
        static bool running, smoke, seenPlay, waiting, previousOptionsEnabled, previousBackground;
        static int previousCaptureRate, previousTargetRate;
        static float previousDelta, previousFixed, previousMaximumDelta, previousScale;
        static EnterPlayModeOptions previousOptions;
        static UnityEngine.Random.State previousRandom;
        static string startSignature;

        struct Run
        {
            public string Map;
            public int Seed, Repeat;
            public BotSkill Skill;
            public BotGoal Goal;
            public bool Learned;
            public string Key => Map + ":" + Seed;
            public string Mode => Learned ? "Learned" : "Utility";
        }

        sealed class Row
        {
            public Run Run;
            public string End, Start;
            public int Frames, Terminals, Survivors, Decisions, ModelDecisions, Overrides, Fallbacks, Blocked, Sightings, ClaimConflicts;
            public float Elapsed, PlayerHealth, TeamHealth, GuardDamage, PlayerDamage, WeaponDamage;
            public double DecisionMilliseconds;
            public bool Extracted => End == "Extracted";
        }

        [MenuItem("Tactical Game/AI Evaluation/Run regular-mission ML comparison")]
        public static void RunFull() => Start(false, false);

        public static void RunBatch() => Start(true, false);

        public static void RunSmokeBatch() => Start(true, true);

        static void Start(bool batch, bool smokeRun)
        {
            if (running || EditorApplication.isPlayingOrWillChangePlaymode)
            {
                if (!batch) throw new InvalidOperationException("Stop Play mode before starting the comparison.");
                Debug.LogError("Stop Play mode before starting the comparison.");
                EditorApplication.Exit(1);
                return;
            }
            if (!batch && !EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
            try { Configure(smokeRun); }
            catch (Exception error)
            {
                Debug.LogException(error);
                if (batch) EditorApplication.Exit(1);
            }
        }

        static void Configure(bool smokeRun)
        {
            smoke = smokeRun;
            seedBase = IntArgument("-missionMlSeed", smoke ? SmokeSeed : FullSeed, 1, int.MaxValue - 20000);
            pairsPerMap = IntArgument("-missionMlPairsPerMap", smoke ? 1 : 12, 1, 1000);
            horizonSeconds = IntArgument("-missionMlHorizonSeconds", smoke ? 45 : 0, 0, 3600);
            wallSeconds = IntArgument("-missionMlWallSeconds", smoke ? 180 : 900, 1, 7200);
            if (!RegularMissionActionPolicy.ModelAvailable)
                throw new InvalidOperationException("A regular-mission action model must be loaded for the comparison.");
            model = RegularMissionActionPolicy.ModelId;
            Plan.Clear();
            Starts.Clear();
            Rows.Clear();
            for (int m = 0; m < Maps.Length; m++)
            for (int i = 0; i < pairsPerMap; i++)
            {
                var arm = new Run
                {
                    Map = Maps[m], Seed = seedBase + m * 10000 + i,
                    Skill = Skills[(i + m) % Skills.Length], Goal = Goals[(i / Skills.Length + m) % Goals.Length],
                    Learned = (i + m) % 2 != 0
                };
                int repeats = smoke ? 2 : 1;
                for (int r = 0; r < repeats; r++)
                {
                    arm.Repeat = r;
                    Plan.Add(arm);
                    arm.Learned = !arm.Learned;
                    Plan.Add(arm);
                    arm.Learned = !arm.Learned;
                }
            }

            output = Path.Combine(ArtifactRoot, (smoke ? "smoke-" : "comparison-")
                + DateTime.UtcNow.ToString("yyyyMMddTHHmmssZ", CultureInfo.InvariantCulture)
                + "-" + System.Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(output);
            WriteManifest();

            EditorSceneManager.OpenScene(ScenePath(Plan[0].Map));
            previousOptionsEnabled = EditorSettings.enterPlayModeOptionsEnabled;
            previousOptions = EditorSettings.enterPlayModeOptions;
            previousBackground = Application.runInBackground;
            previousCaptureRate = Time.captureFramerate;
            previousTargetRate = Application.targetFrameRate;
            previousDelta = Time.captureDeltaTime;
            previousFixed = Time.fixedDeltaTime;
            previousMaximumDelta = Time.maximumDeltaTime;
            previousScale = Time.timeScale;
            previousRandom = UnityEngine.Random.state;
            EditorSettings.enterPlayModeOptionsEnabled = true;
            EditorSettings.enterPlayModeOptions = EnterPlayModeOptions.DisableDomainReload;
            Application.runInBackground = true;

            runIndex = 0;
            game = previousGame = null;
            started = EditorApplication.timeSinceStartup;
            running = waiting = true;
            seenPlay = false;
            EditorApplication.update += Tick;
            EditorApplication.isPlaying = true;
        }

        static string ScenePath(string map) => "Assets/TacticalGame/Scenes/" + map + ".unity";

        static int IntArgument(string name, int fallback, int min, int max)
        {
            string[] args = Environment.GetCommandLineArgs();
            int index = Array.IndexOf(args, name);
            if (index < 0) return fallback;
            if (index + 1 >= args.Length || !int.TryParse(args[index + 1], NumberStyles.None, CultureInfo.InvariantCulture, out int value)
                || value < min || value > max)
                throw new ArgumentException(name + " must be an integer in [" + min + ", " + max + "].");
            return value;
        }

        static void Tick()
        {
            try
            {
                if (EditorApplication.timeSinceStartup - started > wallSeconds)
                    throw new TimeoutException("The regular-mission comparison exceeded its wall-time limit.");
                if (!EditorApplication.isPlaying)
                {
                    if (seenPlay) throw new InvalidOperationException("Play mode ended before the comparison finished.");
                    return;
                }
                seenPlay = true;
                if (waiting)
                {
                    var active = GameSession.Instance;
                    if (active == null || active == previousGame || active.State != RoundState.Briefing) return;
                    if (active.squadCoordinator != null && active.squadCoordinator.MemberCount != active.targets.Length) return;
                    Setup(active, Plan[runIndex]);
                    return;
                }
                if (Time.frameCount == lastFrame) return;
                lastFrame = Time.frameCount;
                if (game == null || GameSession.Instance != game)
                    throw new InvalidOperationException("The mission changed during the comparison.");
                if (game.State == RoundState.Paused)
                    throw new InvalidOperationException("The mission paused during the comparison.");
                int elapsedFrames = Time.frameCount - firstFrame;
                if (Time.deltaTime > 0f)
                {
                    if (Mathf.Abs(Time.deltaTime - Step) > .000001f)
                        throw new InvalidOperationException("Unexpected simulation frame step " + F(Time.deltaTime));
                    checkedFrames++;
                }
                if (game.State == RoundState.Won) Record("Extracted", elapsedFrames);
                else if (game.State == RoundState.Lost)
                    Record(game.Remaining <= 0f ? "MissionTimeout" : "PlayerDefeated", elapsedFrames);
                else if (maxFrames > 0 && elapsedFrames >= maxFrames) Record("Horizon", elapsedFrames);
            }
            catch (Exception error) { Finish(error); }
        }

        static void Setup(GameSession active, Run arm)
        {
            game = active;
            if (SceneManager.GetActiveScene().path != ScenePath(arm.Map) || !game.useUtilitySquad ||
                game.squadCoordinator == null || game.targets.Length == 0 || game.player.health.invulnerable ||
                game.GetComponent<SquadDemoDirector>() != null)
                throw new InvalidOperationException("The comparison requires the untouched regular mission and a vulnerable player.");
            if (game.squadCoordinator.MemberCount != game.targets.Length)
                throw new InvalidOperationException("The coordinator has not registered every guard.");

            Time.captureFramerate = FramesPerSecond;
            Time.captureDeltaTime = Step;
            Time.fixedDeltaTime = Step;
            Time.maximumDeltaTime = Step;
            Time.timeScale = 1f;
            Application.targetFrameRate = -1;
            UnityEngine.Random.InitState(arm.Seed);

            guards = game.targets.Select(guard => guard.GetComponent<UtilityEnemyController>()).ToArray();
            weapons = game.targets.Select(guard => guard.GetComponent<EnemyWeapon>()).ToArray();
            if (guards.Any(guard => guard == null || !guard.enabled) || weapons.Any(weapon => weapon == null))
                throw new InvalidOperationException("Every guard must use the regular Utility controller and weapon.");

            game.SetAiMode(GuardAiMode.Squad);
            game.UseLearnedMissionActions = arm.Learned;
            if (!game.squadCoordinator.CoordinationEnabled || game.UseLearnedMissionActions != arm.Learned)
                throw new InvalidOperationException("The mission did not activate the requested policy and squad coordination.");

            if (game.player.TryGetComponent<PlayerBot>(out _))
                throw new InvalidOperationException("The authored scene already has a PlayerBot.");
            var bot = game.player.gameObject.AddComponent<PlayerBot>();
            bot.Configure(BotProfiles.Sample(arm.Skill, new System.Random(arm.Seed)), arm.Goal, arm.Seed);
            if (!bot.isActiveAndEnabled || !game.player.BotDriven || !bot.Configured)
                throw new InvalidOperationException("The same player bot must drive both arms.");

            Physics.SyncTransforms();
            startSignature = Snapshot(arm, bot);
            if (Starts.TryGetValue(arm.Key, out string prior) && prior != startSignature)
                throw new InvalidOperationException("The starting snapshots differ for " + arm.Key + ".");
            Starts[arm.Key] = startSignature;

            guardDamage = playerDamage = 0f;
            guardHealth = game.targets.Select(guard => guard.health).ToArray();
            foreach (var health in guardHealth) health.Damaged += GuardDamaged;
            game.player.health.Damaged += PlayerDamaged;
            maxFrames = horizonSeconds * FramesPerSecond;
            firstFrame = lastFrame = Time.frameCount;
            checkedFrames = 0;
            game.Begin();
            if (game.State != RoundState.Playing || !game.squadCoordinator.CoordinationEnabled)
                throw new InvalidOperationException("The mission failed to start in Squad mode.");
            waiting = false;
        }

        static string Snapshot(Run arm, PlayerBot bot)
        {
            var player = game.player;
            var profile = bot.Profile;
            var parts = new List<string>
            {
                arm.Key, Values(bot.Goal, profile.Skill, profile.ReactionSeconds, profile.AimErrorDegrees,
                    profile.Overshoot, profile.TurnSpeedDegrees, profile.BurstShots, profile.BurstPause,
                    profile.ReloadBelow, profile.CoverChance, profile.PeekSeconds, profile.Aggression, profile.MemorySeconds),
                JsonUtility.ToJson(UnityEngine.Random.state),
                F(game.Elapsed), F(game.Remaining), game.Completed.ToString(CultureInfo.InvariantCulture),
                Pose(player.transform), Pose(player.viewCamera.transform), F(player.health.Current),
                player.rifle.Ammo.ToString(CultureInfo.InvariantCulture), player.rifle.Reserve.ToString(CultureInfo.InvariantCulture)
            };
            for (int i = 0; i < game.targets.Length; i++)
            {
                var guard = game.targets[i];
                parts.Add(string.Join(";", guard.EnemyId, game.squadCoordinator.GetRole(guard.EnemyId).ToString(),
                    Pose(guard.transform), Pose(guard.body), F(guard.health.Current),
                    weapons[i].Ammo.ToString(CultureInfo.InvariantCulture), weapons[i].Reserve.ToString(CultureInfo.InvariantCulture)));
            }
            return Hash(Encoding.UTF8.GetBytes(string.Join("|", parts)));
        }

        static string Pose(Transform transform)
        {
            var p = transform.position;
            var r = transform.rotation;
            return string.Join("/", F(p.x), F(p.y), F(p.z), F(r.x), F(r.y), F(r.z), F(r.w));
        }

        static void GuardDamaged(float amount) => guardDamage += amount;
        static void PlayerDamaged(float amount) => playerDamage += amount;

        static void Unhook()
        {
            if (game != null && game.player != null && game.player.health != null) game.player.health.Damaged -= PlayerDamaged;
            if (guardHealth != null)
                foreach (var health in guardHealth)
                    if (health != null) health.Damaged -= GuardDamaged;
            guardHealth = null;
        }

        static void Record(string end, int frames)
        {
            var arm = Plan[runIndex];
            if (game.UseLearnedMissionActions != arm.Learned || !game.squadCoordinator.CoordinationEnabled)
                throw new InvalidOperationException("The requested policy or squad state changed during a run.");
            if (checkedFrames == 0 || end == "Horizon" && frames != maxFrames)
                throw new InvalidOperationException("The run did not measure the expected simulation frames.");
            var row = new Row
            {
                Run = arm, End = end, Start = startSignature, Frames = frames, Elapsed = game.Elapsed,
                Terminals = game.Completed, Survivors = game.targets.Length - game.TargetsDown,
                PlayerHealth = game.player.health.Current, TeamHealth = game.targets.Sum(guard => guard.health.Current),
                PlayerDamage = playerDamage, GuardDamage = guardDamage, WeaponDamage = weapons.Sum(weapon => weapon.DamageDealt),
                Decisions = guards.Sum(guard => guard.DecisionCount),
                DecisionMilliseconds = guards.Sum(guard => guard.TotalDecisionMilliseconds),
                ModelDecisions = guards.Sum(guard => guard.LearnedDecisionCount),
                Overrides = guards.Sum(guard => guard.LearnedOverrideCount),
                Fallbacks = guards.Sum(guard => guard.LearnedFallbackCount),
                Blocked = guards.Sum(guard => guard.LearnedBlockedCount),
                Sightings = game.squadCoordinator.Metrics.SightingsAccepted,
                ClaimConflicts = game.squadCoordinator.Metrics.ReservationConflicts
            };
            if (!arm.Learned && (row.ModelDecisions != 0 || row.Overrides != 0 || row.Fallbacks != 0 || row.Blocked != 0))
                throw new InvalidOperationException("Utility AI made an ML decision.");
            Rows.Add(row);
            Unhook();
            SaveRuns();

            Debug.Log($"MISSION ML {arm.Map} seed={arm.Seed} {arm.Mode} {end}: terminals={row.Terminals} survivors={row.Survivors} "
                + $"model={row.ModelDecisions} overrides={row.Overrides}");
            if (++runIndex == Plan.Count) { Finish(null); return; }
            previousGame = game;
            waiting = true;
            game.LoadMission(Plan[runIndex].Map);
        }

        static void SaveRuns()
        {
            var lines = new List<string>
            {
                "map,seed,repeat,bot_skill,bot_goal,mode,end,frames,elapsed_seconds,player_extracted,terminals,guards_alive,player_health,team_health,"
                + "player_damage_received,guard_damage_received,guard_weapon_damage,guard_decisions,decision_milliseconds,model_decisions,model_overrides,"
                + "model_fallbacks,model_blocked,sightings,claim_conflicts,start_sha256"
            };
            foreach (var row in Rows) lines.Add(Values(row.Run.Map, row.Run.Seed, row.Run.Repeat, row.Run.Skill, row.Run.Goal,
                row.Run.Mode, row.End, row.Frames, row.Elapsed, row.Extracted ? 1 : 0, row.Terminals, row.Survivors,
                row.PlayerHealth, row.TeamHealth, row.PlayerDamage, row.GuardDamage, row.WeaponDamage, row.Decisions,
                row.DecisionMilliseconds, row.ModelDecisions, row.Overrides, row.Fallbacks, row.Blocked, row.Sightings,
                row.ClaimConflicts, row.Start));
            File.WriteAllLines(Path.Combine(output, "runs.csv"), lines);
        }

        static void WriteManifest()
        {
            var lines = new List<string>
            {
                "protocol=regular-mission-ml-v1",
                "unity=" + Application.unityVersion,
                "model_id=" + model,
                "frames_per_second=" + FramesPerSecond,
                "horizon_seconds=" + (horizonSeconds == 0 ? "authored mission" : horizonSeconds.ToString(CultureInfo.InvariantCulture)),
                "seed_base=" + seedBase,
                "bootstrap_draws=" + BootstrapDraws,
                "bootstrap_seed=" + BootstrapSeed,
                "goal=compare fewer player extractions, fewer objectives completed, and more guards surviving",
                "damage=nominal damage events and weapon counters; final health is recorded separately"
            };
            foreach (var map in Maps) lines.Add("scene_sha256." + map + "=" + Hash(File.ReadAllBytes(ScenePath(map))));
            lines.Add("map,seed,repeat,bot_skill,bot_goal,mode");
            foreach (var arm in Plan) lines.Add(Values(arm.Map, arm.Seed, arm.Repeat, arm.Skill, arm.Goal, arm.Mode));
            File.WriteAllLines(Path.Combine(output, "manifest.txt"), lines);
        }

        static void SaveSummary()
        {
            var lines = new List<string>
            {
                "scope,mode,runs,player_extractions,player_extraction_rate,mean_terminals,mean_guards_alive,mean_player_health,"
                + "mean_team_health,mean_player_damage_received,mean_guard_damage_received,mean_guard_weapon_damage,mean_decision_ms,"
                + "model_decisions,model_overrides,model_fallbacks,model_blocked"
            };
            foreach (var scope in Maps.Concat(new[] { "All" }))
            foreach (var group in Rows.Where(row => scope == "All" || scope == row.Run.Map).GroupBy(row => row.Run.Mode))
            {
                int count = group.Count();
                lines.Add(Values(scope, group.Key, count, group.Count(row => row.Extracted), group.Count(row => row.Extracted) / (double)count,
                    group.Average(row => row.Terminals), group.Average(row => row.Survivors), group.Average(row => row.PlayerHealth),
                    group.Average(row => row.TeamHealth), group.Average(row => row.PlayerDamage), group.Average(row => row.GuardDamage),
                    group.Average(row => row.WeaponDamage), group.Sum(row => row.DecisionMilliseconds) / Math.Max(1, group.Sum(row => row.Decisions)),
                    group.Sum(row => row.ModelDecisions), group.Sum(row => row.Overrides), group.Sum(row => row.Fallbacks), group.Sum(row => row.Blocked)));
            }
            File.WriteAllLines(Path.Combine(output, "summary.csv"), lines);

            var pairs = new List<string> { "map,seed,repeat,utility_end,learned_end,learned_minus_utility_extractions,learned_minus_utility_terminals,"
                + "learned_minus_utility_guards_alive,learned_minus_utility_team_health,learned_minus_utility_player_health" };
            var matched = Rows.GroupBy(row => (row.Run.Key, row.Run.Repeat)).Select(group =>
                (Utility: group.Single(row => !row.Run.Learned), Learned: group.Single(row => row.Run.Learned))).ToArray();
            foreach (var pair in matched)
            {
                var utility = pair.Utility;
                var learned = pair.Learned;
                pairs.Add(Values(learned.Run.Map, learned.Run.Seed, learned.Run.Repeat, utility.End, learned.End,
                    (learned.Extracted ? 1 : 0) - (utility.Extracted ? 1 : 0), learned.Terminals - utility.Terminals,
                    learned.Survivors - utility.Survivors, learned.TeamHealth - utility.TeamHealth, learned.PlayerHealth - utility.PlayerHealth));
            }
            File.WriteAllLines(Path.Combine(output, "pairs.csv"), pairs);

            var intervals = new List<string> { "scope,metric,matched_seeds,learned_minus_utility,ci95_low,ci95_high" };
            foreach (var scope in Maps.Concat(new[] { "All" }))
            {
                // Smoke repeats verify determinism. They do not count as independent seeds.
                var subset = matched.Where(pair => pair.Learned.Run.Repeat == 0 &&
                    (scope == "All" || scope == pair.Learned.Run.Map)).ToArray();
                AddInterval(scope, "player_extraction", row => row.Extracted ? 1.0 : 0.0, subset, intervals);
                AddInterval(scope, "terminals", row => row.Terminals, subset, intervals);
                AddInterval(scope, "guards_alive", row => row.Survivors, subset, intervals);
            }
            File.WriteAllLines(Path.Combine(output, "paired-summary.csv"), intervals);
        }

        static void AddInterval(string scope, string metric, Func<Row, double> score,
            (Row Utility, Row Learned)[] subset, List<string> outputLines)
        {
            var a = subset.Select(pair => score(pair.Learned)).ToArray();
            var b = subset.Select(pair => score(pair.Utility)).ToArray();
            double low = double.NaN, high = double.NaN;
            if (subset.Length >= 2)
                MLStats.BootstrapDiffCI(a, b, BootstrapDraws, BootstrapSeed, out low, out high);
            outputLines.Add(Values(scope, metric, subset.Length, MLStats.Mean(a) - MLStats.Mean(b), low, high));
        }

        static void Verify()
        {
            if (Rows.Count != Plan.Count)
                throw new InvalidOperationException("The comparison did not finish all requested matched runs.");
            if (!Rows.Any(row => row.Run.Learned && row.ModelDecisions > 0))
                throw new InvalidOperationException("The learned policy did not evaluate any mission decisions.");
            if (!smoke) return;
            foreach (var run in Rows.GroupBy(row => (row.Run.Key, row.Run.Learned)))
            {
                var one = run.First();
                var two = run.Last();
                if (run.Count() != 2 || GameplaySignature(one) != GameplaySignature(two))
                    throw new InvalidOperationException("Repeated " + one.Run.Mode + " gameplay differed for " + one.Run.Key + ".");
            }
        }

        static string GameplaySignature(Row row) => Values(row.End, row.Frames, row.Terminals, row.Survivors,
            row.PlayerHealth, row.TeamHealth, row.PlayerDamage, row.GuardDamage, row.WeaponDamage,
            row.Decisions, row.ModelDecisions, row.Overrides, row.Fallbacks, row.Blocked, row.Sightings, row.ClaimConflicts);

        static string Hash(byte[] bytes)
        {
            using var sha = SHA256.Create();
            return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
        }

        static string F(double number) => number.ToString("0.######", CultureInfo.InvariantCulture);

        static string Values(params object[] values) => string.Join(",", values.Select(value => value is float single ? F(single)
            : value is double number ? F(number) : Convert.ToString(value, CultureInfo.InvariantCulture)));

        static void Finish(Exception error)
        {
            if (!running) return;
            running = false;
            EditorApplication.update -= Tick;
            Unhook();
            try
            {
                SaveRuns();
                if (error == null)
                {
                    SaveSummary();
                    Verify();
                }
            }
            catch (Exception reportError) { if (error == null) error = reportError; }
            finally
            {
                string end = error == null ? "PASS" : "FAIL: " + error;
                try { File.WriteAllText(Path.Combine(output, "result.txt"), end + "\n"); }
                catch (IOException writeError) { if (error == null) error = writeError; }
                Debug.Log("MISSION ML comparison results: " + output);
                if (error != null) Debug.LogException(error);
                Time.captureFramerate = previousCaptureRate;
                Time.captureDeltaTime = previousDelta;
                Time.fixedDeltaTime = previousFixed;
                Time.maximumDeltaTime = previousMaximumDelta;
                Time.timeScale = previousScale;
                Application.targetFrameRate = previousTargetRate;
                Application.runInBackground = previousBackground;
                UnityEngine.Random.state = previousRandom;
                EditorApplication.isPlaying = false;
                EditorSettings.enterPlayModeOptionsEnabled = previousOptionsEnabled;
                EditorSettings.enterPlayModeOptions = previousOptions;
                if (Application.isBatchMode)
                {
                    int exit = error == null ? 0 : 1;
                    EditorApplication.delayCall += () => EditorApplication.Exit(exit);
                }
            }
        }
    }
}
