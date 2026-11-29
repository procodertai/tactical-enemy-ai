namespace TacticalGame
{
    public static class MLReward
    {
        public const float TakenWeight = .5f, DeathPenalty = 50f, OutcomeBonus = 100f;

        public static float Action(float dmgToPlayer, float dmgTaken, bool died)
        {
            return Squad(dmgToPlayer, dmgTaken, died ? 1 : 0);
        }

        public static float Squad(float dmgToPlayer, float dmgTaken, int deaths)
        {
            return dmgToPlayer - TakenWeight * dmgTaken - DeathPenalty * deaths;
        }

        public static float Outcome(string botOutcome)
        {
            return botOutcome == "Lost" ? OutcomeBonus : botOutcome == "Won" ? -OutcomeBonus : 0f;
        }
    }
}
