using UnityEngine;

namespace TacticalGame
{
    public sealed partial class UtilityEnemyController
    {
        public int LearnedDecisionCount { get; private set; }
        public int LearnedOverrideCount { get; private set; }
        public int LearnedFallbackCount { get; private set; }
        public int LearnedBlockedCount { get; private set; }

        EnemyAction? learnedAction;
        float learnedUntil;
        bool learnedWithVision, resumeUtility;
        Vector3? learnedReportPosition;
        ActionScore[] learnedScores;
        float[] learnedFeatures;

        bool KeepLearnedAction(GameSession game, bool enabled, bool newTeammateSighting)
        {
            if (!enabled || !learnedAction.HasValue || Time.time >= learnedUntil || !inputs.HasKnownTarget ||
                newTeammateSighting || (!learnedWithVision && inputs.Visible) || game.TargetsDown != 0)
                return false;
            if (learnedReportPosition.HasValue && TeammateSighting.HasValue &&
                (learnedReportPosition.Value - TeammateSighting.Value.ObservedPosition).sqrMagnitude >= 4f) return false;
            return !RegularMissionActionPolicy.HasRule(Scores) &&
                (RegularMissionActionPolicy.LegalMask(Scores) & (1 << (int)learnedAction.Value)) != 0;
        }

        void ReleaseLearnedAction(GameSession game)
        {
            if (!learnedAction.HasValue) return;
            learnedAction = null;
            learnedReportPosition = null;
            resumeUtility = true;
            if (game != null) game.ReleaseLearnedAction(this);
        }

        bool TryLearnedAction(GameSession game, EnemyAction utility, out EnemyAction chosen)
        {
            chosen = utility;
            if (RegularMissionActionPolicy.HasRule(Scores)) return false;

            var sensor = (observations as PerceptionObservation)?.Perception;
            float age = inputs.Visible ? 0f : TeammateSighting.HasValue
                ? Time.time - TeammateSighting.Value.ObservedAt
                : sensor != null && sensor.HasLastKnown ? Time.time - sensor.LastKnownAt : float.NaN;
            int teammates = game.targets.Length - game.TargetsDown - 1;
            int mask = RegularMissionActionPolicy.LegalMask(Scores);
            if (!game.LearnedActionSlotFree ||
                !RegularMissionActionPolicy.InTrainingRange(inputs, sensor != null, age, teammates) ||
                !RegularMissionActionPolicy.SupportsOptions(mask))
            {
                LearnedBlockedCount++;
                return false;
            }

            if (learnedFeatures == null) learnedFeatures = new float[RegularMissionActionPolicy.FeatureCount];
            LearnedDecisionCount++;
            if (!RegularMissionActionPolicy.TryOverride(inputs, TeammateSighting.HasValue, age, sensor.Awareness,
                sensor.LastKnownFromVision, teammates, mask, utility, learnedFeatures, out var candidate))
            {
                LearnedFallbackCount++;
                return false;
            }

            chosen = candidate;
            learnedAction = candidate;
            learnedUntil = Time.time + RegularMissionActionPolicy.CommitSeconds;
            learnedWithVision = inputs.Visible;
            learnedReportPosition = TeammateSighting?.ObservedPosition;
            game.ClaimLearnedAction(this, learnedUntil);
            LearnedOverrideCount++;
            return true;
        }
    }
}
