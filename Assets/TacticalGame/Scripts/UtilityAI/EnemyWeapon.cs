using UnityEngine;

namespace TacticalGame
{
    [RequireComponent(typeof(Health))]
    public sealed class EnemyWeapon : MonoBehaviour
    {
        // Gameplay values come from CombatBalance in Awake; demos and checks may change them afterwards.
        [Min(1)] public int magazineSize = CombatBalance.MagazineSize;
        [Min(0)] public int startingReserve = CombatBalance.StartingReserve;
        [Min(.1f)] public float reloadSeconds = CombatBalance.ReloadSeconds;
        public float range = CombatBalance.Range, damage = CombatBalance.Damage,
            warningSeconds = CombatBalance.GuardReactionSeconds, shotInterval = CombatBalance.ShotInterval;
        [Min(0)] public float spreadDegrees = CombatBalance.GuardSpreadDegrees;
        public Light warningLight;
        public LineRenderer tracer;
        public int Ammo { get; private set; }
        public int Reserve { get; private set; }
        public int ShotsFired { get; private set; }
        public bool IsReloading { get; private set; }
        public bool Active => GameSession.Instance != null && GameSession.Instance.CanControl && health.IsAlive;
#if UNITY_EDITOR
        public event System.Action TrainingPlayerDamaged;
#endif
        Health health;
        float reloadLeft, shotLeft, warningLeft, flashLeft;
        bool aiming;

        void Awake()
        {
            health = GetComponent<Health>();
            health.maximum = CombatBalance.MaxHealth; health.ResetHealth();
            magazineSize = CombatBalance.MagazineSize; startingReserve = CombatBalance.StartingReserve;
            reloadSeconds = CombatBalance.ReloadSeconds; range = CombatBalance.Range; damage = CombatBalance.Damage;
            warningSeconds = CombatBalance.GuardReactionSeconds; shotInterval = CombatBalance.ShotInterval;
            spreadDegrees = CombatBalance.GuardSpreadDegrees;
            Ammo = magazineSize; Reserve = startingReserve;
            StopAiming();
        }

        // Driven by the controller so pause freezes combat timers.
        public void Tick(float dt)
        {
            if (!Active) { HideEffects(); return; }
            shotLeft = Mathf.Max(0f, shotLeft - dt);
            flashLeft = Mathf.Max(0f, flashLeft - dt);
            if (tracer != null) tracer.enabled = flashLeft > 0f;
            if (!IsReloading) return;
            reloadLeft -= dt;
            if (reloadLeft > 0f) return;
            int loaded = Mathf.Min(magazineSize - Ammo, Reserve);
            Ammo += loaded; Reserve -= loaded; IsReloading = false;
        }

        public bool TryReload()
        {
            if (!Active || IsReloading || Ammo >= magazineSize || Reserve <= 0) return false;
            StopAiming(); IsReloading = true; reloadLeft = reloadSeconds;
            return true;
        }

        public bool TryFire(Vector3 point, float dt)
        {
            if (!Active || IsReloading || Ammo <= 0) return false;
            // Never shoot through a wall, even if an observation is stale.
            if (!TryGetShot(point, out _))
            { StopAiming(); return false; }
            if (!aiming) { aiming = true; warningLeft = warningSeconds; }
            if (warningLight != null) { warningLight.enabled = true; warningLight.intensity = 1.3f + Mathf.Sin(Time.time * 14f) * .6f; }
            warningLeft -= dt;
            if (warningLeft > 0f || shotLeft > 0f) return false;
            Ammo--; ShotsFired++; shotLeft = shotInterval;
            Vector3 origin = transform.position + Vector3.up * 1.45f;
            // Like the player's shot, the bullet only damages what the (spread) ray actually hits first.
            Vector3 direction = CombatBalance.Scatter(point - origin, spreadDegrees);
            Vector3 end = origin + direction * range;
            var game = GameSession.Instance;
            if (Physics.Raycast(origin, direction, out var hit, range, ~0, QueryTriggerInteraction.Ignore))
            {
                end = hit.point;
                if (hit.collider.GetComponentInParent<PlayerController>() == game.player)
                {
                    game.ReportPlayerHitFrom(origin);
#if UNITY_EDITOR
                    float previousHealth = game.player.health.Current;
#endif
                    game.player.health.TakeDamage(damage);
#if UNITY_EDITOR
                    if (game.player.health.Current < previousHealth) TrainingPlayerDamaged?.Invoke();
#endif
                }
            }
            if (tracer != null)
            {
                tracer.SetPosition(0, origin + direction * .6f);
                tracer.SetPosition(1, end);
                tracer.enabled = true;
            }
            flashLeft = .07f;
            if (GameAudio.Instance != null) GameAudio.Instance.EnemyShot();
            return true;
        }

        public bool HasClearShot(Vector3 point) => TryGetShot(point, out _);

        bool TryGetShot(Vector3 point, out RaycastHit hit)
        {
            Vector3 origin = transform.position + Vector3.up * 1.45f;
            Vector3 direction = point - origin;
            hit = default;
            var game = GameSession.Instance;
            return game != null && direction.sqrMagnitude <= range * range &&
                Physics.Raycast(origin, direction.normalized, out hit, range, ~0, QueryTriggerInteraction.Ignore) &&
                hit.collider.GetComponentInParent<PlayerController>() == game.player;
        }

        public void StopAiming() { aiming = false; if (warningLight != null) warningLight.enabled = false; }
        public void HideEffects() { if (warningLight != null) warningLight.enabled = false; if (tracer != null) tracer.enabled = false; }
        void OnDisable() { StopAiming(); HideEffects(); }
    }
}
