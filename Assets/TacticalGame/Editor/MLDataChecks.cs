using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace TacticalGame.Editor
{
    public static class MLDataChecks
    {
        [MenuItem("Tactical Game/ML Data/Check logging logic")]
        public static void CheckLogic()
        {
            Debug.Log("ML-LOGIC-BEGIN");
            CheckExplore();
            CheckReward();
            CheckCsv();
            CheckStats();
            CheckTrialSampler();
            CheckTrialSetters();
            Debug.Log("ML-LOGIC-END");
        }

        public static void CheckLogicBatch()
        {
            try { CheckLogic(); EditorApplication.Exit(0); }
            catch (Exception e) { Debug.LogError("FAIL: " + e); EditorApplication.Exit(1); }
        }

        static void CheckTrialSampler()
        {
            string err;
            var missing = Path.Combine(Path.GetTempPath(), "no-such-dir-" + Guid.NewGuid().ToString("N"), "t.json");
            Require(MLTrialSampler.Load(missing, out err) == null && !string.IsNullOrEmpty(err), "trial load missing path");

            var f = new TrialSituationFile { situations = new TrialSituation[50] };
            for (int i = 0; i < f.situations.Length; i++) f.situations[i] = new TrialSituation { ammo = i, weight = 1f };
            Require(MLTrialSampler.Pick(f, 3, 100) == MLTrialSampler.Pick(f, 3, 100), "pick deterministic");
            bool differs = false;
            for (int g = 1; g < 10; g++) if (MLTrialSampler.Pick(f, g, 100) != MLTrialSampler.Pick(f, 0, 100)) differs = true;
            Require(differs, "pick differs across groups");

            var tmp = Path.Combine(Path.GetTempPath(), "trial-empty-" + Guid.NewGuid().ToString("N") + ".json");
            File.WriteAllText(tmp, "{\"version\":1,\"situations\":[]}");
            try { Require(MLTrialSampler.Load(tmp, out err) == null && !string.IsNullOrEmpty(err), "trial load empty file"); }
            finally { File.Delete(tmp); }

            var g10 = new TrialSituationFile { situations = new TrialSituation[10] };
            for (int i = 0; i < 10; i++) g10.situations[i] = new TrialSituation { stratum = i == 0 ? "rare" : "common", weight = i == 0 ? 0.01f : 1f };
            int rare = 0;
            for (int g = 0; g < 1000; g++) if (MLTrialSampler.Pick(g10, g, 7).stratum == "rare") rare++;
            Require(rare >= 50 && rare <= 150, "pick ignores weight, rare share " + rare);

            Require(MLTrialSampler.Difficulty(0) == "Easy" && MLTrialSampler.Difficulty(1) == "Medium"
                && MLTrialSampler.Difficulty(2) == "Hard" && MLTrialSampler.Difficulty(3) == "Easy", "difficulty cycle");
            var dp = BotRunPlan.Default;
            Require(dp.StepDt == 0f && !dp.RotateDifficulty, "default plan: StepDt 0, no rotation");
            for (int r = 0; r < 4; r++) Require(MLTrialSampler.Difficulties[1 + r % 2] == new[] { "Medium", "Hard", "Medium", "Hard" }[r], "round difficulty " + r);
            Require(MLTrialSampler.SameAvailability(new[] { true, false }, new[] { true, false }), "same availability");
            Require(!MLTrialSampler.SameAvailability(new[] { true, false }, new[] { true, true }), "diff availability");
            Require(!MLTrialSampler.SameAvailability(new[] { true }, new[] { true, true }), "diff availability length");

            var tc = MLCsv.TrialColumns;
            Require(tc.Take(MLCsv.ContextColumns.Length).SequenceEqual(MLCsv.ContextColumns), "trial starts with context");
            Require(tc[tc.Length - 1] == "reward", "trial ends with reward");
            Require(tc.Distinct().Count() == tc.Length, "trial columns unique");
            Require(System.Array.IndexOf(tc, "bot_aware") == System.Array.IndexOf(tc, "group_valid") - 1, "bot_aware sits before group_valid");
        }

        // Trial setup aids: clamped, and SetCurrent raises no Damaged event.
        static void CheckTrialSetters()
        {
            var go = new GameObject("trial-setters-check");
            try
            {
                var w = go.AddComponent<EnemyWeapon>();
                var h = go.GetComponent<Health>();
                int damaged = 0; h.Damaged += _ => damaged++;
                h.SetCurrent(150f); Require(h.Current == h.maximum, "SetCurrent clamps high");
                h.SetCurrent(-5f); Require(h.Current == 0f, "SetCurrent clamps low");
                h.SetCurrent(40f); Require(h.Current == 40f, "SetCurrent value");
                Require(damaged == 0, "SetCurrent fires no Damaged");
                w.SetAmmo(99, 7); Require(w.Ammo == w.magazineSize && w.Reserve == 7, "SetAmmo clamps to magazine");
                w.SetAmmo(-3, -1); Require(w.Ammo == 0 && w.Reserve == 0, "SetAmmo clamps low");
                w.SetAmmo(2, 10); Require(w.Ammo == 2 && w.Reserve == 10, "SetAmmo value");
            }
            finally { UnityEngine.Object.DestroyImmediate(go); }
        }

        static void CheckReward()
        {
            Require(MLReward.Action(10, 20, false) == 0, "reward action neutral");
            Require(MLReward.Action(0, 100, true) == -100, "reward action death");
            Require(MLReward.Outcome("Lost") == 100, "reward outcome lost");
            Require(MLReward.Outcome("Won") == -100, "reward outcome won");
            Require(MLReward.Outcome("Timeout") == 0, "reward outcome timeout");
            Require(MLReward.Squad(80f, 100f, 2) == -70f, "squad action reward sums guard death penalties");
            MLActionComparison.CheckLogic();
        }

        static void CheckExplore()
        {
            var one = MLExplore.Choose(new[] { true, true }, 1, new System.Random(1), 0f);
            Require(one.Index == 1 && !one.Explored && one.Propensity == 1f, "rate 0");

            var av = new[] { true, true, false, true };
            var rng = new System.Random(7);
            int explored = 0; const int n = 100000;
            for (int i = 0; i < n; i++)
            {
                var p = MLExplore.Choose(av, 0, rng, 0.2f);
                Require(p.Index != 2, "returned unavailable index");
                if (p.Explored) explored++;
                float want = p.Index == 0 ? 0.8f + 0.2f / 3 : 0.2f / 3;
                Require(Math.Abs(p.Propensity - want) < 1e-6, "propensity " + p.Index + " = " + p.Propensity);
            }
            float share = explored / (float)n;
            Require(share >= 0.19f && share <= 0.21f, "explored share " + share);
            Require(Math.Abs((0.8f + 0.2f / 3) + 2 * (0.2f / 3) - 1f) < 1e-6, "propensities sum");

            bool threw = false;
            try { MLExplore.Choose(new[] { false, true }, 0, new System.Random(1), 0.2f); } catch (ArgumentException) { threw = true; }
            Require(threw, "unavailable utility index must throw");

            Require(!MLExplore.KeepOverride(false, 1f, 2f, false), "override unavailable");
            Require(!MLExplore.KeepOverride(true, 1f, 2f, true), "override forced");
            Require(!MLExplore.KeepOverride(false, 2f, 2f, true), "override expired");
            Require(MLExplore.KeepOverride(false, 1f, 2f, true), "override kept");

            Require(MLExplore.Swing(10, 4, true, 100) == -94f, "swing died");
            Require(MLExplore.Swing(10, 4, false, 100) == 6f, "swing alive");
            Debug.Log("PASS ml-explore");
        }

        static void CheckStats()
        {
            var b = new double[] { 3, -1, 7, 2, 0, 9, -4, 5, 1, 6 };
            double lo, hi;
            MLStats.BootstrapDiffCI(b, (double[])b.Clone(), 10000, 20261128, out lo, out hi);
            Require(lo <= 0 && hi >= 0, "identical samples CI must contain 0: " + lo + ".." + hi);
            var a = b.Select(v => v + 5).ToArray();
            MLStats.BootstrapDiffCI(a, b, 10000, 20261128, out lo, out hi);
            Require(lo >= 4.9 && hi <= 5.1, "a = b + 5 CI " + lo + ".." + hi);
            double lo2, hi2;
            MLStats.BootstrapDiffCI(a, b, 10000, 20261128, out lo2, out hi2);
            Require(lo == lo2 && hi == hi2, "same seed must give the same CI");
            Require(Math.Abs(MLStats.Mean(b) - 2.8) < 1e-12, "mean");
            Debug.Log("PASS ml-stats");
        }

        static void CheckCsv()
        {
            var old = CultureInfo.CurrentCulture;
            try
            {
                CultureInfo.CurrentCulture = new CultureInfo("de-DE");
                Require(MLCsv.F(1.5f) == "1.5", "F invariant culture");
                Require(MLCsv.F((float?)null) == "", "F null");
                Require(MLCsv.F(float.NaN) == "", "F NaN");
            }
            finally { CultureInfo.CurrentCulture = old; }
            Require(MLCsv.B(true) == "1" && MLCsv.B((bool?)null) == "" && MLCsv.S(null) == "", "B/S");

            Require(MLCsv.ActionColumns.Length == 22 + 42, "action column count " + MLCsv.ActionColumns.Length);
            Require(MLCsv.StrategyColumns.Length == 22 + 30, "strategy column count " + MLCsv.StrategyColumns.Length);
            Require(new System.Collections.Generic.HashSet<string>(MLCsv.ActionColumns).Count == MLCsv.ActionColumns.Length, "dup action column");
            Require(new System.Collections.Generic.HashSet<string>(MLCsv.StrategyColumns).Count == MLCsv.StrategyColumns.Length, "dup strategy column");

            var cols = new[] { "a", "b" };
            Require(MLCsv.Row(cols, new[] { "1", "" }) == "1,", "row join");
            bool t1 = false, t2 = false;
            try { MLCsv.Row(cols, new[] { "1" }); } catch (ArgumentException) { t1 = true; }
            try { MLCsv.Row(cols, new[] { "1", "x,y" }); } catch (ArgumentException) { t2 = true; }
            Require(t1 && t2, "Row must throw on wrong count / comma");
            Debug.Log("PASS ml-csv");
        }

        // SMOKE-BEGIN
        const string ScenePath = "Assets/TacticalGame/Scenes/SquadTacticsDemo.unity", SmokeOutput = "Artifacts/ml-checks/logging-smoke.txt";
        static bool smokeRunning, smokePrevEnabled, smokeFinished, smokeSeen;
        static EnterPlayModeOptions smokePrevOptions;
        static double smokeStarted;
        static string smokeDir;
        static float guardMax;
        static string smokeSetupFailure;

        [MenuItem("Tactical Game/ML Data/Run logging smoke check")]
        public static void RunSmokeCheck()
        {
            if (smokeRunning || EditorApplication.isPlayingOrWillChangePlaymode)
                throw new InvalidOperationException("Stop Play mode before running the logging smoke check.");
            if (BotRoundRunner.Active)
                throw new InvalidOperationException("BotRoundRunner is already active (another check is running); wait for it to finish.");
            if (!Application.isBatchMode && !EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
            Directory.CreateDirectory(Path.GetDirectoryName(SmokeOutput));
            File.Delete(SmokeOutput);
            smokeReport = new List<string>();
            CheckHeaderRename();
            EditorSceneManager.OpenScene(ScenePath);
            smokePrevEnabled = EditorSettings.enterPlayModeOptionsEnabled;
            smokePrevOptions = EditorSettings.enterPlayModeOptions;
            EditorSettings.enterPlayModeOptionsEnabled = true;
            EditorSettings.enterPlayModeOptions = EnterPlayModeOptions.DisableDomainReload;
            smokeStarted = EditorApplication.timeSinceStartup;
            smokeRunning = true; smokeFinished = smokeSeen = false; smokeDir = null; guardMax = 0f; smokeSetupFailure = null;
            var plan = BotRunPlan.Default;
            plan.Rounds = 2; plan.BaseSeed = 300; plan.TimeScale = 4f; plan.MaxRoundSeconds = 60f; plan.OutputPath = "Artifacts/ml-checks/smoke-rounds.csv";
            BotRoundRunner.Finished += OnSmokeFinished;
            BotRoundRunner.Start(plan);
            EditorApplication.update += SmokeTick;
            EditorApplication.isPlaying = true;
        }

        public static void RunSmokeBatch() { RunSmokeCheck(); }

        static void OnSmokeFinished() { smokeFinished = true; smokeDir = MLDataLogger.LogDirectory; }

        static void CheckHeaderRename()
        {
            string dir = "Artifacts/ml-checks/rename";
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, "t.csv");
            File.WriteAllText(path, "bad,header\n1,2\n");
            string header = MLCsv.Header(MLCsv.ActionColumns);
            using (MLDataLogger.OpenCsv(path, header)) { }
            Require(Directory.GetFiles(dir, "t.old-*.csv").Length == 1, "old file not renamed aside");
            Require(File.ReadAllLines(path)[0] == header, "new file first line is not the header");
        }

        static void SmokeTick()
        {
            string failure = null;
            bool done = false;
            try
            {
                if (EditorApplication.timeSinceStartup - smokeStarted > 20 * 60) throw new TimeoutException("Logging smoke check exceeded its wall time limit.");
                if (!EditorApplication.isPlaying) { if (smokeSeen) throw new Exception("Play mode ended before the run finished."); return; }
                if (GameSession.Instance == null) return;
                smokeSeen = true;
                if (guardMax <= 0f)
                {
                    var maxes = UnityEngine.Object.FindObjectsByType<UtilityEnemyController>(FindObjectsSortMode.None)
                        .Select(u => u.GetComponent<TargetDummy>()).Where(d => d != null && d.health != null).Select(d => d.health.maximum).Distinct().ToArray();
                    if (maxes.Length == 1) guardMax = maxes[0];
                    else if (maxes.Length > 1) throw new Exception("Guards have different max health; formula check needs one value.");
                }
                if (smokeFinished) { done = true; Require(guardMax > 0f, "No guard max health found in scene."); Evaluate(); }
            }
            catch (Exception e) { failure = e.ToString(); done = true; }
            if (done) FinishSmoke(failure);
        }

        static List<string[]> ReadCsv(string file, string[] columns, List<string> report, string name)
        {
            string path = smokeDir == null ? null : Path.Combine(smokeDir, file);
            Require(path != null && File.Exists(path), name + " file missing");
            report.Add("PASS " + name + " exists");
            var lines = File.ReadAllLines(path);
            Require(lines.Length > 0 && lines[0] == MLCsv.Header(columns), name + " header mismatch");
            report.Add("PASS " + name + " header");
            var rows = new List<string[]>();
            for (int i = 1; i < lines.Length; i++)
            {
                var c = lines[i].Split(',');
                Require(c.Length == columns.Length, name + " row " + i + " cell count " + c.Length);
                rows.Add(c);
            }
            return rows;
        }

        static void Evaluate()
        {
            var report = smokeReport;
            var A = MLCsv.ActionColumns; var S = MLCsv.StrategyColumns;
            var act = ReadCsv("actions.csv", A, report, "actions");
            var strat = ReadCsv("strategy.csv", S, report, "strategy");
            Require(act.Count > 0, "ActionRows == 0");
            Require(strat.Count >= 2, "StrategyRows < 2: " + strat.Count);
            report.Add("PASS row counts actions=" + act.Count + " strategy=" + strat.Count);

            foreach (var rows in new[] { act, strat })
                foreach (var r in rows)
                {
                    Require(r[0] != "", "empty session_id");
                    Require(r[Array.IndexOf(A, "ai_mode")] == "Explore", "ai_mode " + r[8]);
                    Require(r[Array.IndexOf(A, "player_control")] == "bot", "player_control " + r[4]);
                }
            report.Add("PASS context columns (session, ai_mode, player_control)");

            int iRound = Array.IndexOf(A, "round_id"), iT = Array.IndexOf(A, "t_s"), iG = Array.IndexOf(A, "guard_id");
            int iForced = Array.IndexOf(A, "forced"), iAge = Array.IndexOf(A, "commit_age_s"), iExp = Array.IndexOf(A, "explored");
            int iDealt = Array.IndexOf(A, "dmg_dealt_3s"), iTaken = Array.IndexOf(A, "dmg_taken_3s"), iDied = Array.IndexOf(A, "died_3s");
            int iWin = Array.IndexOf(A, "window_complete"), iSwing = Array.IndexOf(A, "label_swing");
            Func<IEnumerable<string[]>, int, string> rounds = (rs, i) => string.Join(",", rs.Select(r => r[i]).Distinct().OrderBy(x => x));
            Require(rounds(act, iRound) == "0,1" && rounds(strat, iRound) == "0,1", "round_id sets: " + rounds(act, iRound) + " / " + rounds(strat, iRound));
            report.Add("PASS round_id {0,1} in both files");

            var free = act.Where(r => r[iForced] == "0" && (r[iAge] == "" || r[iAge] == "0")).ToList();
            if (free.Count < 150) report.Add("SKIP explored-share: only " + free.Count + " free rows (need 150)");
            else
            {
                float share = free.Count(r => r[iExp] == "1") / (float)free.Count;
                Require(share >= 0.10f && share <= 0.35f, "explored share " + share + " over " + free.Count);
                report.Add("PASS explored share " + share.ToString("0.###", CultureInfo.InvariantCulture));
            }

            foreach (var r in act)
            {
                float want = F(r[iDealt]) - F(r[iTaken]) - F(r[iDied]) * guardMax;
                Require(Math.Abs(F(r[iSwing]) - want) <= 1e-3f, "label_swing " + r[iSwing] + " != " + want);
            }
            report.Add("PASS label_swing formula (max health " + guardMax + ")");

            var lastT = act.GroupBy(r => r[iRound]).ToDictionary(g => g.Key, g => g.Max(r => F(r[iT])));
            foreach (var r in act.Where(r => r[iWin] == "0"))
                Require(F(r[iT]) >= lastT[r[iRound]] - 3.05f, "incomplete window early at t_s " + r[iT] + " round " + r[iRound]);
            report.Add("PASS window_complete == 0 only in final 3.05 s");

            Require(act.Select(r => r[iRound] + "|" + r[iG] + "|" + r[iT]).Distinct().Count() == act.Count, "duplicate (round_id, guard_id, t_s) action rows");
            report.Add("PASS no duplicate action rows");
        }

        static List<string> smokeReport;
        static float F(string s) { return float.Parse(s, CultureInfo.InvariantCulture); }

        static void FinishSmoke(string failure)
        {
            EditorApplication.update -= SmokeTick;
            BotRoundRunner.Finished -= OnSmokeFinished;
            smokeRunning = false;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(SmokeOutput));
                var lines = new List<string>();
                if (smokeReport != null) lines.AddRange(smokeReport);
                lines.Add(failure == null ? "PASS: ML logging smoke" : "FAIL: " + failure);
                File.WriteAllLines(SmokeOutput, lines);
                if (failure == null) Debug.Log("PASS: ML logging smoke"); else Debug.LogError("FAIL: " + failure);
            }
            catch (Exception e) { failure = e.ToString(); Debug.LogException(e); }
            finally
            {
                smokeReport = null;
                BotRoundRunner.Stop();
                EditorApplication.isPlaying = false;
                EditorSettings.enterPlayModeOptionsEnabled = smokePrevEnabled;
                EditorSettings.enterPlayModeOptions = smokePrevOptions;
                if (Application.isBatchMode) EditorApplication.delayCall += () => EditorApplication.Exit(failure == null ? 0 : 1);
            }
        }
        // SMOKE-END


        // COMPARE-BEGIN
        [MenuItem("Tactical Game/ML Data/Run Action comparison")]
        public static void RunComparison() { MLActionComparison.Start(false); }

        [MenuItem("Tactical Game/ML Data/Run Action comparison smoke")]
        public static void RunComparisonSmoke() { MLActionComparison.Start(true); }

        public static void RunComparisonBatch() { MLActionComparison.StartBatch(false); }

        public static void RunActionDiagnosticsBatch() { MLActionComparison.StartBatch(false, false, true); }

        public static void RunActionSingleDecisionBatch() { MLActionComparison.StartBatch(false, false, true, true); }

        public static void RunComparisonSmokeBatch() { MLActionComparison.StartBatch(true); }

        [MenuItem("Tactical Game/ML Data/Check installed Action mode")]
        public static void RunInstalledActionSmoke() { MLActionComparison.Start(true, true); }

        public static void RunInstalledActionSmokeBatch() { MLActionComparison.StartBatch(true, true); }

        public static void CheckActionParityBatch() { MLActionComparison.CheckFrozenParityBatch(); }

        [Serializable]
        class ParityFile { public string[] columns, rows, encodedText; public int rowCount; public float[] prediction; }

        [MenuItem("Tactical Game/ML Data/Check model parity")]
        public static void CheckModelParity()
        {
            foreach (var kind in new[] { "action", "strategy" })
            {
                var m = Resources.Load<TextAsset>("ML/" + kind + "_model");
                var p = Resources.Load<TextAsset>("ML/" + kind + "_parity");
                if (m == null || p == null) { Debug.Log("SKIP " + kind + ": no exported model"); continue; }
                try
                {
                    var model = MLTreeModel.FromJson(m.text);
                    double max = VerifyParity(model, p.text, out int n);
                    Debug.Log("PASS " + kind + "-parity n=" + n + " max_err=" + max.ToString("g4", CultureInfo.InvariantCulture));
                }
                catch (Exception e) { Debug.LogError("FAIL " + kind + "-parity: " + e.Message); }
            }
        }

        internal static double VerifyParity(MLTreeModel model, string parityJson, out int n)
        {
            var par = JsonUtility.FromJson<ParityFile>(parityJson);
            int c = par.columns.Length, f = model.FeatureCount;
            n = par.rowCount;
            Require(n > 0 && par.rows.Length == n * c && par.encodedText.Length == n * f && par.prediction.Length == n,
                "invalid parity fixture dimensions");
            var enc = new MLFeatureEncoder(model, par.columns);
            var x = new float[f];
            var cells = new string[c];
            double max = 0;
            for (int r = 0; r < n; r++)
            {
                Array.Copy(par.rows, r * c, cells, 0, c);
                if (!enc.TryEncode(cells, x, out string error)) throw new Exception("row " + r + ": " + error);
                for (int j = 0; j < f; j++)
                {
                    float want = par.encodedText[r * f + j] == "NaN" ? float.NaN : float.Parse(par.encodedText[r * f + j], CultureInfo.InvariantCulture);
                    if (!(x[j] == want || (float.IsNaN(x[j]) && float.IsNaN(want))))
                        throw new Exception("encoder row " + r + " " + model.Data.featureName[j]);
                }
                max = Math.Max(max, Math.Abs(model.Predict(x) - par.prediction[r]));
            }
            Require(max <= 1e-4, "max_err " + max);
            return max;
        }

        // ---- Unattended bot data collection (same as Shift+K, but bounded and batch-friendly) ----
        const string CollectScene = "Assets/TacticalGame/Scenes/SquadTacticsDemo.unity", CollectOut = "Artifacts/ml-checks/collect.txt", CollectProgress = "Artifacts/ml-checks/collect-progress.txt";
        static bool collectStopAtWall, collectWallHit, collecting, collectPrevEnabled, collectFinished, collectSeen;
        static EnterPlayModeOptions collectPrevOptions;
        static double collectStarted, collectWall;
        static float collectStepDt; static bool collectRotate;
        static int collectRounds, collectLogged;
        static string collectSession;

        [MenuItem("Tactical Game/ML Data/Collect bot data (300 rounds)")]
        public static void CollectMenu() { StartCollect(300, 4f, Environment.TickCount & 0x3fffffff, 8.0, 0f, false, false); }

        public static void CollectBatch()
        {
            try
            {
                var a = Environment.GetCommandLineArgs();
                int rounds = 300, seed = Environment.TickCount & 0x3fffffff; float scale = 4f, stepDt = 0f; double hours = 8.0; bool rotate = false, stopAtWall = false;
                for (int i = 0; i + 1 < a.Length; i++)
                {
                    if (a[i] == "-rounds") rounds = int.Parse(a[i + 1], CultureInfo.InvariantCulture);
                    else if (a[i] == "-timeScale") scale = float.Parse(a[i + 1], CultureInfo.InvariantCulture);
                    else if (a[i] == "-seed") seed = int.Parse(a[i + 1], CultureInfo.InvariantCulture);
                    else if (a[i] == "-stepDt") stepDt = float.Parse(a[i + 1], CultureInfo.InvariantCulture);
                    else if (a[i] == "-wallHours") hours = double.Parse(a[i + 1], CultureInfo.InvariantCulture);
                }
                foreach (var x in a) { if (x == "-rotateDifficulty") rotate = true; else if (x == "-stopAtWall") stopAtWall = true; }
                StartCollect(rounds, stepDt > 0f ? 1f : scale, seed, hours, stepDt, rotate, stopAtWall);
            }
            catch (Exception e) { Debug.LogError("FAIL: " + e); EditorApplication.Exit(1); }
        }

        static void StartCollect(int rounds, float scale, int seed, double hours, float stepDt, bool rotate, bool stopAtWall)
        {
            collectStepDt = stepDt; collectRotate = rotate; collectStopAtWall = stopAtWall; collectWallHit = false;
            if (rounds < 1 || scale <= 0f || hours <= 0) throw new ArgumentException("rounds/timeScale/wallHours must be positive");
            if (collecting || EditorApplication.isPlayingOrWillChangePlaymode) throw new InvalidOperationException("Stop Play mode before collecting.");
            if (!Application.isBatchMode && !EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
            EditorSceneManager.OpenScene(CollectScene);
            Directory.CreateDirectory(Path.GetDirectoryName(CollectOut));
            File.WriteAllText(CollectProgress, ""); // progress is per run; the data logs are never touched
            collectPrevEnabled = EditorSettings.enterPlayModeOptionsEnabled;
            collectPrevOptions = EditorSettings.enterPlayModeOptions;
            EditorSettings.enterPlayModeOptionsEnabled = true;
            EditorSettings.enterPlayModeOptions = EnterPlayModeOptions.DisableDomainReload;
            collectStarted = EditorApplication.timeSinceStartup; collectWall = hours * 3600;
            collectRounds = rounds; collectLogged = 0; collectSession = null; collecting = true; collectFinished = collectSeen = false;
            var plan = BotRunPlan.Default; // ForceSkill/ForceGoal stay null: tiers and goals are sampled
            plan.Rounds = rounds; plan.TimeScale = scale; plan.BaseSeed = seed; plan.StepDt = stepDt; plan.RotateDifficulty = rotate;
            BotRoundRunner.Finished += OnCollectFinished;
            BotRoundRunner.Start(plan);
            EditorApplication.update += CollectTick;
            EditorApplication.isPlaying = true;
        }

        static void OnCollectFinished() { collectFinished = true; }

        static void CollectTick()
        {
            string failure = null; bool done = false;
            try
            {
                if (EditorApplication.timeSinceStartup - collectStarted > collectWall)
                {
                    if (!collectStopAtWall) throw new TimeoutException("Wall-clock limit reached.");
                    // Finish the round in progress (no half-written round), then the runner completes normally.
                    if (!collectWallHit) { collectWallHit = true; BotRoundRunner.Plan.Rounds = Math.Max(1, BotRoundRunner.RoundIndex + 1); }
                }
                if (!EditorApplication.isPlaying) { if (collectSeen) throw new Exception("Play mode ended before the run finished."); return; }
                if (GameSession.Instance == null) return;
                collectSeen = true;
                if (BotRoundRunner.SessionId != null) collectSession = BotRoundRunner.SessionId;
                while (collectLogged < BotRoundRunner.RoundIndex)
                    File.AppendAllText(CollectProgress, DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture) + " round " + (++collectLogged) + "/" + collectRounds +
                        " session " + collectSession + " logdir " + MLDataLogger.LogDirectory + "\n");
                if (collectFinished) done = true;
                else if (!BotRoundRunner.Active) throw new Exception("BotRoundRunner stopped early after " + collectLogged + " rounds (see Console: round row write failed or Shift+K).");
            }
            catch (Exception e) { failure = e.ToString(); done = true; }
            if (done) FinishCollect(failure);
        }

        static int CsvRows(string path) { return File.Exists(path) ? Math.Max(0, File.ReadAllLines(path).Length - 1) : 0; }

        static void FinishCollect(string failure)
        {
            EditorApplication.update -= CollectTick;
            BotRoundRunner.Finished -= OnCollectFinished;
            collecting = false;
            try
            {
                string dir = MLDataLogger.LogDirectory ?? "";
                if (failure == null && collectLogged < collectRounds && !collectWallHit) failure = "Only " + collectLogged + "/" + collectRounds + " rounds logged.";
                string text = (failure == null ? "PASS" : "FAIL") + ": bot data collection\nrounds=" + collectLogged + "/" + collectRounds + (collectWallHit ? " (stopped at wall limit)" : "") + "\nstepDt=" + collectStepDt.ToString(CultureInfo.InvariantCulture) + " rotateDifficulty=" + collectRotate + "\nsession=" + collectSession + "\nlogdir=" + dir +
                    "\nactions_rows=" + (dir == "" ? 0 : CsvRows(Path.Combine(dir, "actions.csv"))) + "\nstrategy_rows=" + (dir == "" ? 0 : CsvRows(Path.Combine(dir, "strategy.csv"))) +
                    "\nwall_seconds=" + (EditorApplication.timeSinceStartup - collectStarted).ToString("0", CultureInfo.InvariantCulture) + (failure != null ? "\n" + failure : "") + "\n";
                File.WriteAllText(CollectOut, text);
                if (failure == null) Debug.Log("PASS: bot data collection\n" + text); else Debug.LogError("FAIL: " + failure);
            }
            catch (Exception e) { failure = e.ToString(); Debug.LogException(e); }
            finally
            {
                BotRoundRunner.Stop();
                EditorApplication.isPlaying = false;
                EditorSettings.enterPlayModeOptionsEnabled = collectPrevEnabled;
                EditorSettings.enterPlayModeOptions = collectPrevOptions;
                if (Application.isBatchMode) EditorApplication.delayCall += () => EditorApplication.Exit(failure == null ? 0 : 1);
            }
        }

        static void Require(bool ok, string what) { if (!ok) throw new Exception(what); }
    }
}
