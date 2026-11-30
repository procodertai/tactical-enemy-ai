using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace TacticalGame.Editor
{
    public static class SquadComparison
    {
        const string Output = "Artifacts/Comparison";
        static readonly string[] Maps = { "Substation", "RailDepot" };
        static readonly List<Result> Results = new List<Result>();
        static ScriptedMissionRoute route;
        static readonly HashSet<int> ConvergedPairs = new HashSet<int>();
        static GameSession current;
        static PathMover[] movers;
        static int run, lastFrame, convergences;
        static float previousCapture;
        static int previousFrameRate;
        static double started;
        static bool waiting, running, previousOptionsEnabled;
        static EnterPlayModeOptions previousOptions;
        static GuardAiMode previousMode;
        static UnityEngine.Random.State previousRandomState;

        struct Result
        {
            public string Map, RouteName, Outcome;
            public GuardAiMode Mode;
            public float Elapsed;
            public int Decisions, Conflicts, Convergences;
            public double DecisionMilliseconds;
        }

        [MenuItem("Tactical Game/AI Evaluation/Run chase-only comparison")]
        public static void Run()
        {
            if (running || EditorApplication.isPlayingOrWillChangePlaymode)
                throw new InvalidOperationException("Stop Play mode before running the comparison.");
            if (!Application.isBatchMode && !EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;

            EditorSceneManager.OpenScene(ProjectBuilder.SubstationPath);
            Results.Clear();
            current = null;
            run = 0;
            started = EditorApplication.timeSinceStartup;
            previousCapture = Time.captureDeltaTime;
            previousRandomState = UnityEngine.Random.state;
            previousFrameRate = Application.targetFrameRate;
            previousOptionsEnabled = EditorSettings.enterPlayModeOptionsEnabled;
            previousOptions = EditorSettings.enterPlayModeOptions;
            EditorSettings.enterPlayModeOptionsEnabled = true;
            EditorSettings.enterPlayModeOptions = EnterPlayModeOptions.DisableDomainReload;
            waiting = running = true;
            EditorApplication.update += Tick;
            EditorApplication.isPlaying = true;
        }

        static void Tick()
        {
            try
            {
                if (EditorApplication.timeSinceStartup - started > 180)
                    throw new TimeoutException("The squad comparison exceeded its wall time limit.");
                var game = GameSession.Instance;
                if (!EditorApplication.isPlaying || game == null) return;
                if (waiting)
                {
                    if (game == current || game.State != RoundState.Briefing || game.squadCoordinator.MemberCount != game.targets.Length) return;
                    BeginRun(game);
                    return;
                }
                if (Time.frameCount == lastFrame) return;
                lastFrame = Time.frameCount;
                CountConvergences();
                if (game.State == RoundState.Won || game.State == RoundState.Lost)
                {
                    RecordRun(game.State == RoundState.Won ? "Extracted" : game.Remaining <= 0f ? "Timeout" : "Defeated");
                    return;
                }
                if (!route.Walk()) RecordRun("RouteBlocked");
            }
            catch (Exception error)
            {
                Debug.LogException(error);
                Complete(true);
            }
        }

        static void BeginRun(GameSession game)
        {
            current = game;
            if (run == 0) previousMode = game.AiMode;
            bool east = (run / 2) % 2 == 1;
            UnityEngine.Random.InitState(700 + run / 2);
            game.SetAiMode(run % 2 == 0 ? GuardAiMode.ChaseOnly : GuardAiMode.Squad);
            game.player.enabled = false;
            movers = game.targets.Select(target => target.GetComponent<PathMover>()).ToArray();
            route = new ScriptedMissionRoute(game, east);
            convergences = 0;
            lastFrame = -1;
            ConvergedPairs.Clear();
            Time.captureDeltaTime = .025f;
            Application.targetFrameRate = -1;
            waiting = false;
            game.Begin();
        }

        static void CountConvergences()
        {
            for (int a = 0; a < movers.Length; a++)
                for (int b = a + 1; b < movers.Length; b++)
                {
                    int pair = a * movers.Length + b;
                    if (movers[a].TryGetRouteGoal(out var goalA) && movers[b].TryGetRouteGoal(out var goalB) &&
                        (goalA - goalB).sqrMagnitude < .01f)
                    {
                        if (ConvergedPairs.Add(pair)) convergences++;
                    }
                    else ConvergedPairs.Remove(pair);
                }
        }

        static void RecordRun(string outcome)
        {
            var controllers = current.targets.Select(target => target.GetComponent<UtilityEnemyController>()).ToArray();
            var metrics = current.squadCoordinator.Metrics;
            if (current.AiMode == GuardAiMode.ChaseOnly && (current.squadCoordinator.CoordinationEnabled || metrics.ReservationRequests != 0))
                throw new InvalidOperationException("Chase-only guards used squad coordination.");
            Results.Add(new Result
            {
                Map = Maps[run / 4], RouteName = (run / 2) % 2 == 0 ? "West-first" : "East-first",
                Mode = current.AiMode, Outcome = outcome, Elapsed = current.Elapsed,
                Decisions = controllers.Sum(controller => controller.DecisionCount),
                DecisionMilliseconds = controllers.Sum(controller => controller.TotalDecisionMilliseconds),
                Conflicts = metrics.ReservationConflicts, Convergences = convergences
            });
            Debug.Log($"COMPARISON {Results.Last().Map} {Results.Last().RouteName} {current.AiMode} {outcome}");
            if (++run == Maps.Length * 4) { Complete(false); return; }
            waiting = true;
            current.LoadMission(Maps[run / 4]);
        }

        static void Complete(bool failed)
        {
            EditorApplication.update -= Tick;
            running = false;
            Time.captureDeltaTime = previousCapture;
            UnityEngine.Random.state = previousRandomState;
            Application.targetFrameRate = previousFrameRate;
            GameSession.SetNextAiMode(previousMode);
            EditorApplication.isPlaying = false;
            EditorSettings.enterPlayModeOptionsEnabled = previousOptionsEnabled;
            EditorSettings.enterPlayModeOptions = previousOptions;
            try
            {
                if (!failed) SaveResults();
            }
            catch (Exception error) { failed = true; Debug.LogException(error); }
            if (Application.isBatchMode) EditorApplication.delayCall += () => EditorApplication.Exit(failed ? 1 : 0);
        }

        static string Number(double value) => value.ToString("0.000000", CultureInfo.InvariantCulture);

        static void SaveResults()
        {
            Directory.CreateDirectory(Output);
            var runs = new List<string> { "map,route,mode,outcome,elapsed_seconds,decisions,mean_decision_ms,reservation_conflicts,convergence_episodes" };
            foreach (var row in Results)
                runs.Add($"{row.Map},{row.RouteName},{row.Mode},{row.Outcome},{Number(row.Elapsed)},{row.Decisions}," +
                    $"{Number(row.DecisionMilliseconds / Math.Max(1, row.Decisions))},{row.Conflicts},{row.Convergences}");
            File.WriteAllLines(Path.Combine(Output, "runs.csv"), runs);

            var summary = new List<string> { "mode,rounds,extractions,completion_pct,mean_decision_ms,reservation_conflicts,convergence_episodes" };
            foreach (var mode in Results.GroupBy(row => row.Mode))
            {
                int count = mode.Count(), success = mode.Count(row => row.Outcome == "Extracted");
                summary.Add($"{mode.Key},{count},{success},{Number(100.0 * success / count)}," +
                    $"{Number(mode.Sum(row => row.DecisionMilliseconds) / Math.Max(1, mode.Sum(row => row.Decisions)))}," +
                    $"{mode.Sum(row => row.Conflicts)},{mode.Sum(row => row.Convergences)}");
            }
            File.WriteAllLines(Path.Combine(Output, "summary.csv"), summary);
            Debug.Log("COMPARISON complete. Results in " + Output);
        }
    }
}
