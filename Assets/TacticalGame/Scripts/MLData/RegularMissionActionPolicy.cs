using System;
using System.Security.Cryptography;
using TacticalGame.Coordination;
using UnityEngine;

namespace TacticalGame
{
    // The selector shares the regular Utility AI's options and executes through the same controller.
    public static class RegularMissionActionPolicy
    {
        const string ResourcePath = "ML/mission_action_model";
        static readonly string[] NumericColumns = ("health01,ammo,capacity,reserve,visible,shot_blocked,visible_distance,weapon_range," +
            "can_move,has_known_target,shared_contact,contact_age_s,at_tactical_position,cover_ready,flank_ready,retreat_ready," +
            "support_ready,settling_after_defense,awareness,local_memory_from_vision,alive_teammates,avail_reload,avail_fire,avail_hold," +
            "avail_investigate,avail_takecover,avail_flank,avail_fallback,avail_support").Split(',');
        static readonly SquadRole[] Roles = (SquadRole[])Enum.GetValues(typeof(SquadRole));
        static readonly EnemyAction[] Actions = (EnemyAction[])Enum.GetValues(typeof(EnemyAction));
        static MLTreeModel model;
        static bool loadAttempted;
        static string modelId;

        public static string ModelId { get { EnsureModel(); return modelId; } }
        public static bool ModelAvailable { get { EnsureModel(); return model != null; } }
        public static int FeatureCount => NumericColumns.Length + Roles.Length + Actions.Length;
        internal static float CommitSeconds => model.Data.commitSeconds;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetModel()
        {
            model = null;
            loadAttempted = false;
            modelId = null;
        }

        static void EnsureModel()
        {
            if (loadAttempted) return;
            loadAttempted = true;
            modelId = "unavailable";
            var asset = Resources.Load<TextAsset>(ResourcePath);
            if (asset == null) return;
            try
            {
                var candidate = MLTreeModel.FromJson(asset.text);
                var data = candidate.Data;
                if (!candidate.UseInGame || candidate.Kind != "mission_action" || candidate.OptionColumn != "chosen_action" ||
                    !Finite(data.minimumGain) || data.minimumGain < 0f || !Finite(data.commitSeconds) ||
                    data.commitSeconds <= 0f || data.commitSeconds > 3f || data.supportedMasks == null || data.supportedMasks.Length == 0)
                    throw new ArgumentException("The saved regular-mission policy has an incompatible configuration.");
                var names = FeatureNames();
                if (data.featureName.Length != names.Length)
                    throw new ArgumentException("Regular-mission feature count changed.");
                for (int i = 0; i < names.Length; i++)
                    if (data.featureName[i] != names[i]) throw new ArgumentException("Unexpected feature at " + i + ": " + data.featureName[i]);
                for (int node = 0; node < data.feature.Length; node++)
                    if (data.feature[node] >= 0 && (data.left[node] <= node || data.right[node] <= node))
                        throw new ArgumentException("The regular-mission model has a non-forward tree edge.");

                using (var hash = SHA256.Create())
                    modelId = BitConverter.ToString(hash.ComputeHash(asset.bytes)).Replace("-", "").ToLowerInvariant();
                model = candidate;
            }
            catch (Exception error)
            {
                Debug.LogWarning("Regular-mission learned actions unavailable. Using Utility AI. " + error.Message);
            }
        }

        public static string[] FeatureNames()
        {
            var names = new string[FeatureCount];
            Array.Copy(NumericColumns, names, NumericColumns.Length);
            int i = NumericColumns.Length;
            foreach (var role in Roles) names[i++] = "role=" + role;
            foreach (var action in Actions) names[i++] = "chosen_action=" + action;
            return names;
        }

        internal static bool HasRule(ActionScore[] scores)
        {
            foreach (var score in scores)
                if (score.Available && score.Priority == ActionPriority.Rule) return true;
            return false;
        }

        internal static int LegalMask(ActionScore[] scores)
        {
            int mask = 0;
            foreach (var score in scores)
                if (score.Available) mask |= 1 << (int)score.Action;
            return mask;
        }

        internal static bool InTrainingRange(UtilityInputs state, bool validSensor, float contactAge, int livingTeammates)
        {
            return validSensor && state.HasKnownTarget && state.CanMove && state.CoverReady && state.FlankReady &&
                state.RetreatReady && state.SupportReady && !state.ShotBlocked && !state.AtTacticalPosition &&
                !state.SettlingAfterDefense && livingTeammates == 2 && state.Role != SquadRole.Unassigned &&
                state.HealthFraction >= .38f && state.Ammo >= 1 && state.Ammo <= 6 && state.Capacity == 6 &&
                state.Reserve == 24 && Mathf.Approximately(state.Range, 19f) && contactAge >= 0f && contactAge <= 3.25f;
        }

        internal static bool SupportsOptions(int mask)
        {
            return ModelAvailable && Array.IndexOf(model.Data.supportedMasks, mask) >= 0;
        }

        internal static bool TryOverride(UtilityInputs state, bool teammateReport, float contactAge, float awareness,
            bool localVision, int livingTeammates, int legalMask, EnemyAction utility, float[] features, out EnemyAction candidate)
        {
            candidate = utility;
            if ((legalMask & (1 << (int)utility)) == 0) return false;
            Encode(state, teammateReport, contactAge, awareness, localVision, livingTeammates, legalMask, utility, features);
            float baseline = model.Predict(features);
            if (!Finite(baseline)) return false;
            float best = baseline;
            int candidateStart = NumericColumns.Length + Roles.Length;
            features[candidateStart + (int)utility] = 0f;
            foreach (var action in Actions)
            {
                int choice = (int)action;
                if (action == utility || (legalMask & (1 << choice)) == 0) continue;
                features[candidateStart + choice] = 1f;
                float prediction = model.Predict(features);
                features[candidateStart + choice] = 0f;
                if (!Finite(prediction)) return false;
                if (prediction > best)
                {
                    best = prediction;
                    candidate = action;
                }
            }
            return candidate != utility && best - baseline > model.Data.minimumGain;
        }

        public static void Encode(UtilityInputs state, bool teammateReport, float contactAge, float awareness,
            bool localVision, int livingTeammates, int legalMask, EnemyAction candidate, float[] destination)
        {
            int i = 0;
            destination[i++] = state.HealthFraction;
            destination[i++] = state.Ammo;
            destination[i++] = state.Capacity;
            destination[i++] = state.Reserve;
            destination[i++] = Bit(state.Visible);
            destination[i++] = Bit(state.ShotBlocked);
            destination[i++] = Finite(state.Distance) ? state.Distance : -1f;
            destination[i++] = state.Range;
            destination[i++] = Bit(state.CanMove);
            destination[i++] = Bit(state.HasKnownTarget);
            destination[i++] = Bit(teammateReport);
            destination[i++] = Finite(contactAge) ? Mathf.Round(contactAge * 100f) / 100f : -1f;
            destination[i++] = Bit(state.AtTacticalPosition);
            destination[i++] = Bit(state.CoverReady);
            destination[i++] = Bit(state.FlankReady);
            destination[i++] = Bit(state.RetreatReady);
            destination[i++] = Bit(state.SupportReady);
            destination[i++] = Bit(state.SettlingAfterDefense);
            destination[i++] = awareness;
            destination[i++] = Bit(localVision);
            destination[i++] = livingTeammates;
            foreach (var action in Actions) destination[i++] = Bit((legalMask & (1 << (int)action)) != 0);
            foreach (var role in Roles) destination[i++] = Bit(state.Role == role);
            foreach (var action in Actions) destination[i++] = Bit(action == candidate);
        }

        public static float Predict(float[] encoded) => ModelAvailable ? model.Predict(encoded) : float.NaN;

        static float Bit(bool value) => value ? 1f : 0f;
        static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
    }
}
