using System;
using System.IO;
using UnityEngine;

namespace TacticalGame
{
    public struct BotRunPlan
    {
        public int Rounds;            // 0 = unlimited
        public int BaseSeed;
        public float TimeScale;
        public float StepDt;          // 0 = old behaviour; > 0 fixes the frame length (requires TimeScale 1)
        public bool RotateDifficulty; // round i plays Medium/Hard alternately (1 + i % 2); Easy is already covered by v1
        public float MaxRoundSeconds;
        public BotSkill? ForceSkill;
        public BotGoal? ForceGoal;
        public string OutputPath;

        public static BotRunPlan Default
        {
            get
            {
                return new BotRunPlan
                {
                    Rounds = 0, BaseSeed = 0, TimeScale = 1f, MaxRoundSeconds = 180f,
#if UNITY_EDITOR
                    OutputPath = "Artifacts/bot-rounds/rounds.csv"
#else
                    OutputPath = Path.Combine(Application.persistentDataPath, "bot-rounds/rounds.csv")
#endif
                };
            }
        }
    }

    // Static state survives scene reloads (the checks disable domain reload); the driver is re-added on each load.
    public static class BotRoundRunner
    {
        public static bool Active;
        public static BotRunPlan Plan = BotRunPlan.Default;
        public static int RoundIndex;
        public static string SessionId;
        public static event Action Finished;
        static float savedMaxDelta, savedCaptureDt;
        static int savedFramerate, savedDifficulty;
        static bool savedPrefHad, stepApplied, prefApplied;

        public static void Start(BotRunPlan plan)
        {
            Plan = plan; RoundIndex = 0;
            SessionId = DateTime.UtcNow.ToString("yyyyMMddTHHmmss'Z'", System.Globalization.CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N").Substring(0, 8);
            if (!Active)
            {
                savedMaxDelta = Time.maximumDeltaTime; savedCaptureDt = Time.captureDeltaTime; savedFramerate = Time.captureFramerate;
                savedPrefHad = PlayerPrefs.HasKey("SquadDemoDifficulty"); savedDifficulty = PlayerPrefs.GetInt("SquadDemoDifficulty", 1);
                stepApplied = prefApplied = false;
            }
            Time.maximumDeltaTime = 0.1f; // the world's step then matches the bot's dt clamp
            if (plan.StepDt > 0f)
            {
                // captureDeltaTime alone does not fix the frame length in batch mode (see MLTrialRunner.ApplyStep).
                Time.captureFramerate = Mathf.RoundToInt(1f / plan.StepDt);
                Time.captureDeltaTime = plan.StepDt;
                stepApplied = true;
            }
            Active = true;
        }
        public static void Stop()
        {
            if (Active) Time.maximumDeltaTime = savedMaxDelta;
            if (stepApplied) { Time.captureFramerate = savedFramerate; Time.captureDeltaTime = savedCaptureDt; stepApplied = false; }
            if (prefApplied) { if (savedPrefHad) PlayerPrefs.SetInt("SquadDemoDifficulty", savedDifficulty); else PlayerPrefs.DeleteKey("SquadDemoDifficulty"); prefApplied = false; }
            Active = false; Time.timeScale = 1f;
        }
        internal static void MarkDifficultyOverridden() { prefApplied = true; }
        internal static void Complete() { Stop(); Finished?.Invoke(); }
    }

    public sealed class BotRoundDriver : MonoBehaviour
    {
        enum Phase { Setup, Run, Wait }
        Phase phase;
        bool begun, rowWritten, restarted;
        int writeFails;
        int seed;
        float waitLeft, dealt, taken;
        BotProfile profile;
        BotGoal goal;
        PlayerBot bot;
        SquadDemoDirector director;
        GameSession game;

        void Awake() { Application.runInBackground = true; director = GetComponent<SquadDemoDirector>(); }

        void Update()
        {
            game = GameSession.Instance;
            if (!BotRoundRunner.Active || game == null) { if (!BotRoundRunner.Active) Destroy(this); return; }
            if (phase == Phase.Wait) { Wait(); return; }
            // Focus loss pauses the game; unattended collection must keep going.
            if (game.State == RoundState.Paused) game.Resume();
            if (game.State == RoundState.Playing) Time.timeScale = BotRoundRunner.Plan.TimeScale;
            if (phase == Phase.Setup) Setup(); else Run();
        }

        void Setup()
        {
            if (!begun)
            {
                if (game.State != RoundState.Briefing) return;
                seed = BotRoundRunner.Plan.BaseSeed + BotRoundRunner.RoundIndex;
                var rng = new System.Random(seed);
                var skill = BotRoundRunner.Plan.ForceSkill ?? BotProfiles.PickSkill(rng);
                var g = BotProfiles.PickGoal(rng);
                goal = BotRoundRunner.Plan.ForceGoal ?? g;
                profile = BotProfiles.Sample(skill, rng);
                Jitter();
                if (BotRoundRunner.Plan.RotateDifficulty) { BotRoundRunner.MarkDifficultyOverridden(); PlayerPrefs.SetInt("SquadDemoDifficulty", 1 + BotRoundRunner.RoundIndex % 2); } // read by the director's StartDemo
                game.Begin();
                begun = true;
                return;
            }
            if (game.State != RoundState.Playing || director == null || director.Intruder == null) return; // director's StartDemo has not run yet
            director.SetManualControl(true);
            var player = game.player;
            if (!player.TryGetComponent(out bot)) bot = player.gameObject.AddComponent<PlayerBot>();
            bot.Configure(profile, goal, seed);
            bot.enabled = true;
            foreach (var t in game.targets) t.health.Damaged += OnGuardDamaged;
            player.health.Damaged += OnPlayerDamaged;
            phase = Phase.Run;
        }

        // TryRandomWalkable draws from UnityEngine.Random, so seed it for a reproducible spawn.
        void Jitter()
        {
            var player = game.player;
            var grid = AStarPathfinder.Instance != null ? AStarPathfinder.Instance.grid : null;
            UnityEngine.Random.InitState(seed);
            if (grid == null || !grid.TryRandomWalkable(player.transform.position, 0f, 2f, out var p)) return;
            var cc = player.GetComponent<CharacterController>();
            cc.enabled = false;
            player.transform.position = new Vector3(p.x, player.transform.position.y, p.z);
            cc.enabled = true;
            Physics.SyncTransforms();
        }

        void Run()
        {
            if (rowWritten) return;
            string outcome = null;
            if (game.State == RoundState.Won) outcome = "Won";
            else if (game.State == RoundState.Lost) outcome = game.Remaining <= 0f ? "Timeout" : "Lost"; // the game's own clock ran out first
            else if (game.State == RoundState.Playing && game.Elapsed >= BotRoundRunner.Plan.MaxRoundSeconds)
            {
                game.Finish(false, "Bot round timeout");
                outcome = "Timeout";
            }
            if (outcome == null) return;
            try { WriteRow(outcome); }
            catch (Exception e)
            {
                Debug.LogError("Bot round row write failed (attempt " + (writeFails + 1) + "/3) for " + BotRoundRunner.Plan.OutputPath + ": " + e.Message);
                if (++writeFails >= 3) { Debug.LogError("Bot collection stopped: could not write " + BotRoundRunner.Plan.OutputPath); BotRoundRunner.Stop(); Destroy(this); }
                return; // retry next frame; the end state persists
            }
            rowWritten = true; // one row per driver, even if Won/Lost and the timeout coincide
            waitLeft = 1f;
            phase = Phase.Wait;
        }

        void Wait()
        {
            waitLeft -= Time.unscaledDeltaTime; // the only unscaled use: the game is frozen after Finish
            if (waitLeft > 0f || restarted) return;
            restarted = true;
            BotRoundRunner.RoundIndex++;
            if (BotRoundRunner.Plan.Rounds > 0 && BotRoundRunner.RoundIndex >= BotRoundRunner.Plan.Rounds) { BotRoundRunner.Complete(); Destroy(this); }
            else game.Restart();
        }

        void WriteRow(string outcome)
        {
            var path = BotRoundRunner.Plan.OutputPath;
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path)));
            if (File.Exists(path) && ReadFirstLine(path) != BotRoundCsv.Header)
                File.Move(path, Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path)), "rounds.old-" + DateTime.UtcNow.ToString("yyyyMMddTHHmmss", System.Globalization.CultureInfo.InvariantCulture) + ".csv"));
            var fresh = !File.Exists(path) || new FileInfo(path).Length == 0;
            var row = BotRoundCsv.Row(BotRoundRunner.SessionId, BotRoundRunner.RoundIndex, seed, BotRoundRunner.Plan.TimeScale, profile, goal, outcome, game.Elapsed,
                game.ShotsFired, game.ShotsHit, dealt, taken, game.TargetsDown, game.Completed, bot.Engagements, bot.FirstShotDelaySum,
                director != null && director.Tactician != null ? director.Tactician.Difficulty.ToString() : "");
            using (var w = new StreamWriter(path, true)) { if (fresh) w.WriteLine(BotRoundCsv.Header); w.WriteLine(row); w.Flush(); }
        }

        static string ReadFirstLine(string path) { using (var r = new StreamReader(path)) return r.ReadLine(); }

        void OnGuardDamaged(float amount) { dealt += amount; }
        void OnPlayerDamaged(float amount) { taken += amount; }

        void OnDestroy()
        {
            if (game == null) return;
            if (game.targets != null) foreach (var t in game.targets) if (t != null && t.health != null) t.health.Damaged -= OnGuardDamaged;
            if (game.player != null) game.player.health.Damaged -= OnPlayerDamaged;
        }
    }
}
