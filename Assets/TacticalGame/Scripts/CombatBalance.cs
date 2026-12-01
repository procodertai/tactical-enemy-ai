using UnityEngine;

namespace TacticalGame
{
    // One rule set for the player and the guards, so neither side has a stronger weapon or faster legs.
    // Rifle, PlayerController, EnemyWeapon, BasicGuard and GuardScout apply these values in Awake,
    // which overrides older numbers saved in the scenes. Tune the game here.
    public static class CombatBalance
    {
        public const float MaxHealth = 100f;

        public const float Damage = 25f;
        public const float RoundsPerSecond = 7f;
        public const float ShotInterval = 1f / RoundsPerSecond;
        public const float Range = 90f;
        public const int MagazineSize = 24;
        public const int StartingReserve = 120;
        public const float ReloadSeconds = 1.7f;

        public const float WalkSpeed = 5f;
        public const float SprintSpeed = 8f;

        // The player aims by hand, so guards get human-like limits instead of perfect aim:
        // a short reaction before the first shot at a newly seen target, and spread on every shot.
        public const float GuardReactionSeconds = .5f;
        public const float GuardSpreadDegrees = 4f;

        // Random direction inside a cone around `direction`. Misses become likelier with distance.
        public static Vector3 Scatter(Vector3 direction, float spreadDegrees)
        {
            direction.Normalize();
            if (spreadDegrees <= 0f) return direction;
            Vector2 offset = Random.insideUnitCircle * Mathf.Tan(spreadDegrees * Mathf.Deg2Rad);
            return (Quaternion.LookRotation(direction) * new Vector3(offset.x, offset.y, 1f)).normalized;
        }
    }
}
