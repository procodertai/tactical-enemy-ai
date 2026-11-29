using System;

namespace TacticalGame
{
    public struct MLPick { public int Index; public bool Explored; public float Propensity; }

    public static class MLExplore
    {
        public const float Rate = 0.2f, CommitSeconds = 1f, TickSeconds = 0.2f, WindowSeconds = 3f,
            StrategyRate = 0.3f, HoldSeconds = 3f;

        public static MLPick Choose(bool[] available, int utilityIndex, System.Random rng, float rate)
        {
            if (!available[utilityIndex]) throw new ArgumentException("Utility choice is not available");
            if (rate <= 0f) return new MLPick { Index = utilityIndex, Explored = false, Propensity = 1f };
            int k = 0;
            foreach (var a in available) if (a) k++;
            int pick = utilityIndex;
            bool explored = rng.NextDouble() < rate;
            if (explored)
            {
                int n = rng.Next(k);
                for (int i = 0; i < available.Length; i++)
                    if (available[i] && n-- == 0) { pick = i; break; }
            }
            float p = rate / k + (pick == utilityIndex ? 1f - rate : 0f);
            return new MLPick { Index = pick, Explored = explored, Propensity = p };
        }

        public static bool KeepOverride(bool forced, float now, float until, bool overrideAvailable)
        {
            return !forced && now < until && overrideAvailable;
        }

        public static float Swing(float dealt, float taken, bool died, float maxHealth)
        {
            return dealt - taken - (died ? maxHealth : 0f);
        }
    }
}
