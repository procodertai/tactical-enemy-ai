using System;
using UnityEngine;

namespace TacticalGame
{
    /// <summary>Flat JSON written by ML/export_trees.py. Node arrays are concatenated across trees; left/right are absolute indices.</summary>
    [Serializable]
    public sealed class MLTreeModelData
    {
        public string kind, target, modelType, ordinalCategories, optionColumn;
        public bool useInGame;
        public float baseScore;
        public float switchMargin; // play-switch hysteresis in prediction units; 0 when the file lacks it (documented: then no margin)
        public float minimumGain, commitSeconds;
        public int[] supportedMasks;
        public string[] featureName, featureSource, featureType, featureCategory, options;
        public int[] treeStart, feature, left, right;
        public float[] threshold, value;
        public bool[] missingLeft;
    }

    /// <summary>Tree-ensemble evaluator, scene-free. Same traversal as predict_json in the exporter (float32, NaN routed by missingLeft).</summary>
    public sealed class MLTreeModel
    {
        public readonly string Kind, OptionColumn;
        public readonly string[] Options;
        public readonly bool UseInGame;
        public float SwitchMargin { get { return Data.switchMargin; } }
        public readonly MLTreeModelData Data;
        public int FeatureCount { get { return Data.featureName.Length; } }
        readonly bool mean;

        public static MLTreeModel FromJson(string json) { return new MLTreeModel(JsonUtility.FromJson<MLTreeModelData>(json)); }

        public MLTreeModel(MLTreeModelData d)
        {
            if (d == null || d.feature == null || d.treeStart == null || d.featureName == null) throw new ArgumentException("model data incomplete");
            int n = d.feature.Length;
            if (d.threshold.Length != n || d.left.Length != n || d.right.Length != n || d.missingLeft.Length != n || d.value.Length != n)
                throw new ArgumentException("node arrays differ in length");
            if (d.treeStart.Length == 0) throw new ArgumentException("model has no trees");
            if (d.modelType != "sum" && d.modelType != "mean") throw new ArgumentException("unknown modelType " + d.modelType);
            for (int i = 0; i < n; i++)
            {
                if (d.feature[i] >= d.featureName.Length) throw new ArgumentException("node " + i + " feature out of range");
                if (d.feature[i] >= 0 && (d.left[i] < 0 || d.left[i] >= n || d.right[i] < 0 || d.right[i] >= n))
                    throw new ArgumentException("node " + i + " child out of range");
            }
            foreach (var s in d.treeStart) if (s < 0 || s >= n) throw new ArgumentException("treeStart out of range");
            Data = d; Kind = d.kind; OptionColumn = d.optionColumn; Options = d.options; UseInGame = d.useInGame; mean = d.modelType == "mean";
        }

        public float Predict(float[] x)
        {
            var d = Data;
            double total = 0;
            foreach (int root in d.treeStart)
            {
                int i = root;
                while (d.feature[i] >= 0)
                {
                    float v = x[d.feature[i]];
                    bool goLeft = float.IsNaN(v) ? d.missingLeft[i] : v <= d.threshold[i];
                    i = goLeft ? d.left[i] : d.right[i];
                }
                total += d.value[i];
            }
            if (mean) total /= d.treeStart.Length;
            return (float)(total + d.baseScore);
        }
    }
}
