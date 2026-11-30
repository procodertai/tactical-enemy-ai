using System;
using System.Collections.Generic;
using System.Globalization;
using TacticalGame.Coordination;
using UnityEditor;
using UnityEngine;

namespace TacticalGame.Editor
{
    public static class RegularMissionMLParity
    {
        [Serializable]
        sealed class Fixture
        {
            public string[] featureNames, columns;
            public Row[] rows;
        }

        [Serializable]
        sealed class Row
        {
            public string id;
            public string[] cells;
            public float[] encoded;
            public float prediction;
        }

        [MenuItem("Tactical Game/ML Data/Check regular-mission policy parity")]
        public static void Check()
        {
            if (!RegularMissionActionPolicy.ModelAvailable)
                throw new InvalidOperationException("Regular-mission policy model is unavailable.");
            var fixtureAsset = Resources.Load<TextAsset>("ML/mission_action_parity");
            if (fixtureAsset == null) throw new InvalidOperationException("Parity fixture is unavailable.");
            var fixture = JsonUtility.FromJson<Fixture>(fixtureAsset.text);
            var expected = RegularMissionActionPolicy.FeatureNames();
            if (fixture.featureNames.Length != expected.Length || fixture.rows.Length == 0)
                throw new InvalidOperationException("Parity fixture dimensions differ from the runtime model.");
            for (int i = 0; i < expected.Length; i++)
                if (expected[i] != fixture.featureNames[i])
                    throw new InvalidOperationException("Feature mismatch at column " + i);

            var columns = new Dictionary<string, int>();
            for (int i = 0; i < fixture.columns.Length; i++) columns.Add(fixture.columns[i], i);
            var features = new float[expected.Length];
            float maxFeatureError = 0f, maxPredictionError = 0f;
            foreach (var row in fixture.rows)
            {
                string Cell(string name) => row.cells[columns[name]];
                float Number(string name) => string.IsNullOrEmpty(Cell(name)) ? float.NaN :
                    float.Parse(Cell(name), CultureInfo.InvariantCulture);
                bool Flag(string name) => Cell(name) == "1";

                var state = new UtilityInputs
                {
                    HealthFraction = Number("health01"), Ammo = (int)Number("ammo"), Capacity = (int)Number("capacity"),
                    Reserve = (int)Number("reserve"), Visible = Flag("visible"), ShotBlocked = Flag("shot_blocked"),
                    Distance = Number("visible_distance"), Range = Number("weapon_range"), CanMove = Flag("can_move"),
                    HasKnownTarget = Flag("has_known_target"), AtTacticalPosition = Flag("at_tactical_position"),
                    CoverReady = Flag("cover_ready"), FlankReady = Flag("flank_ready"), RetreatReady = Flag("retreat_ready"),
                    SupportReady = Flag("support_ready"), SettlingAfterDefense = Flag("settling_after_defense"),
                    Role = (SquadRole)Enum.Parse(typeof(SquadRole), Cell("role"))
                };
                int mask = 0;
                foreach (EnemyAction option in Enum.GetValues(typeof(EnemyAction)))
                    if (Flag("avail_" + option.ToString().ToLowerInvariant())) mask |= 1 << (int)option;
                var action = (EnemyAction)Enum.Parse(typeof(EnemyAction), Cell("chosen_action"));
                RegularMissionActionPolicy.Encode(state, Flag("shared_contact"), Number("contact_age_s"), Number("awareness"),
                    Flag("local_memory_from_vision"), (int)Number("alive_teammates"), mask, action, features);
                for (int i = 0; i < features.Length; i++)
                {
                    float error = Mathf.Abs(features[i] - row.encoded[i]);
                    if (!(error <= 1e-5f)) throw new InvalidOperationException("Encoding mismatch at " + row.id + ": " + expected[i]);
                    maxFeatureError = Mathf.Max(maxFeatureError, error);
                }
                float predictionError = Mathf.Abs(RegularMissionActionPolicy.Predict(features) - row.prediction);
                if (!(predictionError <= 1e-4f)) throw new InvalidOperationException("Prediction mismatch at " + row.id);
                maxPredictionError = Mathf.Max(maxPredictionError, predictionError);
            }
            Debug.Log($"PASS regular-mission policy parity: {fixture.rows.Length} rows, max feature error {maxFeatureError:g}, " +
                $"max prediction error {maxPredictionError:g}. Model {RegularMissionActionPolicy.ModelId}");
        }

        public static void CheckBatch()
        {
            try { Check(); EditorApplication.Exit(0); }
            catch (Exception error) { Debug.LogException(error); EditorApplication.Exit(1); }
        }
    }
}
