using System;
using System.Collections.Generic;
using UnityEngine;

namespace TacticalGame
{
    // ML AI mode: scores the options the Utility AI already gates with the exported tree models.
    // Replaces scores only; availability, forced rules and Assign stay the Utility AI's.
    [DefaultExecutionOrder(90)]
    public sealed class MLPolicy : MonoBehaviour
    {
        MLTreeModel actionModel, strategyModel;
        MLFeatureEncoder actionEnc, strategyEnc;
        float[] actionX, strategyX;
        readonly string[] actionCells = new string[MLCsv.ActionColumns.Length];
        readonly string[] strategyCells = new string[MLCsv.StrategyColumns.Length];
        readonly string[] context = new string[MLCsv.ContextColumns.Length];
        readonly float[] preds = new float[4];
        readonly EnemyAction[] opts = new EnemyAction[4];
        readonly bool[] avail = new bool[4];
        readonly float[] playPreds = new float[Enum.GetValues(typeof(SquadPlay)).Length];
        readonly HashSet<string> warned = new HashSet<string>();
        float[] nextTick, holdUntil;
        string[] prevAction;
        SquadDemoDirector director;
        SquadTactician tactician;
        MLDataLogger logger;
        bool wasActive;

        // True when a model file is missing or unreadable (a strategy model marked useInGame=false is not "missing").
        public bool ModelMissing { get; private set; }
        public bool ActionMissing { get; private set; }
        public bool StrategyMissing { get; private set; }
        public static bool Active { get { return MLDataLogger.Mode == MLAiMode.ML && !BotRoundRunner.Active; } }

        void Awake()
        {
            director = GetComponent<SquadDemoDirector>();
            logger = GetComponent<MLDataLogger>();
            tactician = director != null ? director.Tactician : null;
            if (director == null || tactician == null || logger == null) { enabled = false; return; }
            nextTick = new float[director.Guards.Count];
            holdUntil = new float[director.Guards.Count];
            prevAction = new string[director.Guards.Count];
            LoadModel("ML/action_model", MLCsv.ActionColumns, out actionModel, out actionEnc, out actionX);
            LoadModel("ML/strategy_model", MLCsv.StrategyColumns, out strategyModel, out strategyEnc, out strategyX);
            ActionMissing = actionModel == null; StrategyMissing = strategyModel == null;
            ModelMissing = ActionMissing || StrategyMissing;
            if (strategyModel != null && strategyModel.UseInGame) tactician.ScoreOverride = OverridePlays;
        }

        // Missing or corrupt file: leave the outputs null, warn once, never throw.
        void LoadModel(string path, string[] columns, out MLTreeModel model, out MLFeatureEncoder enc, out float[] x)
        {
            model = null; enc = null; x = null;
            var asset = Resources.Load<TextAsset>(path);
            if (asset == null) { Debug.LogWarning("ML model missing: Resources/" + path + ".json. Using Utility AI for that level."); return; }
            try
            {
                var m = MLTreeModel.FromJson(asset.text);
                enc = new MLFeatureEncoder(m, columns);
                x = new float[m.FeatureCount];
                model = m;
            }
            catch (Exception e) { enc = null; x = null; Debug.LogWarning("ML model " + path + " unusable, using Utility AI: " + e.Message); }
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
            try { Step(); }
            catch (Exception e)
            {
                Debug.LogException(e);
                foreach (var g in director.Guards) if (g != null) g.ClearDemoOverride();
                tactician.ScoreOverride = null;
                enabled = false; // Utility AI from here on
            }
        }

        void Step()
        {
            bool active = Active;
            if (!active)
            {
                if (wasActive) foreach (var g in director.Guards) if (g != null) g.ClearDemoOverride();
                wasActive = false;
                return;
            }
            wasActive = true;
            var game = GameSession.Instance;
            if (actionModel == null || game == null || !game.CanControl || Time.deltaTime <= 0f) return;
            var guards = director.Guards;
            for (int i = 0; i < guards.Count; i++)
            {
                var u = guards[i];
                if (!u.Alive || Time.time < nextTick[i]) continue;
                nextTick[i] = Mathf.Max(nextTick[i] + MLExplore.TickSeconds, Time.time);
                Tick(u, i);
            }
        }

        // Commit an ML action for HoldSeconds; an expired or cleared override ends the hold early.
        public static bool ShouldDecide(float now, float holdUntil, bool overrideActive) { return !overrideActive || now >= holdUntil; }

        void Tick(UtilityEnemyController u, int index)
        {
            var d = u.LastDemoDecision;
            if (d.Time != Time.time) return; // the controller did not decide this frame
            if (!ShouldDecide(Time.time, holdUntil[index], u.DemoOverride.HasValue)) return;
            if (d.Forced) { prevAction[index] = (u.DemoOverride ?? d.UtilityChoice).ToString(); return; }
            opts[0] = d.MoveAction; opts[1] = EnemyAction.Reload; opts[2] = EnemyAction.Fire; opts[3] = EnemyAction.Hold;
            avail[0] = d.AvailMove; avail[1] = d.AvailReload; avail[2] = d.AvailFire; avail[3] = true;
            MLRows.Teammates(director.Guards, u, out int alive, out int seeing);
            logger.FillContext(context);
            MLRows.ActionCells(actionCells, context, u, d, logger.CachedPlay, logger.CachedHeard, logger.CachedContactTime,
                alive, seeing, prevAction[index], d.UtilityChoice.ToString(), false, 1f, null);
            int best = -1;
            for (int i = 0; i < 4; i++)
            {
                if (!avail[i]) continue;
                actionCells[MLRows.ActionChosen] = opts[i].ToString();
                if (!actionEnc.TryEncode(actionCells, actionX, out string error)) { Warn(error); best = -1; break; }
                float p = actionModel.Predict(actionX);
                if (float.IsNaN(p)) { Warn("action model returned NaN"); best = -1; break; }
                preds[i] = p;
                if (best < 0 || p > preds[best] || p == preds[best] && opts[i] == d.UtilityChoice) best = i;
            }
            if (best < 0) { u.ClearDemoOverride(); prevAction[index] = d.UtilityChoice.ToString(); return; }
            // Keep the override alive until the policy's next decision tick.
            u.ForceDemoAction(opts[best], MLExplore.HoldSeconds + MLExplore.TickSeconds);
            holdUntil[index] = Time.time + MLExplore.HoldSeconds;
            prevAction[index] = opts[best].ToString();
        }

        // Called inside SquadTactician.Think; scores arrive as a copy and are replaced only if every available play encodes.
        PlayScore[] OverridePlays(PlayScore[] scores)
        {
            if (!Active || strategyModel == null || tactician.LastSnapshot.Members == null) return scores;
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
