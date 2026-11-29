using System;

namespace TacticalGame
{
    // Pure statistics for the AI comparison (System only, deterministic for a seed).
    public static class MLStats
    {
        public static double Mean(double[] x)
        {
            if (x == null || x.Length == 0) return double.NaN;
            double s = 0;
            foreach (var v in x) s += v;
            return s / x.Length;
        }

        // Paired percentile bootstrap of mean(a - b) at 95%. Pairs are run k of both modes (same seed), so a and b must be the same length.
        public static void BootstrapDiffCI(double[] a, double[] b, int resamples, int seed, out double lo, out double hi)
        {
            if (a == null || b == null || a.Length != b.Length || a.Length == 0 || resamples < 2)
                throw new ArgumentException("BootstrapDiffCI needs two non-empty arrays of equal length and resamples >= 2.");
            int n = a.Length;
            var d = new double[n];
            for (int i = 0; i < n; i++) d[i] = a[i] - b[i];
            var rng = new Random(seed);
            var means = new double[resamples];
            for (int r = 0; r < resamples; r++)
            {
                double s = 0;
                for (int i = 0; i < n; i++) s += d[rng.Next(n)];
                means[r] = s / n;
            }
            Array.Sort(means);
            lo = means[(int)(0.025 * (resamples - 1))];
            hi = means[(int)Math.Ceiling(0.975 * (resamples - 1))];
        }
    }
}
