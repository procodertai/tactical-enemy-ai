using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace TacticalGame.Editor
{
    // Batch entry points for the ML data v2 action trials (see Docs/ML_AI.md). Same pattern as MLDataChecks.CollectBatch.
    public static class MLTrialChecks
    {
        const string Scene = "Assets/TacticalGame/Scenes/SquadTacticsDemo.unity", ChecksDir = "Artifacts/ml-checks";
        enum Kind { Trials, Determinism, StepResolution }

        static bool running, prevEnabled, seen, finished;
        static EnterPlayModeOptions prevOptions;
        static Kind kind;
        static MLTrialPlan plan;
        static double started, wall;
        static string outPath;
        static List<MLTrialResult> phaseOne;
        static int phase;
        static float coarseDt;

        public static void TrialsBatch() { Batch(Kind.Trials, 3, "Artifacts/ml-data/trial_situations.json"); }
        public static void DeterminismBatch() { Batch(Kind.Determinism, 10, "Artifacts/ml-data/trial_situations.json"); }
        public static void StepResolutionBatch() { Batch(Kind.StepResolution, 10, "Artifacts/ml-data/trial_situations.json"); }

        static void Batch(Kind k, int defGroups, string defSituations)
        {
            try
            {
                var a = Environment.GetCommandLineArgs();
                int groups = defGroups, seed = Environment.TickCount & 0xfffff, reps = 1; float dt = 1f / 60f; double hours = 8.0; string sit = defSituations, stratum = null;
                for (int i = 0; i + 1 < a.Length; i++)
                {
                    if (a[i] == "-groups") groups = int.Parse(a[i + 1], CultureInfo.InvariantCulture);
                    else if (a[i] == "-seed") seed = int.Parse(a[i + 1], CultureInfo.InvariantCulture);
                    else if (a[i] == "-wallHours") hours = double.Parse(a[i + 1], CultureInfo.InvariantCulture);
                    else if (a[i] == "-stepDt") dt = float.Parse(a[i + 1], CultureInfo.InvariantCulture);
                    else if (a[i] == "-replicates") reps = int.Parse(a[i + 1], CultureInfo.InvariantCulture);
                    else if (a[i] == "-situations") sit = a[i + 1];
                    else if (a[i] == "-stratum") stratum = a[i + 1];
                }
                if (k == Kind.Determinism) reps = 2;
                if (k != Kind.Trials) hours = Math.Min(hours, 1.0);
                string tag = k == Kind.Trials ? "trials" : k == Kind.Determinism ? "determinism" : "stepres";
                outPath = ChecksDir + "/" + (k == Kind.Trials ? "trials.txt" : k == Kind.Determinism ? "determinism.txt" : "step-resolution.txt");
                plan = new MLTrialPlan
                {
                    Groups = groups, BaseSeed = seed, StepDt = dt, HoldSeconds = MLExplore.HoldSeconds, WarmupSeconds = 1f, Replicates = reps,
                    SituationsPath = sit, Stratum = stratum, WallHours = hours, ProgressPath = ChecksDir + "/" + tag + "-progress.txt",
                    Session = tag + "-" + DateTime.UtcNow.ToString("yyyyMMddTHHmmss'Z'", CultureInfo.InvariantCulture) + "-" + seed
                };
                Directory.CreateDirectory(ChecksDir);
                string err;
                if (MLTrialSampler.Load(sit, out err) == null) { Fail(k, "situations: " + err); return; }
                if (running || EditorApplication.isPlayingOrWillChangePlaymode) throw new InvalidOperationException("Stop Play mode first.");
                kind = k; phase = 0; phaseOne = null;
                err = MLTrialRunner.Start(plan);
                if (err != null) { Fail(k, err); return; }
                EditorSceneManager.OpenScene(Scene);
                prevEnabled = EditorSettings.enterPlayModeOptionsEnabled; prevOptions = EditorSettings.enterPlayModeOptions;
                EditorSettings.enterPlayModeOptionsEnabled = true;
                EditorSettings.enterPlayModeOptions = EnterPlayModeOptions.DisableDomainReload;
                started = EditorApplication.timeSinceStartup;
                // Hard stop: the runner ends gracefully at its wall limit between groups; this only catches a hung batch.
                wall = hours * 3600 + 600; running = true; seen = finished = false;
                MLTrialRunner.Finished += OnFinished;
                EditorApplication.update += Tick;
                EditorApplication.isPlaying = true;
            }
            catch (Exception e) { Debug.LogError("FAIL: " + e); EditorApplication.Exit(1); }
        }

        static void OnFinished() { finished = true; }

        static void Tick()
        {
            string failure = null; bool done = false;
            try
            {
                if (EditorApplication.timeSinceStartup - started > wall) throw new TimeoutException("Wall-clock limit reached.");
                if (!EditorApplication.isPlaying) { if (seen) throw new Exception("Play mode ended before the run finished."); return; }
                if (GameSession.Instance == null) return;
                seen = true;
                if (finished)
                {
                    finished = false;
                    if (kind == Kind.StepResolution && phase == 0)
                    {
                        phaseOne = new List<MLTrialResult>(MLTrialRunner.Results);
                        phase = 1; coarseDt = plan.StepDt; plan.StepDt = coarseDt / 2f;
                        plan.ProgressPath = ChecksDir + "/stepres-progress-dt001.txt";
                        plan.Session = plan.Session + "-dt001";
                        var err = MLTrialRunner.Start(plan);
                        if (err != null) throw new Exception(err);
                        GameSession.Instance.Restart();
                    }
                    else done = true;
                }
                else if (!MLTrialRunner.Active) throw new Exception("MLTrialRunner stopped early: " + MLTrialRunner.StopReason);
            }
            catch (Exception e) { failure = e.ToString(); done = true; }
            if (done) Finish(failure);
        }

        static void Finish(string failure)
        {
            EditorApplication.update -= Tick;
            MLTrialRunner.Finished -= OnFinished;
            running = false;
            try
            {
                var sb = new StringBuilder();
                string verdict = failure;
                int groups = MLTrialRunner.GroupsWritten;
                double wallS = EditorApplication.timeSinceStartup - started;
                if (failure == null && kind == Kind.Trials && groups < 1) verdict = "no group was written";
                string detail = "";
                if (failure == null && kind == Kind.Determinism)
                {
                    detail = Compare(Pair(MLTrialRunner.Results, true), .95, "replicate pairs", ref verdict);
                    detail += "t0_mismatch_groups=" + MLTrialRunner.Mismatches.Count + "\n";
                    foreach (var m in MLTrialRunner.Mismatches) detail += "t0_mismatch " + m + "\n";
                    if (MLTrialRunner.Mismatches.Count > 0 && verdict == null) verdict = "t0 feature cells differ inside " + MLTrialRunner.Mismatches.Count + " group(s)";
                }
                if (failure == null && kind == Kind.StepResolution) detail = Compare(Cross(phaseOne, MLTrialRunner.Results), .80, "dt vs dt/2 pairs", ref verdict);
                sb.Append(verdict == null ? "PASS" : "FAIL").Append(": ").Append(kind).Append('\n');
                sb.Append("groups_written=").Append(groups).Append("/").Append(plan.Groups).Append('\n');
                sb.Append("stop_reason=").Append(MLTrialRunner.StopReason).Append('\n');
                sb.Append("session=").Append(plan.Session).Append(" seed=").Append(plan.BaseSeed).Append(" step_dt=").Append(plan.StepDt.ToString(CultureInfo.InvariantCulture)).Append('\n');
                sb.Append("wall_seconds=").Append(wallS.ToString("0", CultureInfo.InvariantCulture)).Append('\n');
                if (kind == Kind.Trials) sb.Append("trials_csv=").Append(Path.Combine(MLTrialRunner.LogRoot, "ml-logs", plan.Session, "trials.csv")).Append('\n');
                sb.Append(detail);
                if (verdict != null) sb.Append(verdict).Append('\n');
                File.WriteAllText(outPath, sb.ToString());
                if (verdict == null) Debug.Log(sb.ToString()); else Debug.LogError(sb.ToString());
                failure = verdict;
            }
            catch (Exception e) { failure = e.ToString(); Debug.LogException(e); }
            finally
            {
                MLTrialRunner.Stop();
                EditorApplication.isPlaying = false;
                EditorSettings.enterPlayModeOptionsEnabled = prevEnabled;
                EditorSettings.enterPlayModeOptions = prevOptions;
                if (Application.isBatchMode) EditorApplication.delayCall += () => EditorApplication.Exit(failure == null ? 0 : 1);
            }
        }

        static void Fail(Kind k, string why)
        {
            Directory.CreateDirectory(ChecksDir);
            File.WriteAllText(outPath, "FAIL: " + k + "\n" + why + "\n");
            Debug.LogError("FAIL: " + why);
            EditorApplication.Exit(1);
        }

        struct PairDiff { public int Group; public EnemyAction Option; public float D1, D2; public bool DiedSame, Agree; }

        // Pairs the replicates of each (group, option); trials that did not complete are still compared.
        static List<PairDiff> Pair(List<MLTrialResult> r, bool replicates)
        {
            var first = new Dictionary<string, MLTrialResult>(); var list = new List<PairDiff>();
            foreach (var t in r)
            {
                string key = t.Group + "/" + t.Option;
                if (first.TryGetValue(key, out var a)) list.Add(Diff(a, t));
                else first[key] = t;
            }
            return list;
        }

        static List<PairDiff> Cross(List<MLTrialResult> a, List<MLTrialResult> b)
        {
            var map = new Dictionary<string, MLTrialResult>(); var list = new List<PairDiff>();
            foreach (var t in a) map[t.Group + "/" + t.Option] = t;
            foreach (var t in b) if (map.TryGetValue(t.Group + "/" + t.Option, out var x)) list.Add(Diff(x, t));
            return list;
        }

        // Agreement = both reward components within 1 point and the same death outcome (a death is worth 50 points).
        static PairDiff Diff(MLTrialResult a, MLTrialResult b)
        {
            var d = new PairDiff { Group = a.Group, Option = a.Option, D1 = Mathf.Abs(a.DmgToPlayer - b.DmgToPlayer), D2 = Mathf.Abs(a.DmgTaken - b.DmgTaken), DiedSame = a.Died == b.Died };
            d.Agree = d.D1 <= 1f && d.D2 <= 1f && d.DiedSame;
            return d;
        }

        static string Compare(List<PairDiff> pairs, double need, string what, ref string verdict)
        {
            int agree = 0; var sb = new StringBuilder();
            foreach (var p in pairs) { if (p.Agree) agree++; sb.Append("pair group=").Append(p.Group).Append(" option=").Append(p.Option).Append(" d_dmg_to_player=").Append(p.D1.ToString("0.##", CultureInfo.InvariantCulture))
                .Append(" d_dmg_taken=").Append(p.D2.ToString("0.##", CultureInfo.InvariantCulture)).Append(" died_same=").Append(p.DiedSame ? 1 : 0).Append(" agree=").Append(p.Agree ? 1 : 0).Append('\n'); }
            double frac = pairs.Count == 0 ? 0 : (double)agree / pairs.Count;
            if (pairs.Count == 0) verdict = "no pairs to compare";
            else if (frac < need) verdict = "agreement " + frac.ToString("0.000", CultureInfo.InvariantCulture) + " < " + need.ToString("0.00", CultureInfo.InvariantCulture);
            return what + "=" + pairs.Count + " agree=" + agree + " fraction=" + frac.ToString("0.000", CultureInfo.InvariantCulture) + " required=" + need.ToString("0.00", CultureInfo.InvariantCulture) + "\n" + sb;
        }
    }
}
