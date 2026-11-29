namespace TacticalGame
{
    public static class MLReward
    {
        public const float TakenWeight = .5f, DeathPenalty = 50f, OutcomeBonus = 100f;

        public static float Action(float dmgToPlayer, float dmgTaken, bool died)
        {
            return dmgToPlayer - TakenWeight * dmgTaken - (died ? DeathPenalty : 0f);
        }

        public static float Outcome(string botOutcome)
        {
            return botOutcome == "Lost" ? OutcomeBonus : botOutcome == "Won" ? -OutcomeBonus : 0f;
        }
    }
}
