using System.Globalization;

namespace TacticalGame
{
    // Pure CSV formatting for the bot round summary (kept scene-free so it can be unit-tested).
    public static class BotRoundCsv
    {
        public const string Header = "session_id,round_id,seed,time_scale,bot_skill,bot_goal,reaction_s,aim_error_deg,overshoot,turn_speed_deg,burst_shots,burst_pause_s,reload_below,cover_chance,peek_s,aggression,memory_s,outcome,duration_s,shots,hits,damage_dealt,damage_taken,guards_killed,terminals_done,engagements,mean_first_shot_delay_s,difficulty";

        static string F(float v) { return v.ToString("0.####", CultureInfo.InvariantCulture); }

        public static string Row(string session, int round, int seed, float timeScale, BotProfile p, BotGoal goal, string outcome, float duration,
            int shots, int hits, float dealt, float taken, int killed, int terminals, int engagements, float firstShotDelaySum, string difficulty)
        {
            // No engagement means no measurement: an empty field, never a fake 0.
            string delay = engagements > 0 ? F(firstShotDelaySum / engagements) : "";
            return string.Join(",", session, round.ToString(CultureInfo.InvariantCulture), seed.ToString(CultureInfo.InvariantCulture), F(timeScale),
                p.Skill.ToString(), goal.ToString(), F(p.ReactionSeconds), F(p.AimErrorDegrees), F(p.Overshoot), F(p.TurnSpeedDegrees),
                p.BurstShots.ToString(CultureInfo.InvariantCulture), F(p.BurstPause), F(p.ReloadBelow), F(p.CoverChance), F(p.PeekSeconds),
                F(p.Aggression), F(p.MemorySeconds), outcome, F(duration), shots.ToString(CultureInfo.InvariantCulture),
                hits.ToString(CultureInfo.InvariantCulture), F(dealt), F(taken), killed.ToString(CultureInfo.InvariantCulture),
                terminals.ToString(CultureInfo.InvariantCulture), engagements.ToString(CultureInfo.InvariantCulture), delay, difficulty ?? "");
        }
    }
}
