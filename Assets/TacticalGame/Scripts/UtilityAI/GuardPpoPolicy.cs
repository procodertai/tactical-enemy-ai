using System;
using TacticalGame.Coordination;
using UnityEngine;

namespace TacticalGame
{
    public sealed class GuardPpoPolicy
    {
        public const int ObservationSize = 28;
        public const int ActionCount = 8;
        const int HiddenSize = 64;
        static GuardPpoPolicy shared;
        static bool loadAttempted;

        [Serializable]
        sealed class Layer
        {
            public float[] weights, bias;

            public bool IsValid(int inputs, int outputs) =>
                weights != null && bias != null && weights.Length == inputs * outputs &&
                bias.Length == outputs && Array.TrueForAll(weights, IsFinite) && Array.TrueForAll(bias, IsFinite);

            static bool IsFinite(float number) => !float.IsNaN(number) && !float.IsInfinity(number);

            public float Evaluate(float[] input, int index)
            {
                float sum = bias[index];
                int start = index * input.Length;
                for (int i = 0; i < input.Length; i++) sum += weights[start + i] * input[i];
                return sum;
            }
        }

        [Serializable]
        sealed class Model
        {
            public int schema;
            public Layer first, second, actions;
        }

        public sealed class Workspace
        {
            internal readonly float[] observation = new float[ObservationSize];
            internal readonly float[] first = new float[HiddenSize], second = new float[HiddenSize];
        }

        readonly Model model;

        GuardPpoPolicy(Model model) => this.model = model;

        public static GuardPpoPolicy LoadShared()
        {
            if (loadAttempted) return shared;
            loadAttempted = true;
            var asset = Resources.Load<TextAsset>("GuardPpoUpdate128");
            try
            {
                var model = asset == null ? null : JsonUtility.FromJson<Model>(asset.text);
                if (model == null || model.schema != 1 || model.first?.IsValid(ObservationSize, HiddenSize) != true ||
                    model.second?.IsValid(HiddenSize, HiddenSize) != true || model.actions?.IsValid(HiddenSize, ActionCount) != true)
                    throw new InvalidOperationException("Missing or invalid update-128 actor weights.");
                shared = new GuardPpoPolicy(model);
            }
            catch (Exception error)
            {
                Debug.LogError("PPO Squad is unavailable. " + error.Message);
            }
            return shared;
        }

        public EnemyAction? Select(UtilityInputs inputs, int mask, float age, bool sharedSighting, Workspace workspace)
        {
            EncodeObservation(inputs, mask, age, sharedSighting, workspace.observation);
            return Select(workspace.observation, mask, workspace);
        }

        public EnemyAction? Select(float[] observation, int mask, Workspace workspace)
        {
            if (observation.Length != ObservationSize || mask <= 0 || mask >= (1 << ActionCount)) return null;
            Activate(model.first, observation, workspace.first);
            Activate(model.second, workspace.first, workspace.second);
            int chosen = -1;
            float best = float.NegativeInfinity;
            for (int action = 0; action < ActionCount; action++)
            {
                if ((mask & (1 << action)) == 0) continue;
                float score = model.actions.Evaluate(workspace.second, action);
                if (score <= best) continue;
                chosen = action;
                best = score;
            }
            return chosen < 0 ? (EnemyAction?)null : (EnemyAction)chosen;
        }

        static void Activate(Layer layer, float[] input, float[] output)
        {
            for (int i = 0; i < output.Length; i++)
                output[i] = (float)Math.Tanh(layer.Evaluate(input, i));
        }

        public static void EncodeObservation(UtilityInputs x, int mask, float age, bool shared, float[] features)
        {
            features[0] = Mathf.Clamp01(x.HealthFraction);
            features[1] = Mathf.Clamp01(x.Ammo / (float)Mathf.Max(1, x.Capacity));
            features[2] = Mathf.Clamp01(x.Reserve / (3f * Mathf.Max(1, x.Capacity)));
            features[3] = Flag(x.Visible);
            features[4] = Flag(x.ShotBlocked);
            features[5] = x.Visible || x.HasKnownTarget ? Mathf.Clamp01(x.Distance / Mathf.Max(1f, x.Range * 2f)) : 1f;
            features[6] = Flag(x.HasKnownTarget);
            features[7] = Flag(shared);
            features[8] = Mathf.Clamp01(age / 20f);
            features[9] = Flag(x.CanMove);
            features[10] = Flag(x.AtTacticalPosition);
            features[11] = Flag(x.CoverReady);
            features[12] = Flag(x.FlankReady);
            features[13] = Flag(x.RetreatReady);
            features[14] = Flag(x.SupportReady);
            features[15] = Flag(x.SettlingAfterDefense);
            features[16] = Flag(x.Role == SquadRole.Unassigned);
            features[17] = Flag(x.Role == SquadRole.Attacker);
            features[18] = Flag(x.Role == SquadRole.Flanker);
            features[19] = Flag(x.Role == SquadRole.Support);
            for (int i = 0; i < ActionCount; i++) features[20 + i] = Flag((mask & (1 << i)) != 0);
        }

        static float Flag(bool value) => value ? 1f : 0f;
    }
}
