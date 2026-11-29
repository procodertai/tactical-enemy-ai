using System;
using System.Collections.Generic;
using System.Globalization;

namespace TacticalGame
{
    /// <summary>Encodes one raw log row (cells in MLCsv column order) into the model's feature vector, mirroring ML/mlsearch/data.py encode().</summary>
    public sealed class MLFeatureEncoder
    {
        readonly string[] type, category, source;
        readonly int[] col;
        readonly string[] ordinal;
        readonly Dictionary<string, HashSet<string>> known = new Dictionary<string, HashSet<string>>();

        public MLFeatureEncoder(MLTreeModel model, string[] csvColumns)
        {
            var d = model.Data;
            type = d.featureType; category = d.featureCategory; source = d.featureSource;
            ordinal = string.IsNullOrEmpty(d.ordinalCategories) ? new string[0] : d.ordinalCategories.Split('|');
            col = new int[type.Length];
            for (int i = 0; i < col.Length; i++)
            {
                col[i] = Array.IndexOf(csvColumns, source[i]);
                if (col[i] < 0) throw new ArgumentException("model feature source '" + source[i] + "' is not a log column");
                if (type[i] == "onehot")
                {
                    HashSet<string> set;
                    if (!known.TryGetValue(source[i], out set)) known[source[i]] = set = new HashSet<string>();
                    set.Add(category[i]);
                }
            }
        }

        public bool TryEncode(string[] cells, float[] into, out string error)
        {
            error = null;
            for (int i = 0; i < col.Length; i++)
            {
                string c = cells[col[i]], name = source[i];
                bool empty = string.IsNullOrEmpty(c);
                switch (type[i])
                {
                    case "onehot":
                        if (!empty && !known[name].Contains(c)) { error = "unknown category '" + c + "' in column " + name; return false; }
                        into[i] = c == category[i] ? 1f : 0f;
                        break;
                    case "missing": into[i] = empty ? 1f : 0f; break;
                    case "ordinal":
                        if (empty) { into[i] = float.NaN; break; }
                        int k = Array.IndexOf(ordinal, c);
                        if (k < 0) { error = "unknown ordinal '" + c + "' in column " + name; return false; }
                        into[i] = k;
                        break;
                    case "binary":
                        if (c != "1" && c != "0") { error = "bad binary '" + c + "' in column " + name; return false; }
                        into[i] = c == "1" ? 1f : 0f;
                        break;
                    case "numeric":
                        if (empty) { into[i] = float.NaN; break; }
                        double f; // parse as double then round once to float32, like the Python encoder
                        if (!double.TryParse(c, NumberStyles.Float, CultureInfo.InvariantCulture, out f) || double.IsNaN(f) || double.IsInfinity(f))
                        { error = "bad number '" + c + "' in column " + name; return false; }
                        into[i] = (float)f;
                        break;
                    default: error = "unknown feature type '" + type[i] + "' for " + name; return false;
                }
            }
            return true;
        }
    }
}
