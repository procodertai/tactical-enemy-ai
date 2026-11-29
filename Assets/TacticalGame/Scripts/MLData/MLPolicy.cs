using System;
using System.Collections.Generic;
using UnityEngine;

namespace TacticalGame
{
    public enum MLActionSelector { Utility, FireFirst, Learned }

    public struct MLActionCommit
    {
        public MLActionSelector? Selector;
        public EnemyAction? Action;
        public EnemyAction? PreviousAction;
        public float Until;
    }

    // Scores only the legal actions that the guard controller presents.
    [DefaultExecutionOrder(90)]
    public sealed class MLPolicy : MonoBehaviour
    {
        MLTreeModel actionModel, strategyModel;
        MLFeatureEncoder actionEnc, strategyEnc;
        float[] actionX, strategyX;
        readonly string[] actionCells = new string[MLCsv.ActionColumns.Length];
        readonly string[] strategyCells = new string[MLCsv.StrategyColumns.Length];
        readonly string[] context = new string[MLCsv.ContextColumns.Length];
        readonly EnemyAction[] opts = new EnemyAction[4];
        readonly bool[] avail = new bool[4];
        readonly float[] playPreds = new float[Enum.GetValues(typeof(SquadPlay)).Length];
        readonly HashSet<string> warned = new HashSet<string>();
        SquadDemoDirector director;
        SquadTactician tactician;
        MLDataLogger logger;
        float[] legacyNextTick, legacyHoldUntil;
        EnemyAction?[] legacyPreviousAction;
        bool legacyWasActive, legacyFailed;

#if UNITY_EDITOR
        // Optional synchronous observers used by the editor diagnostic replay. Option buffers are reused after each callback.
        public Action<UtilityEnemyController, EnemyAction, float, string[], float[]> DiagnosticOption { get; set; }
        public Func<UtilityEnemyController, UtilityEnemyController.DemoDecision, EnemyAction, bool> DiagnosticUseUtility { get; set; }
        public Action<UtilityEnemyController, UtilityEnemyController.DemoDecision, MLActionCommit, EnemyAction, float, string>
            DiagnosticDecision { get; set; }
#endif

        public bool ActionMissing => !SupportsActionModel(actionModel);

        public static bool SupportsActionModel(MLTreeModel model)
        {
            return model != null && model.UseInGame && model.Kind == "action" && model.OptionColumn == "chosen_action";
        }
        public bool StrategyMissing => strategyModel == null;
        public MLActionSelector? ComparisonSelector { get; private set; }
        public int ActiveFrames { get; private set; }
        public int Decisions { get; private set; }
        public int ForcedFrames { get; private set; }
        public int ChoiceOpportunities { get; private set; }
        public int ScoredOptions { get; private set; }
        public int LearnedChoices { get; private set; }
        public int DifferentFromUtility { get; private set; }
        public int Fallbacks { get; private set; }
        public int UnsupportedOptions { get; private set; }
        public string FirstFallbackReason { get; private set; }
        public bool UsesUtilityStrategy => ComparisonSelector.HasValue || !LegacyStrategyActive;
        bool LegacyStrategyActive => !legacyFailed && MLDataLogger.Mode == MLAiMode.ML && !BotRoundRunner.Active;

        void Awake()
        {
            director = GetComponent<SquadDemoDirector>();
            logger = GetComponent<MLDataLogger>();
            tactician = director != null ? director.Tactician : null;
            if (director == null || tactician == null || logger == null) { enabled = false; return; }
            legacyNextTick = new float[director.Guards.Count];
            legacyHoldUntil = new float[director.Guards.Count];
            legacyPreviousAction = new EnemyAction?[director.Guards.Count];
            LoadModel("ML/action_model", MLCsv.ActionColumns, out actionModel, out actionEnc, out actionX);
            LoadModel("ML/strategy_model", MLCsv.StrategyColumns, out strategyModel, out strategyEnc, out strategyX);
            if (strategyModel != null && strategyModel.UseInGame) tactician.ScoreOverride = OverridePlays;
            foreach (var guard in director.Guards) guard.DemoActionPolicy = this;
        }

        void LoadModel(string path, string[] columns, out MLTreeModel model, out MLFeatureEncoder enc, out float[] x)
        {
            model = null; enc = null; x = null;
            var asset = Resources.Load<TextAsset>(path);
            if (asset == null) return;
            try
            {
                var m = MLTreeModel.FromJson(asset.text);
                enc = new MLFeatureEncoder(m, columns);
                x = new float[m.FeatureCount];
                model = m;
            }
            catch (Exception e) { Debug.LogWarning("ML model " + path + " unusable: " + e.Message); }
        }

        public void ConfigureComparison(MLActionSelector selector, MLTreeModel model)
        {
            ComparisonSelector = selector;
            tactician.ScoreOverride = null;
            tactician.SwitchMarginOverride = null;
            if (selector != MLActionSelector.Learned) return;
            actionModel = model;
            actionEnc = model == null ? null : new MLFeatureEncoder(model, MLCsv.ActionColumns);
            actionX = model == null ? null : new float[model.FeatureCount];
        }

        void OnDestroy()
        {
            if (tactician != null && tactician.ScoreOverride == (Func<PlayScore[], PlayScore[]>)OverridePlays) tactician.ScoreOverride = null;
        }

        void Warn(string message)
        {
            if (warned.Add(message)) Debug.LogWarning("ML policy falling back to Utility AI for a decision: " + message);
        }

        void LateUpdate()
        {
            bool active = LegacyStrategyActive && !ComparisonSelector.HasValue;
            if (!active)
            {
                if (legacyWasActive)
                    foreach (var guard in director.Guards)
                        if (guard != null) guard.ClearDemoOverride();
                legacyWasActive = false;
                return;
            }
            legacyWasActive = true;
            var game = GameSession.Instance;
            if (ActionMissing || game == null || !game.CanControl || Time.deltaTime <= 0f) return;
            try
            {
                var guards = director.Guards;
                for (int i = 0; i < guards.Count; i++)
                {
                    var guard = guards[i];
                    if (!guard.Alive || Time.time < legacyNextTick[i]) continue;
                    legacyNextTick[i] = Mathf.Max(legacyNextTick[i] + MLExplore.TickSeconds, Time.time);
                    var d = guard.LastDemoDecision;
                    if (d.Time != Time.time || (guard.DemoOverride.HasValue && Time.time < legacyHoldUntil[i])) continue;
                    if (d.Forced)
                    {
                        legacyPreviousAction[i] = guard.DemoOverride ?? d.UtilityChoice;
                        continue;
                    }
                    string error = TryLearnedAction(guard, d, legacyPreviousAction[i], true, out EnemyAction choice);
                    if (error != null)
                    {
                        Warn(error);
                        guard.ClearDemoOverride();
                        legacyPreviousAction[i] = d.UtilityChoice;
                        continue;
                    }
                    guard.ForceDemoAction(choice, MLExplore.HoldSeconds + 2f * MLExplore.TickSeconds);
                    legacyHoldUntil[i] = Time.time + MLExplore.HoldSeconds;
                    legacyPreviousAction[i] = choice;
                }
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                foreach (var guard in director.Guards) if (guard != null) guard.ClearDemoOverride();
                if (tactician != null) tactician.ScoreOverride = null;
                legacyFailed = true;
            }
        }

        // Called by the controller after it computes this frame's hard rules and legal action mask.
        internal EnemyAction? SelectAction(UtilityEnemyController guard, UtilityEnemyController.DemoDecision d, ref MLActionCommit commit)
        {
            MLActionSelector? selector = ComparisonSelector;
            if (!selector.HasValue && !BotRoundRunner.Active && !MLTrialRunner.Active
                && MLDataLogger.Mode == MLAiMode.MLAction)
                selector = MLActionSelector.Learned;
            if (selector != commit.Selector) commit = new MLActionCommit { Selector = selector };
            if (!selector.HasValue) return null;

            ActiveFrames++;
            if (d.Forced)
            {
#if UNITY_EDITOR
                if (commit.Action.HasValue || commit.PreviousAction != d.UtilityChoice)
                    DiagnosticDecision?.Invoke(guard, d, commit, d.UtilityChoice, MLTrialRunner.GameplayTime, "Forced");
#endif
                commit.Action = null;
                commit.PreviousAction = d.UtilityChoice;
                ForcedFrames++;
                return d.UtilityChoice;
            }
            float now = MLTrialRunner.GameplayTime;
            if (KeepCommit(d, commit, now)) return commit.Action.Value;

            Decisions++;
            if (d.AvailMove || d.AvailFire || d.AvailReload) ChoiceOpportunities++;
            EnemyAction choice = d.UtilityChoice;
            switch (selector.Value)
            {
                case MLActionSelector.FireFirst:
                    choice = FireFirst(d);
                    break;
                case MLActionSelector.Learned:
                    string error;
                    try { error = TryLearnedAction(guard, d, commit.PreviousAction, false, out choice); }
                    catch (Exception e) { error = e.Message; }
                    if (error != null)
                    {
                        Fallbacks++;
                        if (FirstFallbackReason == null) FirstFallbackReason = error;
                        Warn(error);
#if UNITY_EDITOR
                        DiagnosticDecision?.Invoke(guard, d, commit, d.UtilityChoice, now, "Fallback");
#endif
                        commit.Action = null;
                        commit.PreviousAction = d.UtilityChoice;
                        return d.UtilityChoice;
                    }
                    LearnedChoices++;
                    break;
            }

#if UNITY_EDITOR
            if (ComparisonSelector == MLActionSelector.Learned && DiagnosticUseUtility != null && DiagnosticUseUtility(guard, d, choice))
            {
                if (!IsAvailable(d.UtilityChoice, d)) throw new InvalidOperationException("Diagnostic Utility choice is unavailable.");
                choice = d.UtilityChoice;
            }
#endif
            if (choice != d.UtilityChoice) DifferentFromUtility++;
#if UNITY_EDITOR
            if (DiagnosticDecision != null)
            {
                string reason = !commit.Action.HasValue ? "Uncommitted" : now >= commit.Until ? "Expired" : "Unavailable";
                DiagnosticDecision(guard, d, commit, choice, now, reason);
            }
#endif
            commit.Action = commit.PreviousAction = choice;
            commit.Until = now + MLExplore.HoldSeconds;
            return choice;
        }

        public static bool KeepCommit(UtilityEnemyController.DemoDecision d, MLActionCommit commit, float now)
        {
            if (!commit.Action.HasValue) return false;
            return MLExplore.KeepOverride(d.Forced, now, commit.Until, IsAvailable(commit.Action.Value, d));
        }

        static bool IsAvailable(EnemyAction action, UtilityEnemyController.DemoDecision d)
        {
            return action == EnemyAction.Hold || (action == d.MoveAction && d.AvailMove)
                || (action == EnemyAction.Fire && d.AvailFire) || (action == EnemyAction.Reload && d.AvailReload);
        }

        public static EnemyAction FireFirst(UtilityEnemyController.DemoDecision d)
        {
            return !d.Forced && d.AvailFire ? EnemyAction.Fire : d.UtilityChoice;
        }

        string TryLearnedAction(UtilityEnemyController guard, UtilityEnemyController.DemoDecision d, EnemyAction? prev,
            bool legacy, out EnemyAction choice)
        {
            choice = d.UtilityChoice;
            if (ActionMissing) return "action model missing or disabled";
            opts[0] = d.MoveAction; opts[1] = EnemyAction.Reload; opts[2] = EnemyAction.Fire; opts[3] = EnemyAction.Hold;
            avail[0] = d.AvailMove; avail[1] = d.AvailReload; avail[2] = d.AvailFire; avail[3] = true;
            MLRows.Teammates(director.Guards, guard, out int alive, out int seeing);
            logger.FillContext(context);
            MLRows.ActionCells(actionCells, context, guard, d, legacy ? logger.CachedPlay : tactician.CurrentPlay,
                legacy ? logger.CachedHeard : tactician.HeardContact, legacy ? logger.CachedContactTime : tactician.ContactTime,
                alive, seeing, prev.HasValue ? prev.Value.ToString() : null, d.UtilityChoice.ToString(), false, 1f, null);

            float best = float.NegativeInfinity;
            for (int i = 0; i < opts.Length; i++)
            {
                if (!avail[i]) continue;
                if (ComparisonSelector.HasValue && !HasFrozenTrainingSupport(opts[i]))
                {
                    UnsupportedOptions++;
                    return "legal action outside frozen training support: " + opts[i];
                }
                actionCells[MLRows.ActionChosen] = opts[i].ToString();
                if (!actionEnc.TryEncode(actionCells, actionX, out string error)) return error;
                float prediction = actionModel.Predict(actionX);
                if (float.IsNaN(prediction) || float.IsInfinity(prediction)) return "action model returned a non-finite score";
                if (!legacy) ScoredOptions++;
#if UNITY_EDITOR
                if (!legacy) DiagnosticOption?.Invoke(guard, opts[i], prediction, actionCells, actionX);
#endif
                if (prediction > best || (prediction == best && opts[i] == d.UtilityChoice))
                {
                    best = prediction;
                    choice = opts[i];
                }
            }
            return null;
        }

        public static bool HasFrozenTrainingSupport(EnemyAction action)
        {
            return action == EnemyAction.Hold || action == EnemyAction.Investigate || action == EnemyAction.Fire
                || action == EnemyAction.Flank || action == EnemyAction.Reload;
        }

        // Called inside SquadTactician.Think; scores arrive as a copy and are replaced only if every available play encodes.
        PlayScore[] OverridePlays(PlayScore[] scores)
        {
            if (UsesUtilityStrategy)
            {
                tactician.SwitchMarginOverride = null;
                return scores;
            }
            if (strategyModel == null || tactician.LastSnapshot.Members == null) return scores;
            logger.FillContext(context);
            if (tactician.UtilityPlay == SquadPlay.CoveredRetreat) return scores;
            string prev = tactician.FirstThink ? "" : tactician.CurrentPlay.ToString();
            int next = logger.NextSegmentIndex;
            MLRows.StrategyCells(strategyCells, context, tactician, tactician.LastSnapshot, scores, next, prev, tactician.UtilityPlay, false, 1f);
            int segCol = MLCsv.ContextColumns.Length, prevCol = segCol + 1;
            string runningPrev = tactician.PreviousPlay.HasValue ? tactician.PreviousPlay.Value.ToString() : "";
            for (int i = 0; i < scores.Length; i++)
            {
                if (!scores[i].Available) continue;
                // The running play is scored as its own segment was logged: its prev_play and segment_index.
                bool running = !tactician.FirstThink && scores[i].Play == tactician.CurrentPlay;
                strategyCells[segCol] = MLCsv.I(running ? Mathf.Max(0, next - 1) : next);
                strategyCells[prevCol] = running ? runningPrev : prev;
                strategyCells[MLRows.StrategyChosen] = scores[i].Play.ToString();
                if (!strategyEnc.TryEncode(strategyCells, strategyX, out string error)) { Warn(error); return scores; }
                float p = strategyModel.Predict(strategyX);
                if (float.IsNaN(p)) { Warn("strategy model returned NaN"); return scores; }
                playPreds[i] = p;
            }
            // Ties go to the utility play.
            float max = float.NegativeInfinity;
            for (int i = 0; i < scores.Length; i++) if (scores[i].Available && playPreds[i] > max) max = playPreds[i];
            int u = (int)tactician.UtilityPlay;
            if (u < scores.Length && scores[u].Available && playPreds[u] == max) playPreds[u] = Mathf.Max(max + 1e-6f, max * (1f + 1e-6f));
            tactician.SwitchMarginOverride = strategyModel.SwitchMargin;
            for (int i = 0; i < scores.Length; i++) if (scores[i].Available) scores[i].Score = playPreds[i];
            return scores;
        }
    }
}
