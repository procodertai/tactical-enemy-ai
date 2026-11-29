using System;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace TacticalGame.Editor
{
    public static class PlayerBotChecks
    {
        [MenuItem("Tactical Game/Player Bot/Check bot logic")]
        public static void CheckLogic()
        {
            CheckProfiles();
            CheckAim();
            CheckBrain();
        }

        public static void CheckLogicBatch()
        {
            try { CheckLogic(); EditorApplication.Exit(0); }
            catch (Exception e) { Debug.LogError("FAIL: " + e); EditorApplication.Exit(1); }
        }

        // PROFILES-BEGIN
        static void CheckProfiles()
        {
            var pro = BotProfiles.Mean(BotSkill.Pro); var ama = BotProfiles.Mean(BotSkill.Amateur); var cas = BotProfiles.Mean(BotSkill.Casual);
            Require(pro.ReactionSeconds < ama.ReactionSeconds && ama.ReactionSeconds < cas.ReactionSeconds, "Reaction ordering");
            Require(pro.AimErrorDegrees < ama.AimErrorDegrees && ama.AimErrorDegrees < cas.AimErrorDegrees, "Aim error ordering");
            foreach (BotSkill s in Enum.GetValues(typeof(BotSkill)))
            {
                var a = BotProfiles.Sample(s, new System.Random(7)); var b = BotProfiles.Sample(s, new System.Random(7));
                Require(a.Equals(b), s + " sample determinism");
                var mean = BotProfiles.Mean(s);
                var rng = new System.Random(11);
                const int n = 1000;
                double[] sum = new double[10];
                for (int i = 0; i < n; i++)
                {
                    var p = BotProfiles.Sample(s, rng);
                    Require(p.Skill == s && p.BurstShots == mean.BurstShots && p.ReloadBelow == mean.ReloadBelow && p.CoverChance == mean.CoverChance, s + " copied fields");
                    float[] v = { p.ReactionSeconds, p.AimErrorDegrees, p.Overshoot, p.TurnSpeedDegrees, p.BurstPause, p.PeekSeconds, p.MemorySeconds, p.Aggression };
                    float[] lo = { .12f, .1f, 0, 100, .05f, .3f, 1, .2f }, hi = { .8f, 8, .6f, 900, 1, 3, 10, .9f };
                    for (int k = 0; k < v.Length; k++) { Require(v[k] >= lo[k] && v[k] <= hi[k], s + " clip field " + k + " = " + v[k]); sum[k] += v[k]; }
                }
                float[] m = { mean.ReactionSeconds, mean.AimErrorDegrees, mean.Overshoot, mean.TurnSpeedDegrees, mean.BurstPause, mean.PeekSeconds, mean.MemorySeconds, mean.Aggression };
                for (int k = 0; k < m.Length; k++) Require(Math.Abs(sum[k] / n - m[k]) <= .05 * m[k], s + " mean field " + k + ": " + sum[k] / n + " vs " + m[k]);
            }
            var r = new System.Random(3);
            var skills = new int[3]; for (int i = 0; i < 3000; i++) skills[(int)BotProfiles.PickSkill(r)]++;
            foreach (var c in skills) Require(Math.Abs(c - 1000) <= 90, "PickSkill spread " + c);
            var goals = new int[2]; for (int i = 0; i < 2000; i++) goals[(int)BotProfiles.PickGoal(r)]++;
            foreach (var c in goals) Require(Math.Abs(c - 1000) <= 90, "PickGoal spread " + c);
            Debug.Log("PASS: player bot profiles");
        }
        // PROFILES-END

        // AIM-BEGIN
        static void CheckAim()
        {
            var amateur = BotProfiles.Mean(BotSkill.Amateur);
            var tgt = new Vector2(40, -5);

            // No move during reaction: 0.3 s at dt 0.1 -> three zero steps, then movement.
            var rp = amateur; rp.ReactionSeconds = 0.3f; rp.AimErrorDegrees = 0;
            var rs = BotAim.Acquire(Vector2.zero, tgt, rp, new System.Random(1));
            for (int i = 0; i < 3; i++) Require(BotAim.Step(ref rs, Vector2.zero, tgt, rp, 0.1f) == Vector2.zero, "Moved during reaction " + i);
            Require(BotAim.Step(ref rs, Vector2.zero, tgt, rp, 0.1f) != Vector2.zero, "No move after reaction");

            // Pause: dt 0 changes nothing, both during and after reaction.
            var ps = BotAim.Acquire(Vector2.zero, tgt, amateur, new System.Random(1));
            float before = ps.ReactLeft;
            Require(BotAim.Step(ref ps, Vector2.zero, tgt, amateur, 0f) == Vector2.zero && ps.ReactLeft == before, "Pause changed state");

            // Converges + speed cap + overshoot peak (offsets from the real sampled Acquire).
            var op = amateur; op.Overshoot = 0.3f;
            var os = BotAim.Acquire(Vector2.zero, tgt, op, new System.Random(5));
            var goal = tgt + os.Offset;
            var cur = Vector2.zero; float peak = 0;
            for (int i = 0; i < 2000 && !os.Settled; i++)
            {
                var d = BotAim.Step(ref os, cur, tgt, op, 0.02f);
                Require(d.magnitude <= op.TurnSpeedDegrees * 0.02f + 1e-4f, "Speed cap exceeded");
                cur += d; peak = Mathf.Max(peak, cur.x);
            }
            Require(os.Settled && (cur - goal).magnitude < 0.5f, "Did not converge: " + cur + " vs " + goal);
            Require(peak > goal.x, "No overshoot: peak " + peak + " goal " + goal.x);
            Require(BotAim.OnTarget(cur, tgt, os, 0.6f), "OnTarget false after settle");

            // Pro < Amateur < Casual with zero offsets; scale invariance dt 0.02 vs 0.08.
            float[] t = new float[3];
            foreach (BotSkill sk in Enum.GetValues(typeof(BotSkill)))
            {
                var p = BotProfiles.Mean(sk); p.AimErrorDegrees = 0;
                t[(int)sk] = SettleTime(p, 0.02f);
            }
            Require(t[0] < t[1] && t[1] < t[2], "Settle ordering " + t[0] + " " + t[1] + " " + t[2]);
            foreach (BotSkill sk in Enum.GetValues(typeof(BotSkill)))
            {
                var p = BotProfiles.Mean(sk);
                float a = SettleTime(p, 0.02f), b = SettleTime(p, 0.08f);
                Require(Mathf.Abs(a - b) <= 0.1f, sk + " scale invariance " + a + " vs " + b);
            }

            // Wrap: 170 -> -170 goes +20 through 180.
            var wp = amateur; wp.ReactionSeconds = 0; wp.AimErrorDegrees = 0; wp.Overshoot = 0;
            var wt = new Vector2(-170, 0); var wc = new Vector2(170, 0);
            var ws = BotAim.Acquire(wc, wt, wp, new System.Random(1));
            Require(BotAim.Step(ref ws, wc, wt, wp, 0.02f).x > 0, "Wrap went the long way");
            Debug.Log("PASS: player bot aim");
        }

        static float SettleTime(BotProfile p, float dt)
        {
            var target = new Vector2(40, -5); var cur = Vector2.zero;
            var s = BotAim.Acquire(cur, target, p, new System.Random(9));
            float time = 0;
            for (int i = 0; i < 100000 && !s.Settled; i++) { cur += BotAim.Step(ref s, cur, target, p, dt); time += dt; }
            Require(s.Settled, "SettleTime never settled");
            return time;
        }
        // AIM-END

        // BRAIN-BEGIN
        static BotSenses Senses() { return new BotSenses { Ammo = 24, Magazine = 24, Reserve = 48, Health01 = 1f }; }

        static void CheckBrain()
        {
            var pro = BotProfiles.Mean(BotSkill.Pro); pro.CoverChance = .9f; pro.ReloadBelow = .5f; pro.Aggression = .55f; pro.MemorySeconds = 6;
            var cas = BotProfiles.Mean(BotSkill.Casual);
            var s = Senses();

            // 1. reloading: cover if available and rolled, else keep reloading.
            var r1 = s; r1.IsReloading = true; r1.CoverAvailable = true;
            Require(BotBrain.Decide(r1, pro, .5) == BotIntent.TakeCover, "R1 cover");
            Require(BotBrain.Decide(r1, pro, .95) == BotIntent.Reload, "R1 roll miss");
            r1.CoverAvailable = false;
            Require(BotBrain.Decide(r1, pro, .5) == BotIntent.Reload, "R1 no cover");

            // 2. empty magazine with reserve.
            var r2 = s; r2.Ammo = 0; r2.CoverAvailable = true;
            Require(BotBrain.Decide(r2, pro, .5) == BotIntent.Reload, "R2 unseen reloads");
            r2.SeesGuard = true;
            Require(BotBrain.Decide(r2, pro, .5) == BotIntent.TakeCover, "R2 seen cover");
            Require(BotBrain.Decide(r2, pro, .95) == BotIntent.Reload, "R2 seen roll miss");
            r2.CoverAvailable = false;
            Require(BotBrain.Decide(r2, pro, .5) == BotIntent.Reload, "R2 seen no cover");

            // 3. hurt or pinned in the open.
            var r3 = s; r3.SeesGuard = true; r3.CoverAvailable = true; r3.Health01 = .3f;
            Require(BotBrain.Decide(r3, pro, .5) == BotIntent.TakeCover, "R3 low health");
            Require(BotBrain.Decide(r3, pro, .95) == BotIntent.Engage, "R3 roll miss");
            r3.CoverAvailable = false;
            Require(BotBrain.Decide(r3, pro, .5) == BotIntent.Engage, "R3 no cover");
            var r3b = s; r3b.SeesGuard = true; r3b.CoverAvailable = true; r3b.UnderFire = true;
            Require(BotBrain.Decide(r3b, pro, .5) == BotIntent.TakeCover, "R3 under fire in open");
            r3b.InCover = true;
            Require(BotBrain.Decide(r3b, pro, .5) == BotIntent.Engage, "R3 under fire in cover");
            var low = s; low.SeesGuard = true; low.CoverAvailable = true; low.Health01 = .3f;
            Require(BotBrain.Decide(low, pro, .5) == BotIntent.TakeCover && BotBrain.Decide(low, cas, .5) == BotIntent.Engage, "Pro covers at low health, Casual engages");

            // 4. engage.
            var r4 = s; r4.SeesGuard = true;
            Require(BotBrain.Decide(r4, pro, .5) == BotIntent.Engage, "R4 engage");

            // No reserve: never Engage on an empty gun.
            var nr = s; nr.SeesGuard = true; nr.Ammo = 0; nr.Reserve = 0;
            Require(BotBrain.Decide(nr, pro, .5) == BotIntent.Advance, "Empty gun, no reserve advances");
            nr.CoverAvailable = true; nr.Health01 = .3f;
            Require(BotBrain.Decide(nr, pro, .5) == BotIntent.TakeCover, "Empty gun, no reserve, hurt covers");

            // 5. tactical reload (strict <).
            var r5 = s; r5.Ammo = 11;
            Require(BotBrain.Decide(r5, pro, .5) == BotIntent.Reload, "R5 11/24 reloads");
            r5.Ammo = 12;
            Require(BotBrain.Decide(r5, pro, .5) == BotIntent.Advance, "R5 12/24 does not");
            r5.Ammo = 11; r5.Reserve = 0;
            Require(BotBrain.Decide(r5, pro, .5) == BotIntent.Advance, "R5 no reserve");
            var cr = s; cr.Ammo = 1;
            Require(BotBrain.Decide(cr, cas, .5) != BotIntent.Reload, "Casual never tactical-reloads");

            // 6. search on fresh memory.
            var r6 = s; r6.HasMemory = true; r6.MemoryAge = 1; r6.Goal = BotGoal.Hunt;
            var shy = pro; shy.Aggression = .4f; var bold = pro; bold.Aggression = .6f;
            Require(BotBrain.Decide(r6, shy, .5) == BotIntent.Search, "R6 hunt, low aggression");
            r6.Goal = BotGoal.Objective;
            Require(BotBrain.Decide(r6, shy, .5) == BotIntent.Advance, "R6 objective, .4");
            Require(BotBrain.Decide(r6, bold, .5) == BotIntent.Search, "R6 objective, .6");
            r6.MemoryAge = 6;
            Require(BotBrain.Decide(r6, bold, .5) == BotIntent.Advance, "R6 stale memory");
            r6.MemoryAge = 1; r6.HasMemory = false;
            Require(BotBrain.Decide(r6, bold, .5) == BotIntent.Advance, "R6 no memory");

            // 7. default.
            Require(BotBrain.Decide(s, pro, .5) == BotIntent.Advance, "R7 advance");
            Debug.Log("PASS: player bot brain");
        }
        // BRAIN-END

        // SMOKE-BEGIN
        const string ScenePath = "Assets/TacticalGame/Scenes/SquadTacticsDemo.unity", SmokeOutput = "Artifacts/bot-checks/smoke.txt";
        const float SmokeGameSeconds = 120f, SmokeWallSeconds = 240f, StuckWindow = 10f;
        static bool smokeRunning, prevOptionsEnabled, smokeBegun;
        static EnterPlayModeOptions prevOptions;
        static float startTime, windowStart, maxMoved;
        static double smokeStarted;
        static Vector3 startPos, windowPos;
        static int shots, lastTotal;
        static bool engaged;
        static PlayerBot smokeBot;

        [MenuItem("Tactical Game/Player Bot/Run bot smoke check")]
        public static void RunSmokeCheck()
        {
            if (smokeRunning || EditorApplication.isPlayingOrWillChangePlaymode)
                throw new InvalidOperationException("Stop Play mode before running the bot smoke check.");
            if (!Application.isBatchMode && !EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
            EditorSceneManager.OpenScene(ScenePath);
            prevOptionsEnabled = EditorSettings.enterPlayModeOptionsEnabled;
            prevOptions = EditorSettings.enterPlayModeOptions;
            EditorSettings.enterPlayModeOptionsEnabled = true;
            EditorSettings.enterPlayModeOptions = EnterPlayModeOptions.DisableDomainReload;
            smokeStarted = EditorApplication.timeSinceStartup;
            smokeRunning = true; smokeBegun = false; smokeBot = null; shots = 0; engaged = false; maxMoved = 0f;
            EditorApplication.update += SmokeTick;
            EditorApplication.isPlaying = true;
        }

        public static void RunSmokeBatch() { RunSmokeCheck(); }

        static void SmokeTick()
        {
            string failure = null;
            bool done = false;
            try
            {
                if (EditorApplication.timeSinceStartup - smokeStarted > SmokeWallSeconds) throw new TimeoutException("Smoke check exceeded its wall time limit.");
                if (smokeBegun && !EditorApplication.isPlaying) throw new Exception("Play mode ended before the run finished.");
                var game = GameSession.Instance;
                if (!EditorApplication.isPlaying || game == null) return;
                if (!smokeBegun)
                {
                    if (game.State != RoundState.Briefing) return;
                    game.Begin();
                    var director = UnityEngine.Object.FindFirstObjectByType<SquadDemoDirector>();
                    if (director == null) throw new Exception("No SquadDemoDirector in the scene.");
                    director.SetManualControl(true);
                    smokeBot = game.player.gameObject.AddComponent<PlayerBot>();
                    smokeBot.Configure(BotProfiles.Mean(BotSkill.Pro), BotGoal.Objective, 1);
                    startTime = windowStart = Time.time;
                    startPos = windowPos = game.player.transform.position;
                    lastTotal = game.player.rifle.Ammo + game.player.rifle.Reserve;
                    smokeBegun = true;
                    return;
                }
                Time.timeScale = game.State == RoundState.Playing ? 4f : Time.timeScale; // the demo director resets it to 1 every frame
                var player = game.player;
                if (player.health.invulnerable) throw new Exception("Player became invulnerable while the bot drives.");
                var pos = player.transform.position;
                maxMoved = Mathf.Max(maxMoved, (pos - startPos).magnitude);
                int total = player.rifle.Ammo + player.rifle.Reserve;
                if (total < lastTotal) shots += lastTotal - total;
                lastTotal = total;
                engaged |= smokeBot.Intent == BotIntent.Engage || smokeBot.Engagements > 0;
                if ((pos - windowPos).magnitude > 0.5f || smokeBot.Intent == BotIntent.Engage || smokeBot.Intent == BotIntent.TakeCover) { windowPos = pos; windowStart = Time.time; }
                else if (Time.time - windowStart >= StuckWindow) throw new Exception("Bot did not move for " + StuckWindow + " s (intent " + smokeBot.Intent + ").");
                if (game.State == RoundState.Won || game.State == RoundState.Lost || Time.time - startTime >= SmokeGameSeconds) { done = true; }
            }
            catch (Exception e) { failure = e.ToString(); done = true; }
            if (done) FinishSmoke(failure);
        }

        static void FinishSmoke(string failure)
        {
            EditorApplication.update -= SmokeTick;
            smokeRunning = false;
            try
            {
                var g = GameSession.Instance;
                if (failure == null)
                {
                    bool terminal = false;
                    if (g != null) foreach (var t in g.objectives) terminal |= t.Completed;
                    if (shots < 1) failure = "Bot never fired.";
                    else if (!terminal && !engaged) failure = "No terminal completed and no engagement.";
                    else if (maxMoved <= 5f) failure = "Bot moved only " + maxMoved + " m.";
                }
                string report = (failure == null ? "PASS" : "FAIL") + ": player bot smoke\nshots=" + shots + " moved=" + maxMoved.ToString("0.0") + " engaged=" + engaged +
                    " engagements=" + (smokeBot != null ? smokeBot.Engagements : 0) + (failure != null ? "\n" + failure : "") + "\n";
                Directory.CreateDirectory(Path.GetDirectoryName(SmokeOutput));
                File.WriteAllText(SmokeOutput, report);
                if (failure == null) Debug.Log("PASS: player bot smoke"); else Debug.LogError("FAIL: " + failure);
            }
            catch (Exception e) { failure = e.ToString(); Debug.LogException(e); }
            finally
            {
                Time.timeScale = 1f;
                EditorApplication.isPlaying = false;
                EditorSettings.enterPlayModeOptionsEnabled = prevOptionsEnabled;
                EditorSettings.enterPlayModeOptions = prevOptions;
                if (Application.isBatchMode) EditorApplication.delayCall += () => EditorApplication.Exit(failure == null ? 0 : 1);
            }
        }
        // SMOKE-END

        // ROUNDS-BEGIN
        const string RoundsCsv = "Artifacts/bot-checks/rounds-check.csv", RerunCsv = "Artifacts/bot-checks/rounds-rerun.csv", RoundsOutput = "Artifacts/bot-checks/rounds.txt";
        static bool roundsRunning, roundsPrevEnabled, roundsFinished, scaleSampled, pauseTested, pausing, toggleTested, rerun, roundsSeen;
        static EnterPlayModeOptions roundsPrevOptions;
        static double roundsStarted, pausedAt;
        static float scaleAtFinish, toggledPitch;
        static PlayerBot toggledBot;

        [MenuItem("Tactical Game/Player Bot/Run round runner check")]
        public static void RunRoundsCheck()
        {
            if (roundsRunning || smokeRunning || suiteRunning || EditorApplication.isPlayingOrWillChangePlaymode)
                throw new InvalidOperationException("Stop Play mode before running the round runner check.");
            if (!Application.isBatchMode && !EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
            EditorSceneManager.OpenScene(ScenePath);
            Directory.CreateDirectory(Path.GetDirectoryName(RoundsCsv));
            File.Delete(RoundsCsv); File.Delete(RerunCsv);
            roundsPrevEnabled = EditorSettings.enterPlayModeOptionsEnabled;
            roundsPrevOptions = EditorSettings.enterPlayModeOptions;
            EditorSettings.enterPlayModeOptionsEnabled = true;
            EditorSettings.enterPlayModeOptions = EnterPlayModeOptions.DisableDomainReload;
            roundsStarted = EditorApplication.timeSinceStartup;
            roundsRunning = true; roundsFinished = scaleSampled = pauseTested = pausing = toggleTested = rerun = roundsSeen = false;
            var plan = BotRunPlan.Default;
            plan.Rounds = 3; plan.BaseSeed = 100; plan.TimeScale = 4f; plan.MaxRoundSeconds = 40f; plan.OutputPath = RoundsCsv;
            BotRoundRunner.Finished += OnRoundsFinished;
            BotRoundRunner.Start(plan);
            EditorApplication.update += RoundsTick;
            EditorApplication.isPlaying = true;
        }

        public static void RunRoundsBatch() { RunRoundsCheck(); }

        static void OnRoundsFinished() { roundsFinished = true; scaleAtFinish = Time.timeScale; }

        static void RoundsTick()
        {
            string failure = null;
            bool done = false;
            try
            {
                if (EditorApplication.timeSinceStartup - roundsStarted > 300) throw new TimeoutException("Round runner check exceeded its wall time limit.");
                var game = GameSession.Instance;
                if (!EditorApplication.isPlaying) { if (roundsSeen) throw new Exception("Play mode ended before the run finished."); return; }
                if (game == null) return;
                roundsSeen = true;
                if (roundsFinished)
                {
                    Require(scaleAtFinish == 1f && Time.timeScale == 1f, "Time scale not restored after Finished: " + scaleAtFinish + "/" + Time.timeScale);
                    if (!rerun)
                    {
                        CheckRoundRows();
                        rerun = true; roundsFinished = false;
                        var plan = BotRunPlan.Default;
                        plan.Rounds = 1; plan.BaseSeed = 100; plan.TimeScale = 4f; plan.MaxRoundSeconds = 40f; plan.OutputPath = RerunCsv;
                        BotRoundRunner.Start(plan);
                        game.Restart();
                        return;
                    }
                    var a = File.ReadAllLines(RoundsCsv)[1].Split(','); var b = File.ReadAllLines(RerunCsv)[1].Split(',');
                    for (int i = 4; i <= 16; i++) Require(a[i] == b[i], "Seed 100 rerun differs in column " + i + ": " + a[i] + " vs " + b[i]);
                    done = true;
                }
                else if (!rerun && game.player != null)
                {
                    int round = BotRoundRunner.RoundIndex;
                    bool playing = game.State == RoundState.Playing;
                    if (round == 0 && playing && !scaleSampled && game.Elapsed > 1f)
                    {
                        Require(Mathf.Approximately(Time.timeScale, 4f), "Time scale mid-round was " + Time.timeScale);
                        scaleSampled = true;
                    }
                    if (round == 1 && !pauseTested && !pausing && playing && game.Elapsed > 2f) { game.Pause(); pausing = true; pausedAt = EditorApplication.timeSinceStartup; }
                    else if (pausing && playing) { Require(EditorApplication.timeSinceStartup - pausedAt <= .5, "Not resumed within 0.5 s of focus loss"); pausing = false; pauseTested = true; }
                    else if (pausing && EditorApplication.timeSinceStartup - pausedAt > .5) throw new Exception("Still paused 0.5 s after simulated focus loss.");
                    if (round == 2 && !toggleTested && playing && game.Elapsed > 2f && toggledBot == null)
                    {
                        toggledBot = game.player.GetComponent<PlayerBot>();
                        toggledPitch = game.player.Pitch;
                        toggledBot.enabled = false;
                    }
                    else if (toggledBot != null)
                    {
                        Require(!game.player.BotDriven && !game.player.rifle.BotAiming, "Bot flags not cleared after disabling the bot.");
                        Require(Mathf.Abs(Mathf.DeltaAngle(toggledPitch, game.player.Pitch)) < .01f, "Pitch jumped on bot toggle: " + toggledPitch + " -> " + game.player.Pitch);
                        toggledBot.enabled = true; toggledBot = null; toggleTested = true;
                    }
                }
            }
            catch (Exception e) { failure = e.ToString(); done = true; }
            if (done) FinishRounds(failure);
        }

        static void CheckRoundRows()
        {
            Require(scaleSampled && pauseTested && toggleTested, "A mid-round check never ran (scale " + scaleSampled + ", pause " + pauseTested + ", toggle " + toggleTested + ").");
            var lines = File.ReadAllLines(RoundsCsv);
            Require(lines.Length == 4 && lines[0] == BotRoundCsv.Header, "Expected header + 3 rows, got " + lines.Length);
            for (int i = 0; i < 3; i++)
            {
                var c = lines[i + 1].Split(',');
                Require(c.Length == lines[0].Split(',').Length, "Row " + i + " column count");
                Require(c[1] == i.ToString() && c[2] == (100 + i).ToString(), "Row " + i + " id/seed: " + c[1] + "/" + c[2]);
            }
        }

        static void FinishRounds(string failure)
        {
            EditorApplication.update -= RoundsTick;
            BotRoundRunner.Finished -= OnRoundsFinished;
            roundsRunning = false;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(RoundsOutput));
                File.WriteAllText(RoundsOutput, (failure == null ? "PASS" : "FAIL") + ": player bot rounds\n" + failure);
                if (failure == null) Debug.Log("PASS: player bot rounds"); else Debug.LogError("FAIL: " + failure);
            }
            catch (Exception e) { failure = e.ToString(); Debug.LogException(e); }
            finally
            {
                BotRoundRunner.Stop();
                EditorApplication.isPlaying = false;
                EditorSettings.enterPlayModeOptionsEnabled = roundsPrevEnabled;
                EditorSettings.enterPlayModeOptions = roundsPrevOptions;
                if (Application.isBatchMode) EditorApplication.delayCall += () => EditorApplication.Exit(failure == null ? 0 : 1);
            }
        }
        // ROUNDS-END

        // SUITE-BEGIN
        // Long multi-run checks share one driver: a queue of single BotRunPlans chained through BotRoundRunner.Finished.
        const double TierWallSeconds = 3 * 3600, TimeScaleWallSeconds = 4 * 3600;
        const string TiersCsv = "Artifacts/bot-checks/tiers-rounds.csv", Scale1Csv = "Artifacts/bot-checks/timescale-1x.csv", Scale4Csv = "Artifacts/bot-checks/timescale-4x.csv";
        static bool suiteRunning, suitePrevEnabled, suiteFinished, suiteSeen;
        static EnterPlayModeOptions suitePrevOptions;
        static double suiteStarted, suiteWall;
        static int suiteNext;
        static string suiteName, suiteOutput;
        static System.Collections.Generic.List<BotRunPlan> suitePlans;
        static Func<string> suiteEvaluate;

        // Tier check: 3 tiers x 20 rounds, one chained single-round plan each; goal alternates by round (even Objective, odd Hunt).
        [MenuItem("Tactical Game/Player Bot/Run tier sanity check")]
        public static void RunTierCheck()
        {
            var plans = new System.Collections.Generic.List<BotRunPlan>();
            int k = 0;
            foreach (BotSkill s in Enum.GetValues(typeof(BotSkill)))
                for (int i = 0; i < 20; i++, k++)
                {
                    var p = BotRunPlan.Default;
                    p.Rounds = 1; p.BaseSeed = 1000 + k; p.TimeScale = 4f; p.MaxRoundSeconds = 180f; p.OutputPath = TiersCsv;
                    p.ForceSkill = s; p.ForceGoal = i % 2 == 0 ? BotGoal.Objective : BotGoal.Hunt;
                    plans.Add(p);
                }
            StartSuite("tiers", plans, TierWallSeconds, () =>
            {
                var failures = new System.Collections.Generic.List<string>();
                string table = BotTierStats.TierReport(BotTierStats.Parse(File.ReadAllLines(TiersCsv)), failures);
                return Report("player bot tiers", table, failures);
            });
        }

        // Time-scale check: the same 20 seeds (tiers from the seed) at 1x then 4x.
        [MenuItem("Tactical Game/Player Bot/Run time-scale check")]
        public static void RunTimeScaleCheck()
        {
            var plans = new System.Collections.Generic.List<BotRunPlan>();
            foreach (float scale in new[] { 1f, 4f })
            {
                var p = BotRunPlan.Default;
                p.Rounds = 20; p.BaseSeed = 2000; p.TimeScale = scale; p.MaxRoundSeconds = 180f; p.OutputPath = scale == 1f ? Scale1Csv : Scale4Csv;
                plans.Add(p);
            }
            StartSuite("timescale", plans, TimeScaleWallSeconds, () =>
            {
                var failures = new System.Collections.Generic.List<string>();
                string table = BotTierStats.ScaleReport(BotTierStats.Parse(File.ReadAllLines(Scale1Csv)), BotTierStats.Parse(File.ReadAllLines(Scale4Csv)), failures);
                return Report("player bot time scale", table, failures);
            });
        }

        public static void RunTierBatch() { RunTierCheck(); }
        public static void RunTimeScaleBatch() { RunTimeScaleCheck(); }

        static string Report(string title, string table, System.Collections.Generic.List<string> failures)
        {
            string text = (failures.Count == 0 ? "PASS" : "FAIL") + ": " + title + "\n" + table + string.Join("\n", failures) + "\n";
            File.WriteAllText(suiteOutput, text);
            if (failures.Count == 0) Debug.Log("PASS: " + title + "\n" + table); else Debug.LogError("FAIL: " + title + "\n" + table + string.Join("\n", failures));
            return failures.Count == 0 ? null : string.Join("; ", failures);
        }

        static void StartSuite(string name, System.Collections.Generic.List<BotRunPlan> plans, double wall, Func<string> evaluate)
        {
            if (suiteRunning || roundsRunning || smokeRunning || EditorApplication.isPlayingOrWillChangePlaymode)
                throw new InvalidOperationException("Stop Play mode before running the " + name + " check.");
            if (!Application.isBatchMode && !EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
            EditorSceneManager.OpenScene(ScenePath);
            suiteOutput = "Artifacts/bot-checks/" + name + ".txt";
            Directory.CreateDirectory(Path.GetDirectoryName(suiteOutput));
            foreach (var p in plans) File.Delete(p.OutputPath); // fresh CSVs: old collection rows must not leak into the statistics
            suitePrevEnabled = EditorSettings.enterPlayModeOptionsEnabled;
            suitePrevOptions = EditorSettings.enterPlayModeOptions;
            EditorSettings.enterPlayModeOptionsEnabled = true;
            EditorSettings.enterPlayModeOptions = EnterPlayModeOptions.DisableDomainReload;
            suiteStarted = EditorApplication.timeSinceStartup;
            suiteName = name; suiteWall = wall; suitePlans = plans; suiteEvaluate = evaluate;
            suiteRunning = true; suiteFinished = suiteSeen = false; suiteNext = 1;
            BotRoundRunner.Finished += OnSuiteFinished;
            BotRoundRunner.Start(plans[0]);
            EditorApplication.update += SuiteTick;
            EditorApplication.isPlaying = true;
        }

        static void OnSuiteFinished() { suiteFinished = true; }

        static void SuiteTick()
        {
            string failure = null;
            bool done = false;
            try
            {
                if (EditorApplication.timeSinceStartup - suiteStarted > suiteWall) throw new TimeoutException("The " + suiteName + " check exceeded its wall time limit.");
                var game = GameSession.Instance;
                if (!EditorApplication.isPlaying) { if (suiteSeen) throw new Exception("Play mode ended before the run finished."); return; }
                if (game == null) return;
                suiteSeen = true;
                if (!suiteFinished) return;
                suiteFinished = false;
                if (suiteNext < suitePlans.Count) { BotRoundRunner.Start(suitePlans[suiteNext++]); game.Restart(); }
                else done = true;
            }
            catch (Exception e) { failure = e.ToString(); done = true; }
            if (done) FinishSuite(failure);
        }

        static void FinishSuite(string failure)
        {
            EditorApplication.update -= SuiteTick;
            BotRoundRunner.Finished -= OnSuiteFinished;
            suiteRunning = false;
            try
            {
                if (failure == null) failure = suiteEvaluate();
                else { File.WriteAllText(suiteOutput, "FAIL: " + suiteName + "\n" + failure); Debug.LogError("FAIL: " + failure); }
            }
            catch (Exception e) { failure = e.ToString(); Debug.LogException(e); }
            finally
            {
                BotRoundRunner.Stop();
                EditorApplication.isPlaying = false;
                EditorSettings.enterPlayModeOptionsEnabled = suitePrevEnabled;
                EditorSettings.enterPlayModeOptions = suitePrevOptions;
                if (Application.isBatchMode) EditorApplication.delayCall += () => EditorApplication.Exit(failure == null ? 0 : 1);
            }
        }
        // SUITE-END

        static void Require(bool condition, string message) { if (!condition) throw new Exception(message); }
    }
}
