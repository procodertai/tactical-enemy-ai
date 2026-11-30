using System;

namespace TacticalGame
{
    public enum BotSkill { Pro, Amateur, Casual }
    public enum BotGoal { Objective, Hunt }

    // Pure data + sampling (no UnityEngine) so it can be checked outside the editor. Means are design starting points.
    public struct BotProfile
    {
        public BotSkill Skill;
        public float ReactionSeconds, AimErrorDegrees, Overshoot, TurnSpeedDegrees, BurstPause, ReloadBelow, CoverChance, PeekSeconds, Aggression, MemorySeconds;
        public int BurstShots;
    }

    public static class BotProfiles
    {
        public static BotProfile Mean(BotSkill s)
        {
            switch (s)
            {
                case BotSkill.Pro: return Make(s, .20f, .6f, .05f, 600, 3, .25f, .5f, .9f, .6f, 6);
                case BotSkill.Amateur: return Make(s, .27f, 1.5f, .15f, 400, 5, .35f, .35f, .6f, 1f, 4);
                default: return Make(s, .35f, 3f, .30f, 250, 10, .15f, 0f, .2f, 1.6f, 2.5f);
            }
        }

        static BotProfile Make(BotSkill s, float react, float aim, float over, float turn, int burst, float pause, float reload, float cover, float peek, float memory)
        {
            return new BotProfile { Skill = s, ReactionSeconds = react, AimErrorDegrees = aim, Overshoot = over, TurnSpeedDegrees = turn, BurstShots = burst,
                BurstPause = pause, ReloadBelow = reload, CoverChance = cover, PeekSeconds = peek, Aggression = .55f, MemorySeconds = memory };
        }

        public static BotProfile Sample(BotSkill s, Random rng)
        {
            var p = Mean(s);
            float[] reactionSd = { .03f, .05f, .07f };
            p.ReactionSeconds = Draw(rng, p.ReactionSeconds, reactionSd[(int)s], .12f, .8f);
            p.AimErrorDegrees = Draw(rng, p.AimErrorDegrees, .2f * p.AimErrorDegrees, .1f, 8f);
            p.Overshoot = Draw(rng, p.Overshoot, .2f * p.Overshoot, 0f, .6f);
            p.TurnSpeedDegrees = Draw(rng, p.TurnSpeedDegrees, .1f * p.TurnSpeedDegrees, 100f, 900f);
            p.BurstPause = Draw(rng, p.BurstPause, .2f * p.BurstPause, .05f, 1f);
            p.PeekSeconds = Draw(rng, p.PeekSeconds, .2f * p.PeekSeconds, .3f, 3f);
            p.MemorySeconds = Draw(rng, p.MemorySeconds, .15f * p.MemorySeconds, 1f, 10f);
            p.Aggression = .2f + .7f * (float)rng.NextDouble();
            return p;
        }

        public static BotSkill PickSkill(Random rng) { return (BotSkill)rng.Next(3); }
        public static BotGoal PickGoal(Random rng) { return rng.Next(2) == 0 ? BotGoal.Objective : BotGoal.Hunt; }

        // Box-Muller normal, clipped to [lo, hi].
        static float Draw(Random rng, float mean, float sd, float lo, float hi)
        {
            double u1 = 1.0 - rng.NextDouble(), u2 = rng.NextDouble();
            double z = Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Cos(2.0 * Math.PI * u2);
            return Math.Min(hi, Math.Max(lo, (float)(mean + sd * z)));
        }
    }
}
