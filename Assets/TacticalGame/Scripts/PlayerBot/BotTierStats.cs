using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace TacticalGame
{
    // Pure statistics for the tier sanity check and the time-scale check (scene-free so the harness can test it).
    public static class BotTierStats
    {
        public struct Row { public string Skill, Outcome; public int Shots, Hits; public double Duration, Swing; public double? Delay; }
        public struct Stat { public int N; public double Mean, Var; }

        public static readonly string[] Tiers = { "Pro", "Amateur", "Casual" };
        const string Hit = "hit rate", Delay = "first-shot delay", Swing = "damage dealt-taken", Win = "win rate", Dur = "duration";

        public static List<Row> Parse(string[] lines)
        {
            var h = lines[0].Split(',');
            int C(string n) { int i = Array.IndexOf(h, n); if (i < 0) throw new Exception("CSV column missing: " + n); return i; }
            int skill = C("bot_skill"), outcome = C("outcome"), dur = C("duration_s"), shots = C("shots"), hits = C("hits"),
                dealt = C("damage_dealt"), taken = C("damage_taken"), delay = C("mean_first_shot_delay_s");
            double D(string s) { return double.Parse(s, CultureInfo.InvariantCulture); }
            var rows = new List<Row>();
            for (int i = 1; i < lines.Length; i++)
            {
                if (lines[i].Length == 0) continue;
                var c = lines[i].Split(',');
                rows.Add(new Row { Skill = c[skill], Outcome = c[outcome], Duration = D(c[dur]), Shots = int.Parse(c[shots]), Hits = int.Parse(c[hits]),
                    Swing = D(c[dealt]) - D(c[taken]), Delay = c[delay].Length == 0 ? (double?)null : D(c[delay]) });
            }
            return rows;
        }

        // Rows with shots == 0 drop out of the hit rate; empty delay drops out of the delay mean.
        public static Stat Metric(List<Row> rows, string tier, string metric)
        {
            var v = new List<double>();
            foreach (var r in rows)
            {
                if (r.Skill != tier) continue;
                if (metric == Hit) { if (r.Shots > 0) v.Add((double)r.Hits / r.Shots); }
                else if (metric == Delay) { if (r.Delay.HasValue) v.Add(r.Delay.Value); }
                else if (metric == Swing) v.Add(r.Swing);
                else if (metric == Win) v.Add(r.Outcome == "Won" ? 1 : 0);
                else v.Add(r.Duration);
            }
            var s = new Stat { N = v.Count };
            if (s.N == 0) return s;
            double sum = 0; foreach (var x in v) sum += x;
            s.Mean = sum / s.N;
            if (s.N > 1) { double q = 0; foreach (var x in v) q += (x - s.Mean) * (x - s.Mean); s.Var = q / (s.N - 1); }
            return s;
        }

        static string F(double d) { return d.ToString("0.###", CultureInfo.InvariantCulture); }

        // Pro > Amateur > Casual on hit rate and swing, Pro < Amateur < Casual on delay. Win rate and duration are only reported.
        public static string TierReport(List<Row> rows, List<string> failures)
        {
            var sb = new StringBuilder("tier,n,hit_rate,first_shot_delay_s,swing,win_rate,duration_s\n");
            var st = new Dictionary<string, Stat[]>();
            foreach (var t in Tiers)
            {
                var m = new[] { Metric(rows, t, Hit), Metric(rows, t, Delay), Metric(rows, t, Swing), Metric(rows, t, Win), Metric(rows, t, Dur) };
                st[t] = m;
                sb.Append(t + "," + m[2].N + "," + F(m[0].Mean) + " (n=" + m[0].N + ")," + F(m[1].Mean) + " (n=" + m[1].N + ")," + F(m[2].Mean) + "," + F(m[3].Mean) + "," + F(m[4].Mean) + "\n");
                for (int i = 0; i < 3; i++) if (m[i].N == 0) failures.Add("Tier " + t + " has no usable rows for " + new[] { Hit, Delay, Swing }[i] + ".");
            }
            if (failures.Count > 0) return sb.ToString();
            var names = new[] { Hit, Delay, Swing };
            for (int i = 0; i < 3; i++)
            {
                bool higher = i != 1;
                double p = st["Pro"][i].Mean, a = st["Amateur"][i].Mean, c = st["Casual"][i].Mean;
                if (higher ? !(p > a) : !(p < a)) failures.Add(names[i] + ": Pro " + F(p) + (higher ? " !> " : " !< ") + "Amateur " + F(a));
                if (higher ? !(a > c) : !(a < c)) failures.Add(names[i] + ": Amateur " + F(a) + (higher ? " !> " : " !< ") + "Casual " + F(c));
            }
            return sb.ToString();
        }

        // PASS per tier and metric if |mean1 - mean4| <= 2 * sqrt(var1/n1 + var4/n4).
        public static string ScaleReport(List<Row> r1, List<Row> r4, List<string> failures)
        {
            var sb = new StringBuilder("tier,metric,mean_1x,mean_4x,2*SE,result\n");
            foreach (var t in Tiers)
                foreach (var name in new[] { Hit, Swing })
                {
                    Stat a = Metric(r1, t, name), b = Metric(r4, t, name);
                    if (a.N < 2 || b.N < 2) { failures.Add("Tier " + t + " has fewer than 2 usable rows for " + name + " (1x n=" + a.N + ", 4x n=" + b.N + ")."); continue; }
                    double se2 = 2 * Math.Sqrt(a.Var / a.N + b.Var / b.N), diff = Math.Abs(a.Mean - b.Mean);
                    bool ok = diff <= se2;
                    sb.Append(t + "," + name + "," + F(a.Mean) + "," + F(b.Mean) + "," + F(se2) + "," + (ok ? "PASS" : "FAIL") + "\n");
                    if (!ok) failures.Add(t + " " + name + ": |" + F(a.Mean) + " - " + F(b.Mean) + "| = " + F(diff) + " > 2*SE " + F(se2) + ".");
                }
            if (failures.Count > 0) failures.Add("collect at 1x");
            return sb.ToString();
        }
    }
}
