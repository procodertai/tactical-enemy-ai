using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace TacticalGame
{
    public struct MLTrialPlan
    {
        public int Groups, BaseSeed, Replicates;
        public float StepDt, HoldSeconds, WarmupSeconds;
        public string SituationsPath, Session, ProgressPath, Stratum; // Stratum: optional filter (diagnostics)
        public double WallHours;
    }

    public struct MLTrialResult
    {
        public int Group, Replicate;
        public EnemyAction Option;
        public float StepDt, DmgToPlayer, DmgTaken;
        public bool Died, Complete, GroupValid;
    }

    // One controlled, fixed-step encounter per scene load. Statics survive reloads (the checks disable domain reload);
    // the driver is re-added by SquadDemoDirector on each load. Rows of a group are buffered and written together.
    public static class MLTrialRunner
    {
        public const int OptionCount = 8;
        public static bool Active;
        public static MLTrialPlan Plan;
        public static int GroupIndex, OptionIndex, Replicate;
        public static string StopReason;
        public static readonly List<MLTrialResult> Results = new List<MLTrialResult>();
        public static int GroupsWritten;
        public static event Action Finished;

        internal static TrialSituationFile File_;
        internal static bool[] GroupAvail;                // availability seen by the group's first trial
        internal static readonly List<EnemyAction> Options = new List<EnemyAction>();
        internal static readonly List<string[]> Rows = new List<string[]>();
        internal static readonly List<MLTrialResult> GroupResults = new List<MLTrialResult>();
        internal static string Note = "";
        internal static bool GroupValid = true, Relaxed, PlayRelaxed, RoleRelaxed;
        internal static int TrialCounter;
        internal static bool GroupForced;
        internal static string[] FirstCells;                 // t0 cells of the group's first trial
        internal static string Mismatch = "";
        public static readonly List<string> Mismatches = new List<string>();
        static DateTime started, groupStarted;
        static int savedFramerate;
        static int sceneStartFrame;
        static float savedCapture, savedMaxDelta;
        static bool savedLogEnabled, savedPrefHad;
        static MLAiMode savedMode;
        static int savedDifficulty;

        public static string LogRoot
        {
            get
            {
#if UNITY_EDITOR
                return Path.GetFullPath(Application.dataPath + "/../Artifacts");
#else
                return Application.persistentDataPath;
#endif
            }
        }

        public static string Start(MLTrialPlan p)
        {
            string err;
            var f = MLTrialSampler.Load(p.SituationsPath, out err);
            if (f == null) return err;
            if (!string.IsNullOrEmpty(p.Stratum))
            {
                f.situations = Array.FindAll(f.situations, x => x.stratum == p.Stratum);
                if (f.situations.Length == 0) return "no situations in stratum " + p.Stratum;
            }
            if (p.Groups < 1 || p.Replicates < 1 || p.StepDt <= 0f) return "groups/replicates/stepDt must be positive";
            if (!Active)
            {
                savedCapture = Time.captureDeltaTime; savedFramerate = Time.captureFramerate; savedMaxDelta = Time.maximumDeltaTime;
                savedLogEnabled = MLDataLogger.Enabled; savedMode = MLDataLogger.Mode;
                savedPrefHad = PlayerPrefs.HasKey("SquadDemoDifficulty"); savedDifficulty = PlayerPrefs.GetInt("SquadDemoDifficulty", 1);
            }
            File_ = f; Plan = p;
            GroupIndex = OptionIndex = Replicate = 0; TrialCounter = 0; GroupsWritten = 0; StopReason = null;
            Results.Clear(); Mismatches.Clear(); ResetGroup();
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(p.ProgressPath)));
            File.WriteAllText(p.ProgressPath, "");
            started = groupStarted = DateTime.UtcNow;
            ApplyStep();
            Time.maximumDeltaTime = Mathf.Max(Time.maximumDeltaTime, p.StepDt * 2f);
            Time.timeScale = 1f;
            SceneManager.sceneLoaded -= OnSceneLoaded; SceneManager.sceneLoaded += OnSceneLoaded;
            Active = true;
            return null;
        }

        // Both the seed and the gameplay timer origin need to reset before gameplay starts.
        static void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            if (!Active) return;
            sceneStartFrame = Time.frameCount;
            UnityEngine.Random.InitState(Plan.BaseSeed * 1000 + GroupIndex);
        }

        // Absolute Unity time continues across reloads. Float rounding at timer deadlines
        // can make replays with the same timestep fire a frame apart.
        internal static float GameplayTime => Active ? (Time.frameCount - sceneStartFrame) * Plan.StepDt : Time.time;

        // Time.captureDeltaTime alone did not fix the frame length (measured: dt jittered around 0.0083 s); captureFramerate does.
        internal static void ApplyStep()
        {
            Time.captureFramerate = Mathf.RoundToInt(1f / Plan.StepDt);
            Time.captureDeltaTime = Plan.StepDt;
        }

        public static void Stop(string reason = null)
        {
            if (!Active) return;
            Active = false; StopReason = reason ?? StopReason; SceneManager.sceneLoaded -= OnSceneLoaded;
            Time.captureFramerate = savedFramerate; Time.captureDeltaTime = savedCapture; Time.maximumDeltaTime = savedMaxDelta; Time.timeScale = 1f;
            // MLDataLogger stays disabled: re-enabling it while the scene still plays leaves stray v1 logs; its statics reset on the next play entry.
            if (savedPrefHad) PlayerPrefs.SetInt("SquadDemoDifficulty", savedDifficulty); else PlayerPrefs.DeleteKey("SquadDemoDifficulty");
        }

        internal static void Complete(string reason) { Stop(reason); Finished?.Invoke(); }

        internal static void ResetGroup() { GroupAvail = null; Options.Clear(); Rows.Clear(); GroupResults.Clear(); Note = ""; Mismatch = ""; FirstCells = null; GroupForced = false; GroupValid = true; Relaxed = PlayRelaxed = RoleRelaxed = false; }

        // Called by the driver after a trial row is buffered. Returns true while more trials remain.
        internal static bool Advance()
        {
            if (++Replicate >= (GroupForced ? 1 : Plan.Replicates)) { Replicate = 0; OptionIndex++; }
            if (OptionIndex < Options.Count) return true;
            FlushGroup();
            GroupIndex++; OptionIndex = 0;
            ResetGroup();
            if (GroupIndex >= Plan.Groups) { Complete("done"); return false; }
            if ((DateTime.UtcNow - started).TotalHours >= Plan.WallHours) { Complete("wall_limit"); return false; }
            return true;
        }

        static void FlushGroup()
        {
            var path = Path.Combine(LogRoot, "ml-logs", Plan.Session, "trials.csv");
            int validCol = Array.IndexOf(MLCsv.TrialColumns, "group_valid");
            using (var w = MLDataLogger.OpenCsv(path, MLCsv.Header(MLCsv.TrialColumns)))
                foreach (var r in Rows) { r[validCol] = MLCsv.B(GroupValid); w.WriteLine(MLCsv.Row(MLCsv.TrialColumns, r)); }
            foreach (var r in GroupResults) { var x = r; x.GroupValid = GroupValid; Results.Add(x); }
            if (Mismatch != "") Mismatches.Add("group " + GroupIndex + ": " + Mismatch);
            GroupsWritten++;
            var now = DateTime.UtcNow;
            File.AppendAllText(Plan.ProgressPath, now.ToString("o", CultureInfo.InvariantCulture) + " group " + (GroupIndex + 1) + "/" + Plan.Groups +
                " rows " + Rows.Count + " options " + Options.Count + " valid " + MLCsv.B(GroupValid) + " group_wall_s " + (now - groupStarted).TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture) +
                (Relaxed ? " placement_relaxed" : "") + (GroupForced ? " forced" : "") + (Mismatch != "" ? " t0_mismatch=" + Mismatch : "") + Note + (PlayRelaxed ? " play_relaxed" : "") + (RoleRelaxed ? " role_relaxed" : "") + "\n");
            groupStarted = now;
        }
    }

    public sealed class MLTrialDriver : MonoBehaviour
    {
        enum Phase { Setup, Arm, Settle, Warmup, Window, Done }
        Phase phase;
        SquadDemoDirector director;
        GameSession game;
        UtilityEnemyController subject;
        TargetDummy subjectDummy;
        EnemyWeapon weapon;
        Health subjectHealth;
        PlayerBot bot;
        int seed;
        TrialSituation sit;
        BotProfile profile;
        BotGoal goal;
        bool relaxed, died, dead, playRelaxed, roleRelaxed;
        SquadPlay targetPlay;
        int settleFrames, warmupFrames, windowFrames, frame;
        int subjectIndex;
        float taken, dealt0;
        EnemyAction option;
        string[] cells;
        readonly string[] context = new string[MLCsv.ContextColumns.Length];

        static readonly Dictionary<string, int> Col = BuildCol();
        static Dictionary<string, int> BuildCol() { var d = new Dictionary<string, int>(); for (int i = 0; i < MLCsv.TrialColumns.Length; i++) d[MLCsv.TrialColumns[i]] = i; return d; }

        void Awake()
        {
            Application.runInBackground = true;
            MLTrialRunner.ApplyStep();
            director = GetComponent<SquadDemoDirector>();
            MLDataLogger.Enabled = false; MLDataLogger.Mode = MLAiMode.UtilityAI; // no v1 rows, no exploration during trials
        }

        void Update()
        {
            game = GameSession.Instance;
            if (!MLTrialRunner.Active || game == null) { if (!MLTrialRunner.Active) Destroy(this); return; }
            if (game.State == RoundState.Paused) game.Resume();
            switch (phase)
            {
                case Phase.Setup: Setup(); break;
                case Phase.Arm: Arm(); break;
                case Phase.Settle: Settle(); break;
                case Phase.Warmup: Warmup(); break;
                case Phase.Window: Window(); break;
            }
        }

        void Setup()
        {
            if (game.State != RoundState.Briefing) return;
            var plan = MLTrialRunner.Plan;
            int g = MLTrialRunner.GroupIndex;
            seed = plan.BaseSeed * 1000 + g;
            sit = MLTrialSampler.Pick(MLTrialRunner.File_, g, plan.BaseSeed);
            var rng = new System.Random(seed);
            var skill = (BotSkill)Enum.Parse(typeof(BotSkill), sit.bot_skill);
            goal = (BotGoal)Enum.Parse(typeof(BotGoal), sit.bot_goal);
            profile = BotProfiles.Sample(skill, rng);
            var diff = (DemoDifficulty)Array.IndexOf(MLTrialSampler.Difficulties, MLTrialSampler.Difficulty(g));
            PlayerPrefs.SetInt("SquadDemoDifficulty", (int)diff);

            var targets = new List<TargetDummy>(game.targets);
            targets.RemoveAll(t => t == null);
            targets.Sort((a, b) => string.CompareOrdinal(a.targetId, b.targetId));
            // Plays need guards besides the subject: SplitSearch a watcher and two searchers, the others a watcher plus one more.
            Enum.TryParse(sit.current_play, out targetPlay);
            int need = targetPlay == SquadPlay.SplitSearch ? 3 : targetPlay == SquadPlay.Freestyle ? 1 : 2;
            int keep = Mathf.Min(targets.Count, Mathf.Max(1 + Mathf.Max(0, sit.alive_teammates), string.IsNullOrEmpty(sit.current_play) ? 1 : need));
            for (int i = keep; i < targets.Count; i++) targets[i].gameObject.SetActive(false);
            // Fallback subject when no guard gets the sampled role; the real pick is made once roles are assigned.
            subjectIndex = new System.Random(seed ^ 0x51ed).Next(keep);
            subjectDummy = targets[subjectIndex];
            UnityEngine.Random.InitState(seed);
            game.Begin();
            phase = Phase.Arm;
        }

        // Guard and player on walkable cells at contact_distance (+-1 m, then +-3 m, then ignoring sight), seeded.
        void Place(System.Random rng)
        {
            var grid = AStarPathfinder.Instance != null ? AStarPathfinder.Instance.grid : null;
            var cellsList = new List<Vector3>();
            if (grid != null)
            {
                float step = grid.nodeRadius * 2f;
                for (float x = -grid.gridWorldSize.x / 2f + grid.nodeRadius; x < grid.gridWorldSize.x / 2f; x += step)
                    for (float z = -grid.gridWorldSize.y / 2f + grid.nodeRadius; z < grid.gridWorldSize.y / 2f; z += step)
                    {
                        var n = grid.NodeFromWorldPoint(grid.transform.position + new Vector3(x, 0f, z));
                        if (n != null && n.walkable) cellsList.Add(n.worldPos);
                    }
            }
            if (cellsList.Count < 2) { relaxed = true; return; }
            float want = sit.has_contact && sit.contact_distance >= 0f ? sit.contact_distance : 8f + (float)rng.NextDouble() * 12f;
            Vector3 gp = default, pp = default;
            bool found = false;
            // stage 0: +-1 m with sight; stage 1: +-3 m with sight; stage 2: +-3 m, sight ignored (placement_relaxed)
            for (int stage = 0; stage < 3 && !found; stage++)
            {
                float tol = stage == 0 ? 1f : 3f;
                for (int t = 0; t < 200 && !found; t++)
                {
                    var a = cellsList[rng.Next(cellsList.Count)];
                    var b = cellsList[rng.Next(cellsList.Count)];
                    if (Mathf.Abs(Flat(a, b) - want) > tol) continue;
                    if (stage < 2 && ClearLine(a, b) != sit.sees_player) continue;
                    gp = a; pp = b; found = true; relaxed = stage == 2;
                }
            }
            if (!found) { relaxed = true; gp = cellsList[rng.Next(cellsList.Count)]; pp = cellsList[rng.Next(cellsList.Count)]; }
            var player = game.player;
            var cc = player.GetComponent<CharacterController>();
            cc.enabled = false;
            player.transform.position = new Vector3(pp.x, player.transform.position.y, pp.z);
            cc.enabled = true;
            var gt = subjectDummy.transform;
            gt.position = new Vector3(gp.x, gt.position.y, gp.z);
            var toPlayer = new Vector3(pp.x - gp.x, 0f, pp.z - gp.z);
            if (toPlayer.sqrMagnitude > .01f) gt.rotation = Quaternion.LookRotation(sit.sees_player ? toPlayer : -toPlayer);
            // Bot awareness: faces the guard when the guard sees it, otherwise a seeded random heading (bot_aware column).
            float yaw = sit.sees_player && toPlayer.sqrMagnitude > .01f ? Mathf.Atan2(-toPlayer.x, -toPlayer.z) * Mathf.Rad2Deg : (float)rng.NextDouble() * 360f;
            player.transform.rotation = Quaternion.Euler(0f, yaw, 0f);
            Physics.SyncTransforms();
        }

        static float Flat(Vector3 a, Vector3 b) { return Mathf.Sqrt((a.x - b.x) * (a.x - b.x) + (a.z - b.z) * (a.z - b.z)); }

        static readonly RaycastHit[] hits = new RaycastHit[16];
        // True when no non-unit collider lies between two eye-height points.
        static bool ClearLine(Vector3 a, Vector3 b)
        {
            var from = a + Vector3.up * 1.6f; var to = b + Vector3.up * 1.6f;
            var dir = to - from;
            int n = Physics.RaycastNonAlloc(from, dir.normalized, hits, dir.magnitude, ~0, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < n; i++) if (hits[i].collider.GetComponentInParent<Health>() == null) return false;
            return true;
        }

        void Arm()
        {
            if (game.State != RoundState.Playing || director == null || director.Intruder == null || director.Guards.Count == 0) return;
            director.SetManualControl(true);
            var player = game.player;
            if (!player.TryGetComponent(out bot)) bot = player.gameObject.AddComponent<PlayerBot>();
            bot.Configure(profile, goal, seed);
            bot.enabled = false; // frozen through the warmup; enabled at t0
            // Hold the squad on the sampled play: every other play becomes unavailable while the target is available.
            var tactician = director.Tactician;
            var want = targetPlay;
            if (!string.IsNullOrEmpty(sit.current_play))
                tactician.ScoreOverride = scores =>
                {
                    bool ok = false;
                    foreach (var sc in scores) if (sc.Play == want && sc.Available) ok = true;
                    if (!ok) return scores;
                    for (int i = 0; i < scores.Length; i++)
                    {
                        scores[i].Available = scores[i].Play == want && scores[i].Available;
                        if (scores[i].Play == want) scores[i].Score = 10f;
                    }
                    return scores;
                };
            // The squad needs knowledge of the player for any play but Freestyle; roles are handed out once the plan is in.
            if (sit.has_contact) GuardPerception.BroadcastNoise(player.transform.position, 200f);
            frame = 0;
            phase = Phase.Settle;
        }

        // Waits for the target play and its roles, picks the subject by the sampled role, then sets the situation up around it.
        void Settle()
        {
            var tactician = director.Tactician;
            bool played = string.IsNullOrEmpty(sit.current_play) || tactician.CurrentPlay == targetPlay;
            bool rolesIn = false;
            foreach (var g in director.Guards) if (g.Role != TacticRole.None) rolesIn = true;
            if (!(played && rolesIn) && ++frame < Mathf.RoundToInt(1f / MLTrialRunner.Plan.StepDt)) return;
            var matches = new List<int>();
            for (int i = 0; i < director.Guards.Count; i++) if (director.Guards[i].Role.ToString() == sit.role) matches.Add(i);
            if (matches.Count > 0) subjectIndex = matches[new System.Random(seed ^ 0x77).Next(matches.Count)];
            subjectIndex = Mathf.Min(subjectIndex, director.Guards.Count - 1);
            subject = director.Guards[subjectIndex];
            subject.TryGetComponent(out subjectDummy);
            Place(new System.Random(seed ^ 0x2545));
            var player = game.player;
            subject.TryGetComponent(out weapon);
            subjectHealth = subjectDummy.health;
            if (subject.DemoNavigation != null) subject.DemoNavigation.Stop();
            subjectHealth.SetCurrent(Mathf.Max(.01f, sit.health01) * subjectHealth.maximum);
            subject.SyncDemoHealth();
            weapon.SetAmmo(sit.ammo, sit.reserve);
            subjectHealth.Damaged += OnTaken; subjectHealth.Died += OnDied;
            // Plays other than Freestyle need squad knowledge of the player, so the whole squad hears the bot; sees_player
            // means Alerted + visible and sight alone needs seconds to alert at range, so the subject is alerted directly.
            if (sit.has_contact)
            {
                GuardPerception.BroadcastNoise(player.transform.position, 200f);
                if (sit.sees_player && subject.TryGetComponent<GuardPerception>(out var perception))
                    perception.HearNoise(player.transform.position, 200f, 1f);
            }
            subject.ForceDemoAction(EnemyAction.Hold, MLTrialRunner.Plan.WarmupSeconds + 1f);
            frame = 0;
            phase = Phase.Warmup;
        }

        void OnTaken(float a) { taken += a; }
        void OnDied() { died = true; }

        void Warmup()
        {
            if (game.State != RoundState.Playing || !subject.Alive) { T0(); End(false); return; }
            if (++frame < Mathf.RoundToInt(MLTrialRunner.Plan.WarmupSeconds / MLTrialRunner.Plan.StepDt)) return;
            T0();
            frame = 0;
            phase = Phase.Window;
        }

        // Reads the decision and availability, builds the feature cells and commits the forced option.
        void T0()
        {
            var d = subject.LastDemoDecision;
            var avail = new bool[MLTrialRunner.OptionCount];
            avail[(int)d.MoveAction] = d.AvailMove; avail[(int)EnemyAction.Reload] = d.AvailReload; avail[(int)EnemyAction.Fire] = d.AvailFire; avail[(int)EnemyAction.Hold] = true;
            if (MLTrialRunner.GroupAvail == null)
            {
                MLTrialRunner.GroupAvail = avail;
                // A Rule action (empty magazine, shelter, retreat, reload in progress) overrides any forced option, so the group has only that action.
                if (d.Forced) { MLTrialRunner.GroupForced = true; MLTrialRunner.Options.Add(subject.LastDemoDecision.UtilityChoice); }
                else for (int i = 0; i < avail.Length; i++) if (avail[i]) MLTrialRunner.Options.Add((EnemyAction)i);
            }
            else if (!MLTrialSampler.SameAvailability(MLTrialRunner.GroupAvail, avail)) MLTrialRunner.GroupValid = false;
            if (relaxed) MLTrialRunner.Relaxed = true;
            playRelaxed = !string.IsNullOrEmpty(sit.current_play) && director.Tactician.CurrentPlay != targetPlay;
            roleRelaxed = !string.IsNullOrEmpty(sit.role) && subject.Role.ToString() != sit.role;
            if (MLTrialRunner.Note == "") MLTrialRunner.Note = " want=" + sit.current_play + "/" + sit.role + " got=" + director.Tactician.CurrentPlay + "/" + subject.Role + " teammates=" + director.Guards.Count;
            if (playRelaxed) MLTrialRunner.PlayRelaxed = true;
            if (roleRelaxed) MLTrialRunner.RoleRelaxed = true;
            option = MLTrialRunner.Options[MLTrialRunner.OptionIndex];

            bot.enabled = true; // before the context is read: player_control and the bot profile columns need an enabled bot
            if (sit.sees_player) bot.SeedAwareness(subjectDummy.chest.bounds.center); // OnEnable reset the memory; seed after
            var logger = GetComponent<MLDataLogger>();
            var src = new string[MLCsv.ActionColumns.Length];
            if (logger != null) { logger.FillContext(context); }
            else for (int i = 0; i < context.Length; i++) context[i] = "";
            context[0] = MLTrialRunner.Plan.Session; context[1] = MLCsv.I(MLTrialRunner.TrialCounter); context[2] = MLCsv.I(seed); context[3] = MLCsv.F(MLTrialRunner.Plan.WarmupSeconds);
            MLRows.Teammates(director.Guards, subject, out int alive, out int seeing);
            MLRows.ActionCells(src, context, subject, d, logger != null ? logger.CachedPlay : default, logger != null && logger.CachedHeard,
                logger != null ? logger.CachedContactTime : float.NegativeInfinity, alive, seeing, "", option.ToString(), true, 1f / MLTrialRunner.Options.Count, 0f);
            cells = new string[MLCsv.TrialColumns.Length];
            for (int i = 0; i < cells.Length; i++) cells[i] = "";
            int lastFeature = Array.IndexOf(MLCsv.ActionColumns, "commit_age_s");
            for (int i = 0; i <= lastFeature; i++) if (Col.TryGetValue(MLCsv.ActionColumns[i], out int j)) cells[j] = src[i];
            var plan = MLTrialRunner.Plan;
            cells[Col["group_id"]] = plan.Session + ":" + MLTrialRunner.GroupIndex;
            cells[Col["replicate"]] = MLCsv.I(MLTrialRunner.Replicate);
            cells[Col["bot_aware"]] = MLCsv.B(sit.sees_player);
            cells[Col["step_dt"]] = MLCsv.F(plan.StepDt);
            cells[Col["stratum"]] = sit.stratum ?? "";
            cells[Col["sample_weight"]] = MLCsv.F(sit.weight);
            for (int i = 0; i < avail.Length; i++) cells[Col["avail_" + ((EnemyAction)i).ToString().ToLowerInvariant()]] = MLCsv.B(avail[i]);
            dealt0 = weapon.DamageDealt;
            taken = 0f; died = false;
            if (Mathf.Abs(subjectHealth.Current - Mathf.Max(.01f, sit.health01) * subjectHealth.maximum) > 1e-3f || (sit.ammo > 0 && weapon.Ammo != Mathf.Min(sit.ammo, weapon.magazineSize)))
                Debug.LogWarning("MLTrial: guard health/ammo at t0 differ from the sample (group " + MLTrialRunner.GroupIndex + ")");
            if (game.player.health.Current < game.player.health.maximum) Debug.LogWarning("MLTrial: player damaged during warmup (group " + MLTrialRunner.GroupIndex + ")");
            subject.ForceDemoAction(option, plan.HoldSeconds + 1f);
            CompareT0();
        }

        static readonly string[] BookkeepingCols = { "round_id", "chosen_action", "propensity", "replicate", "group_valid" };
        // Every trial of a group must start from the same t0 state: all feature and availability cells equal except the option's own bookkeeping.
        void CompareT0()
        {
            if (MLTrialRunner.FirstCells == null) { MLTrialRunner.FirstCells = (string[])cells.Clone(); return; }
            var bad = new List<string>();
            int end = Col["group_valid"];
            for (int i = 0; i < end; i++)
            {
                var name = MLCsv.TrialColumns[i];
                if (Array.IndexOf(BookkeepingCols, name) >= 0) continue;
                string a = MLTrialRunner.FirstCells[i], b = cells[i];
                if (a == b) continue;
                if (float.TryParse(a, NumberStyles.Float, CultureInfo.InvariantCulture, out float fa) && float.TryParse(b, NumberStyles.Float, CultureInfo.InvariantCulture, out float fb) && Mathf.Abs(fa - fb) <= 1e-3f) continue;
                bad.Add(name);
            }
            if (bad.Count == 0) return;
            MLTrialRunner.GroupValid = false;
            MLTrialRunner.Mismatch = (MLTrialRunner.Mismatch == "" ? "" : MLTrialRunner.Mismatch + "|") + string.Join(",", bad);
        }

        void Window()
        {
            if (!subject.Alive) { End(false); return; }
            if (game.State != RoundState.Playing) { End(false); return; }
            if (++frame >= Mathf.RoundToInt(MLTrialRunner.Plan.HoldSeconds / MLTrialRunner.Plan.StepDt)) End(true);
        }

        void End(bool complete)
        {
            if (phase == Phase.Done) return;
            phase = Phase.Done;
            float dmg = weapon != null && cells != null ? weapon.DamageDealt - dealt0 : 0f;
            if (cells != null)
            {
                cells[Col["dmg_to_player"]] = MLCsv.F(dmg);
                cells[Col["dmg_taken"]] = MLCsv.F(taken);
                cells[Col["died"]] = MLCsv.B(died);
                cells[Col["window_complete"]] = MLCsv.B(complete);
                cells[Col["reward"]] = MLCsv.F(MLReward.Action(dmg, taken, died));
                MLTrialRunner.Rows.Add(cells);
                MLTrialRunner.GroupResults.Add(new MLTrialResult
                {
                    Group = MLTrialRunner.GroupIndex, Replicate = MLTrialRunner.Replicate, Option = option, StepDt = MLTrialRunner.Plan.StepDt,
                    DmgToPlayer = dmg, DmgTaken = taken, Died = died, Complete = complete
                });
                MLTrialRunner.TrialCounter++;
            }
            if (MLTrialRunner.Advance()) game.Restart();
        }

        void OnDestroy()
        {
            if (subjectHealth != null) { subjectHealth.Damaged -= OnTaken; subjectHealth.Died -= OnDied; }
            if (director != null && director.Tactician != null) director.Tactician.ScoreOverride = null;
        }
    }
}
