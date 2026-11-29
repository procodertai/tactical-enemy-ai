using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;

namespace TacticalGame
{
    public enum MLAiMode { UtilityAI, Explore, ML }

    // Writes one CSV row per guard decision tick and one per squad play segment while the demo runs.
    // One instance logs at most one round; the scene reload that starts the next round creates a new one.
    [DefaultExecutionOrder(100)]
    public sealed class MLDataLogger : MonoBehaviour
    {
        public static MLAiMode Mode = MLAiMode.UtilityAI;
        public static bool Enabled = true;
        public static string LogDirectory;
        static string staticSession;
        static int staticRound;

        public int ActionRows, StrategyRows;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() { Mode = MLAiMode.UtilityAI; Enabled = true; LogDirectory = null; staticSession = null; staticRound = 0; }

        sealed class Guard
        {
            public UtilityEnemyController ctrl;
            public EnemyWeapon weapon;
            public Health health;
            public float max = 100f, nextTick, pickTime, pickPropensity = 1f, taken, diedAt = float.NegativeInfinity, lastDealt;
            public int deaths;
            public string prevAction;
            public readonly EnemyAction[] opts = new EnemyAction[4];
            public readonly bool[] avail = new bool[4];
            public float Dealt { get { if (weapon != null) lastDealt = weapon.DamageDealt; return lastDealt; } }
            public void OnDamaged(float amount) { taken += amount; }
            public void OnDied() { diedAt = Time.time; deaths++; }
        }

        sealed class Pending { public string[] cells; public Guard guard; public float start, due, dealt0, taken0; }

        sealed class Segment
        {
            public string[] cells; public float start, dealt0, taken0, deathCost0; public int deaths0;
        }

        SquadDemoDirector director;
        SquadTactician tactician;
        readonly List<Guard> guards = new List<Guard>();
        readonly List<Pending> pending = new List<Pending>();
        Segment segment;
        int segmentIndex;
        bool started, finished, failed;
        float startTime;
        string session, roundId, seedCell;
        System.Random rng;
        StreamWriter actions, strategy;

        void Awake()
        {
            director = GetComponent<SquadDemoDirector>();
            tactician = director != null ? director.Tactician : null;
            if (director == null || tactician == null) { enabled = false; return; }
            foreach (var u in director.Guards)
            {
                var g = new Guard { ctrl = u };
                u.TryGetComponent(out g.weapon);
                if (u.TryGetComponent<TargetDummy>(out var dummy) && dummy.health != null)
                {
                    g.health = dummy.health;
                    g.max = dummy.health.maximum;
                    g.health.Damaged += g.OnDamaged;
                    g.health.Died += g.OnDied;
                }
                guards.Add(g);
            }
            ForceBotMode();
            tactician.PlayDecided += OnPlayDecided;
        }

        // Bot collection always explores and logs; applied before any row (action or strategy) is built.
        static void ForceBotMode() { if (BotRoundRunner.Active) { Mode = MLAiMode.Explore; Enabled = true; } }

        // Logger failures stay contained: report once, release the files, stop logging for this instance.
        void Fail(Exception e)
        {
            if (failed) return;
            failed = finished = true;
            Debug.LogError("ML data logging stopped: " + e);
            pending.Clear(); segment = null;
            StopExplore();
            CloseWriters();
        }

        // Wherever logging stops, exploration must stop: nothing may explore unlogged.
        void StopExplore()
        {
            if (tactician != null) { tactician.ExploreRate = 0f; tactician.ExploreRng = null; }
            if (Mode == MLAiMode.ML) return; // the ML policy owns the guard overrides
            foreach (var g in guards) if (g.ctrl != null) g.ctrl.ClearDemoOverride();
        }

        // During bot collection the round starts only once the bot drives the player (player_control == bot).
        bool WaitingForBot { get { return BotRoundRunner.Active && !started && !(director.Bot != null && director.Bot.enabled); } }

        void OnDisable() { if (!finished) StopExplore(); }

        void OnDestroy()
        {
            if (tactician != null) tactician.PlayDecided -= OnPlayDecided;
            foreach (var g in guards)
                if (g.health != null) { g.health.Damaged -= g.OnDamaged; g.health.Died -= g.OnDied; }
            try
            {
                if (started && !finished) FlushRound();
            }
            catch (Exception e) { Debug.LogException(e); }
            finally { StopExplore(); CloseWriters(); }
        }

        // Tactician state changes only in its LateUpdate, so any Update sees what the guards decided on.
        SquadPlay cachedPlay;
        bool cachedHeard;
        float cachedContactTime = float.NegativeInfinity;
        public SquadPlay CachedPlay { get { return cachedPlay; } }
        public bool CachedHeard { get { return cachedHeard; } }
        public float CachedContactTime { get { return cachedContactTime; } }
        public int NextSegmentIndex { get { return segmentIndex; } }

        void Update()
        {
            if (tactician == null) return;
            cachedPlay = tactician.CurrentPlay; cachedHeard = tactician.HeardContact; cachedContactTime = tactician.ContactTime;
        }

        void LateUpdate()
        {
            var game = GameSession.Instance;
            if (game == null) return;
            ForceBotMode();
            if (finished) return;
            if (game.State == RoundState.Won || game.State == RoundState.Lost)
            {
                if (started) { try { FlushRound(); } catch (Exception e) { Fail(e); } }
                return;
            }
            // Pause, freeze and menus: no ticks and no window progress (windows use Time.time, which stops with timeScale 0).
            if (game.State != RoundState.Playing || Time.deltaTime <= 0f) return;
            try
            {
                bool explore = Mode == MLAiMode.Explore && Enabled;
                if (WaitingForBot) { StopExplore(); return; }
                tactician.ExploreRate = explore ? MLExplore.StrategyRate : 0f;
                if (!started && Enabled) BeginRound();
                if (!started) return;
                // Begin of round / logging switched back on: open from the tactician's current state (needs its first Think).
                if (Enabled && segment == null && tactician.LastSnapshot.Members != null && tactician.PlayScores != null) OpenSegment(true);
                if (explore) tactician.ExploreRng = rng;
                FinalizeDue();
                if (!Enabled) { CloseSegment("log_off"); StopExplore(); return; }
                foreach (var g in guards)
                {
                    if (!g.ctrl.Alive || Time.time < g.nextTick) continue;
                    g.nextTick = Mathf.Max(g.nextTick + MLExplore.TickSeconds, Time.time);
                    Tick(g);
                }
            }
            catch (Exception e) { Fail(e); }
        }

        void BeginRound()
        {
            if (started) return;
            int seed = 0;
            bool seeded = BotRoundRunner.Active;
            if (seeded)
            {
                session = BotRoundRunner.SessionId;
                roundId = MLCsv.I(BotRoundRunner.RoundIndex);
                seed = BotRoundRunner.Plan.BaseSeed + BotRoundRunner.RoundIndex;
                seedCell = MLCsv.I(seed);
            }
            else
            {
                if (staticSession == null)
                    staticSession = DateTime.UtcNow.ToString("yyyyMMddTHHmmss'Z'", System.Globalization.CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N").Substring(0, 8);
                session = staticSession;
                roundId = MLCsv.I(++staticRound);
                seedCell = "";
            }
            rng = seeded ? new System.Random(seed ^ 0x5bd1e995) : new System.Random(Environment.TickCount);
#if UNITY_EDITOR
            string root = Application.dataPath + "/../Artifacts";
#else
            string root = Application.persistentDataPath;
#endif
            string dir = Path.GetFullPath(Path.Combine(root, "ml-logs", session));
            actions = OpenCsv(Path.Combine(dir, "actions.csv"), MLCsv.Header(MLCsv.ActionColumns));
            strategy = OpenCsv(Path.Combine(dir, "strategy.csv"), MLCsv.Header(MLCsv.StrategyColumns));
            LogDirectory = dir;
            startTime = Time.time;
            foreach (var g in guards) g.nextTick = Time.time;
            started = true;
        }

        // Opens for append; a file whose first line is an older header is renamed aside, never appended to.
        public static StreamWriter OpenCsv(string path, string header)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            if (File.Exists(path) && new FileInfo(path).Length > 0)
            {
                string first;
                using (var r = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))) first = r.ReadLine();
                if (first != header)
                {
                    string stamp = DateTime.Now.ToString("yyyyMMddHHmmss", System.Globalization.CultureInfo.InvariantCulture);
                    string stem = Path.Combine(Path.GetDirectoryName(path), Path.GetFileNameWithoutExtension(path) + ".old-" + stamp);
                    string target = stem + ".csv";
                    for (int n = 2; File.Exists(target); n++) target = stem + "-" + n + ".csv";
                    File.Move(path, target);
                }
            }
            bool fresh = !File.Exists(path) || new FileInfo(path).Length == 0;
            var w = new StreamWriter(path, true, new UTF8Encoding(false)) { NewLine = "\n" };
            if (fresh) w.WriteLine(header);
            return w;
        }

        // Shared with MLPolicy: the same context cells the logged rows carry.
        public void FillContext(string[] c)
        {
            var game = GameSession.Instance;
            var bot = director.Bot;
            bool manual = director.Manual;
            bool isBot = manual && bot != null && bot.enabled;
            int i = 0;
            c[i++] = session; c[i++] = roundId; c[i++] = seedCell;
            c[i++] = MLCsv.F(Time.time - startTime);
            c[i++] = isBot ? "bot" : manual ? "manual" : "scripted";
            c[i++] = MLCsv.B(game.player != null && game.player.health.invulnerable);
            c[i++] = MLCsv.F(Time.timeScale);
            c[i++] = tactician.Difficulty.ToString();
            c[i++] = Mode.ToString();
            if (isBot)
            {
                var p = bot.Profile;
                c[i++] = p.Skill.ToString(); c[i++] = bot.Goal.ToString();
                c[i++] = MLCsv.F(p.ReactionSeconds); c[i++] = MLCsv.F(p.AimErrorDegrees); c[i++] = MLCsv.F(p.Overshoot); c[i++] = MLCsv.F(p.TurnSpeedDegrees);
                c[i++] = MLCsv.I(p.BurstShots); c[i++] = MLCsv.F(p.BurstPause); c[i++] = MLCsv.F(p.ReloadBelow); c[i++] = MLCsv.F(p.CoverChance);
                c[i++] = MLCsv.F(p.PeekSeconds); c[i++] = MLCsv.F(p.Aggression); c[i++] = MLCsv.F(p.MemorySeconds);
            }
            else while (i < c.Length) c[i++] = "";
        }

        readonly string[] context = new string[MLCsv.ContextColumns.Length];

        void Tick(Guard g)
        {
            var u = g.ctrl;
            var d = u.LastDemoDecision;
            if (d.Time != Time.time) return; // the controller did not decide this frame
            g.opts[0] = d.MoveAction; g.opts[1] = EnemyAction.Reload; g.opts[2] = EnemyAction.Fire; g.opts[3] = EnemyAction.Hold;
            g.avail[0] = d.AvailMove; g.avail[1] = d.AvailReload; g.avail[2] = d.AvailFire; g.avail[3] = true;
            int ui = -1;
            for (int i = 0; i < 4; i++) if (g.opts[i] == d.UtilityChoice) { ui = i; break; }
            float propensity = 1f;
            bool ml = Mode == MLAiMode.ML;
            if (Mode == MLAiMode.Explore && !d.Forced && !u.DemoOverride.HasValue && ui >= 0 && g.avail[ui])
            {
                var pick = MLExplore.Choose(g.avail, ui, rng, MLExplore.Rate);
                propensity = pick.Propensity;
                if (pick.Explored)
                {
                    u.ForceDemoAction(g.opts[pick.Index], MLExplore.CommitSeconds);
                    g.pickTime = Time.time; g.pickPropensity = pick.Propensity;
                }
            }
            var ov = u.DemoOverride;
            float? commitAge = null;
            // ML mode never explores: its overrides are the policy's choice, logged as explored 0 / propensity 1.
            bool explored = ov.HasValue && !ml;
            if (explored) { propensity = g.pickPropensity; commitAge = Time.time - g.pickTime; }
            string chosen = (ov.HasValue ? ov.Value : d.UtilityChoice).ToString();

            MLRows.Teammates(director.Guards, u, out int alive, out int seeing);
            var cells = new string[MLCsv.ActionColumns.Length];
            FillContext(context);
            MLRows.ActionCells(cells, context, u, d, cachedPlay, cachedHeard, cachedContactTime, alive, seeing, g.prevAction, chosen, explored, propensity, commitAge);
            g.prevAction = chosen;
            pending.Add(new Pending { cells = cells, guard = g, start = Time.time, due = Time.time + MLExplore.WindowSeconds, dealt0 = d.DamageDealtBefore, taken0 = g.taken });
        }

        void FinalizeDue()
        {
            int keep = 0; // write in tick order, compact the rest
            for (int i = 0; i < pending.Count; i++)
            {
                if (Time.time >= pending[i].due) WriteAction(pending[i], true);
                else pending[keep++] = pending[i];
            }
            pending.RemoveRange(keep, pending.Count - keep);
        }

        void WriteAction(Pending p, bool complete)
        {
            var g = p.guard;
            float dealt = g.Dealt - p.dealt0, taken = g.taken - p.taken0;
            bool died = g.diedAt >= p.start;
            int n = p.cells.Length;
            p.cells[n - 5] = MLCsv.F(dealt);
            p.cells[n - 4] = MLCsv.F(taken);
            p.cells[n - 3] = MLCsv.B(died);
            p.cells[n - 2] = MLCsv.B(complete);
            p.cells[n - 1] = MLCsv.F(MLExplore.Swing(dealt, taken, died, g.max));
            actions.WriteLine(MLCsv.Row(MLCsv.ActionColumns, p.cells));
            ActionRows++;
        }

        void OnPlayDecided()
        {
            ForceBotMode();
            var game = GameSession.Instance;
            if (finished || game == null || game.State != RoundState.Playing || !Enabled || WaitingForBot) return;
            try
            {
                if (!started) BeginRound(); // the first plan is decided in Update, before this frame's LateUpdate
                CloseSegment("play_change");
                OpenSegment();
            }
            catch (Exception e) { Fail(e); }
        }

        float SumDealt() { float s = 0f; foreach (var g in guards) s += g.Dealt; return s; }
        float SumTaken() { float s = 0f; foreach (var g in guards) s += g.taken; return s; }
        int SumDeaths() { int s = 0; foreach (var g in guards) s += g.deaths; return s; }
        float SumDeathCost() { float s = 0f; foreach (var g in guards) if (g.deaths > 0) s += g.max; return s; }

        void OpenSegment(bool initial = false)
        {
            var cells = new string[MLCsv.StrategyColumns.Length];
            FillContext(context);
            bool ml = Mode == MLAiMode.ML;
            MLRows.StrategyCells(cells, context, tactician, tactician.LastSnapshot, tactician.PlayScores, segmentIndex++,
                !initial && tactician.PreviousPlay.HasValue ? tactician.PreviousPlay.Value.ToString() : "", tactician.CurrentPlay,
                !initial && !ml && tactician.PlayExplored, initial || ml ? 1f : tactician.PlayPropensity);
            segment = new Segment { cells = cells, start = Time.time, dealt0 = SumDealt(), taken0 = SumTaken(), deaths0 = SumDeaths(), deathCost0 = SumDeathCost() };
        }

        void CloseSegment(string reason)
        {
            if (segment == null) return;
            var s = segment;
            segment = null;
            float duration = Time.time - s.start, dealt = SumDealt() - s.dealt0, taken = SumTaken() - s.taken0;
            int n = s.cells.Length;
            float swing = dealt - taken - (SumDeathCost() - s.deathCost0);
            s.cells[n - 7] = MLCsv.F(duration);
            s.cells[n - 6] = MLCsv.F(dealt);
            s.cells[n - 5] = MLCsv.F(taken);
            s.cells[n - 4] = MLCsv.I(SumDeaths() - s.deaths0);
            s.cells[n - 3] = reason;
            s.cells[n - 2] = MLCsv.F(swing);
            s.cells[n - 1] = duration > 0f ? MLCsv.F(swing / duration) : "";
            strategy.WriteLine(MLCsv.Row(MLCsv.StrategyColumns, s.cells));
            StrategyRows++;
        }

        void FlushRound()
        {
            finished = true;
            try
            {
                CloseSegment("round_end");
                foreach (var p in pending) WriteAction(p, Time.time >= p.due);
                pending.Clear();
                actions.Flush();
                strategy.Flush();
            }
            finally { StopExplore(); CloseWriters(); }
        }

        void CloseWriters()
        {
            var a = actions; var b = strategy;
            actions = strategy = null;
            if (a != null) { try { a.Dispose(); } catch (Exception e) { Debug.LogException(e); } }
            if (b != null) { try { b.Dispose(); } catch (Exception e) { Debug.LogException(e); } }
        }
    }
}
