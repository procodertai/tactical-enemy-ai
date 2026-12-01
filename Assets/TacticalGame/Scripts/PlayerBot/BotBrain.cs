namespace TacticalGame
{
    public enum BotIntent { Advance, Engage, Reload, TakeCover, Search }

    public struct BotSenses
    {
        public bool SeesGuard, HasMemory, IsReloading, CoverAvailable, InCover, UnderFire;
#if UNITY_EDITOR
        public bool EngagementCommitted;
#endif
        public float MemoryAge, Health01;
        public int Ammo, Magazine, Reserve;
        public BotGoal Goal;
    }

    // Pure (no UnityEngine). coverRoll in [0,1) is drawn once per threat episode by the caller, so cover choice does not flicker.
    public static class BotBrain
    {
        public static BotIntent Decide(BotSenses s, BotProfile p, double coverRoll)
        {
            bool cover = s.CoverAvailable && coverRoll < p.CoverChance;
            if (s.IsReloading) return cover ? BotIntent.TakeCover : BotIntent.Reload;
            if (s.Ammo == 0 && s.Reserve > 0) return s.SeesGuard && cover ? BotIntent.TakeCover : BotIntent.Reload;
            if (s.SeesGuard && (s.Health01 < 0.35f || s.UnderFire && !s.InCover) && cover) return BotIntent.TakeCover;
            if (s.SeesGuard && s.Ammo > 0) return BotIntent.Engage;
            if (!s.SeesGuard && s.Reserve > 0 && s.Ammo < p.ReloadBelow * s.Magazine) return BotIntent.Reload;
            if (!s.SeesGuard && s.HasMemory && s.MemoryAge < p.MemorySeconds && (s.Goal == BotGoal.Hunt || p.Aggression > 0.5f)) return BotIntent.Search;
            return BotIntent.Advance;
        }
    }
}
