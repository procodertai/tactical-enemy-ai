using UnityEngine;

namespace TacticalGame
{
    // Temporary combat baseline: stand, turn, warn, shoot on a fixed timer.
    // Perception supplies visual confirmation before the attack warning starts.
    [RequireComponent(typeof(TargetDummy))]
    public sealed class BasicGuard : MonoBehaviour
    {
        // Gameplay values come from CombatBalance in Awake, so this guard matches the player's rifle.
        [Min(1)] public float range = CombatBalance.Range;
        [Min(.1f)] public float warningSeconds = CombatBalance.GuardReactionSeconds;
        [Min(.05f)] public float shotInterval = CombatBalance.ShotInterval;
        [Min(1)] public float damage = CombatBalance.Damage;
        [Min(0)] public float spreadDegrees = CombatBalance.GuardSpreadDegrees;
        public Light warningLight;
        public LineRenderer tracer;
        public bool CanShoot { get; private set; }
        public int ShotsFired { get; private set; }
        TargetDummy target;
        GuardPerception perception;
        float shotAt;
        float flashUntil;

        void Awake()
        {
            target = GetComponent<TargetDummy>();
            range = CombatBalance.Range; warningSeconds = CombatBalance.GuardReactionSeconds;
            shotInterval = CombatBalance.ShotInterval; damage = CombatBalance.Damage;
            spreadDegrees = CombatBalance.GuardSpreadDegrees;
            if (target.health != null) { target.health.maximum = CombatBalance.MaxHealth; target.health.ResetHealth(); }
            tracer.enabled = false;
        }

        void Update()
        {
            var game = GameSession.Instance;
            if (game == null) return;
            tracer.enabled = Time.time < flashUntil && game.State == RoundState.Playing;
            if (perception == null) TryGetComponent(out perception);
            if (!target.health.IsAlive || !game.CanControl || perception == null ||
                !perception.CanSeeTarget || perception.State != GuardPerception.AwarenessState.Alerted)
            {
                CanShoot = false;
                warningLight.enabled = false;
                return;
            }
            Vector3 origin = transform.position + Vector3.up * 1.45f;
            Vector3 direction = game.player.viewCamera.transform.position - origin;
            bool clear = direction.sqrMagnitude < range * range &&
                Physics.Raycast(origin, direction.normalized, out var hit, range, ~0, QueryTriggerInteraction.Ignore) &&
                hit.collider.GetComponentInParent<PlayerController>() == game.player;
            if (!clear)
            {
                CanShoot = false;
                warningLight.enabled = false;
                return;
            }
            Vector3 facing = direction; facing.y = 0f;
            if (facing.sqrMagnitude > .01f)
                target.body.rotation = Quaternion.Slerp(target.body.rotation, Quaternion.LookRotation(facing), Time.deltaTime * 6f);
            if (!CanShoot) { CanShoot = true; shotAt = Time.time + warningSeconds; }
            warningLight.enabled = true;
            warningLight.intensity = 1.3f + Mathf.Sin(Time.time * 14f) * .6f;
            if (Time.time < shotAt) return;
            shotAt = Time.time + shotInterval;
            ShotsFired++;
            // Recheck the actual first collision every shot, with spread. Walls and other guards stop bullets.
            Vector3 aim = CombatBalance.Scatter(direction, spreadDegrees);
            Vector3 end = origin + aim * range;
            if (Physics.Raycast(origin, aim, out var shot, range, ~0, QueryTriggerInteraction.Ignore))
            {
                end = shot.point;
                if (shot.collider.GetComponentInParent<PlayerController>() == game.player)
                {
                    game.ReportPlayerHitFrom(origin);
                    game.player.health.TakeDamage(damage);
                }
            }
            tracer.SetPosition(0, origin + aim * .6f);
            tracer.SetPosition(1, end);
            flashUntil = Time.time + .07f;
            GameAudio.Instance.EnemyShot();
        }
    }
}
