// Out-of-Unity parity harness: ParityHost <model.json> <parity.json>. Has its own tiny JSON reader because JsonUtility is native to the editor.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using TacticalGame;

static class Json
{
    public static object Parse(string s) { int i = 0; var v = Val(s, ref i); return v; }
    static void Ws(string s, ref int i) { while (i < s.Length && char.IsWhiteSpace(s[i])) i++; }
    static object Val(string s, ref int i)
    {
        Ws(s, ref i);
        char c = s[i];
        if (c == '{')
        {
            var d = new Dictionary<string, object>(); i++; Ws(s, ref i);
            if (s[i] == '}') { i++; return d; }
            while (true)
            {
                Ws(s, ref i); var k = Str(s, ref i); Ws(s, ref i); i++; d[k] = Val(s, ref i); Ws(s, ref i);
                if (s[i++] == '}') return d;
            }
        }
        if (c == '[')
        {
            var l = new List<object>(); i++; Ws(s, ref i);
            if (s[i] == ']') { i++; return l; }
            while (true) { l.Add(Val(s, ref i)); Ws(s, ref i); if (s[i++] == ']') return l; }
        }
        if (c == '"') return Str(s, ref i);
        if (s.Substring(i, 4) == "true") { i += 4; return true; }
        if (s.Substring(i, 5) == "false") { i += 5; return false; }
        if (s.Substring(i, 4) == "null") { i += 4; return null; }
        if (s[i] == 'I') { i += 8; return double.PositiveInfinity; }  // Python writes Infinity for sklearn's NaN-only splits
        if (s[i] == '-' && s[i + 1] == 'I') { i += 9; return double.NegativeInfinity; }
        int st = i;
        while (i < s.Length && "+-0123456789.eE".IndexOf(s[i]) >= 0) i++;
        return double.Parse(s.Substring(st, i - st), CultureInfo.InvariantCulture);
    }
    static string Str(string s, ref int i)
    {
        var sb = new StringBuilder(); i++;
        while (s[i] != '"')
        {
            if (s[i] == '\\')
            {
                i++;
                switch (s[i]) { case 'n': sb.Append('\n'); break; case 't': sb.Append('\t'); break; case 'u': sb.Append((char)Convert.ToInt32(s.Substring(i + 1, 4), 16)); i += 4; break; default: sb.Append(s[i]); break; }
            }
            else sb.Append(s[i]);
            i++;
        }
        i++;
        return sb.ToString();
    }
}

static class ParityHost
{
    static bool failed;
    static void Fail(string m) { Console.WriteLine("FAIL " + m); failed = true; }

    static List<object> L(Dictionary<string, object> d, string k) { return (List<object>)d[k]; }
    static string[] Strs(Dictionary<string, object> d, string k) { return L(d, k).Select(o => (string)o).ToArray(); }
    static float[] Floats(Dictionary<string, object> d, string k) { return L(d, k).Select(o => (float)(double)o).ToArray(); }
    static int[] Ints(Dictionary<string, object> d, string k) { return L(d, k).Select(o => (int)(double)o).ToArray(); }

    static MLTreeModelData Data(Dictionary<string, object> d)
    {
        return new MLTreeModelData
        {
            kind = (string)d["kind"], target = (string)d["target"], modelType = (string)d["modelType"], ordinalCategories = (string)d["ordinalCategories"],
            optionColumn = (string)d["optionColumn"], useInGame = (bool)d["useInGame"], baseScore = (float)(double)d["baseScore"],
            featureName = Strs(d, "featureName"), featureSource = Strs(d, "featureSource"), featureType = Strs(d, "featureType"),
            featureCategory = Strs(d, "featureCategory"), options = Strs(d, "options"),
            treeStart = Ints(d, "treeStart"), feature = Ints(d, "feature"), left = Ints(d, "left"), right = Ints(d, "right"),
            threshold = Floats(d, "threshold"), value = Floats(d, "value"), missingLeft = L(d, "missingLeft").Select(o => (bool)o).ToArray(),
        };
    }

    static float ParseEnc(string s) { return s == "NaN" ? float.NaN : float.Parse(s, NumberStyles.Float, CultureInfo.InvariantCulture); }

    static void UnitCases()
    {
        var d = new MLTreeModelData
        {
            kind = "t", modelType = "sum", ordinalCategories = "", optionColumn = "o", options = new string[0],
            featureName = new[] { "c=a", "c=b", "x", "x_missing" }, featureSource = new[] { "c", "c", "x", "x" },
            featureType = new[] { "onehot", "onehot", "numeric", "missing" }, featureCategory = new[] { "a", "b", "", "" },
            treeStart = new[] { 0 }, feature = new[] { -1 }, left = new[] { -1 }, right = new[] { -1 }, threshold = new[] { 0f }, value = new[] { 1f }, missingLeft = new[] { false },
        };
        var enc = new MLFeatureEncoder(new MLTreeModel(d), new[] { "c", "x" });
        var v = new float[4]; string err;
        if (enc.TryEncode(new[] { "zzz", "1" }, v, out err) || err == null || !err.Contains("c")) Fail("UnknownCategoryFallsBack");
        else Console.WriteLine("PASS UnknownCategoryFallsBack");
        if (!enc.TryEncode(new[] { "a", "" }, v, out err) || !float.IsNaN(v[2]) || v[3] != 1f || v[0] != 1f || v[1] != 0f) Fail("EmptyNumericIsNaN");
        else Console.WriteLine("PASS EmptyNumericIsNaN");
        if (enc.TryEncode(new[] { "a", "NaN" }, v, out err) || enc.TryEncode(new[] { "a", "abc" }, v, out err)) Fail("BadNumberRejected");
        else Console.WriteLine("PASS BadNumberRejected");
    }

    static int Main(string[] args)
    {
        UnitCases();
        var md = (Dictionary<string, object>)Json.Parse(File.ReadAllText(args[0]));
        var pd = (Dictionary<string, object>)Json.Parse(File.ReadAllText(args[1]));
        var model = new MLTreeModel(Data(md));
        var cols = Strs(pd, "columns");
        var rows = Strs(pd, "rows");
        var expect = Strs(pd, "encodedText").Select(ParseEnc).ToArray();
        var pred = L(pd, "prediction").Select(o => (double)o).ToArray();
        int n = (int)(double)pd["rowCount"], f = model.FeatureCount;
        if (rows.Length != n * cols.Length || expect.Length != n * f || pred.Length != n) { Fail(model.Kind + " parity file shape"); return 1; }
        var enc = new MLFeatureEncoder(model, cols);
        var x = new float[f];
        int bad = 0; double max = 0;
        for (int r = 0; r < n; r++)
        {
            string err;
            if (!enc.TryEncode(rows.Skip(r * cols.Length).Take(cols.Length).ToArray(), x, out err)) { Fail(model.Kind + " encoder row " + r + ": " + err); bad++; continue; }
            for (int j = 0; j < f; j++)
            {
                float e = expect[r * f + j];
                if (!(x[j] == e || (float.IsNaN(x[j]) && float.IsNaN(e)))) { if (bad++ < 5) Fail(model.Kind + " encoder row " + r + " feature " + model.Data.featureName[j] + ": " + x[j] + " != " + e); }
            }
            max = Math.Max(max, Math.Abs(model.Predict(x) - pred[r]));
        }
        if (bad == 0) Console.WriteLine("PASS " + model.Kind + " encoder rows=" + n);
        if (max > 1e-4) Fail(model.Kind + " predict max_err=" + max.ToString("g4", CultureInfo.InvariantCulture));
        else Console.WriteLine("PASS " + model.Kind + " predict rows=" + n + " max_err=" + max.ToString("g4", CultureInfo.InvariantCulture));
        return failed ? 1 : 0;
    }
}
