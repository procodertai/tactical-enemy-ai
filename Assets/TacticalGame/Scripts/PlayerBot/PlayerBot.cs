using System.Collections.Generic;
using UnityEngine;

namespace TacticalGame
{
    // Plays through the real player controls (ApplyControls, BotLook, Rifle.TryFire); sees guards only through BotVision.
    [RequireComponent(typeof(PlayerController))]
    public sealed class PlayerBot : MonoBehaviour
    {
        const int Mask = ~(1 << 2);
        public BotProfile Profile;
        public BotGoal Goal;
        public BotIntent Intent { get; private set; }
        public bool Configured { get; private set; }
#if UNITY_EDITOR
        public System.Func<BotSenses, BotIntent?> TrainingPolicy { get; set; }
        public bool CommitTrainingEngagement { get; set; }
        public event System.Action<TargetDummy> TrainingShot;
        TargetDummy committedTarget;
        float engagementUntil;
#endif

        PlayerController player;
        BotVision vision;
        System.Random rng = new System.Random(1);
        readonly List<TargetDummy> guards = new List<TargetDummy>();
        readonly List<Vector3> covers = new List<Vector3>();
        readonly List<Vector3> path = new List<Vector3>();
        readonly Dictionary<WorldInteractable, float> blockedUntil = new Dictionary<WorldInteractable, float>();
        AimState aim;
        TargetDummy aimTarget;
        WorldInteractable interactTarget;
        Vector3? cover, huntPoint, exposed, detour, pathGoal;
        float clock, decideLeft, coverSearchLeft, repathLeft, burstPauseLeft, peekUntil, detourUntil, stuckTimer, lastDamagedClock = -99f, nextPeekAt, closeTimer, progressTime;
        const float PeekDwell = 3f; // seconds in cover between peeks
        bool closeNudged;
        double coverRoll;
        int pathIndex, burstFired, failures;
        bool peeking;
        Vector3 stuckAnchor;
        TargetDummy lastSeen;
        int noPath;

        public void Configure(BotProfile p, BotGoal g, int seed)
        {
            Profile = p; Goal = g; Configured = true;
            rng = new System.Random(seed);
            coverRoll = rng.NextDouble();
            ResetState();
        }

        void Awake() { player = GetComponent<PlayerController>(); }

        void OnEnable()
        {
            if (!Configured) Configure(BotProfiles.Mean(BotSkill.Pro), BotGoal.Objective, 1);
            ResetState();
            if (guards.Count == 0 && GameSession.Instance != null) guards.AddRange(GameSession.Instance.targets);
            if (covers.Count == 0)
                foreach (var m in FindObjectsByType<TacticalMarker>())
                    if (m.Kind == MarkerKind.Cover) covers.Add(m.Position);
            player.BotDriven = true;
            player.health.Damaged += OnDamaged;
        }

        void OnDamaged(float amount) { lastDamagedClock = clock; }

        void OnDisable() { if (player != null) { player.BotDriven = false; player.health.Damaged -= OnDamaged; } }

        void ResetState()
        {
#if UNITY_EDITOR
            committedTarget = null;
            engagementUntil = 0f;
#endif
            lastDamagedClock = -99f; nextPeekAt = closeTimer = progressTime = 0f; closeNudged = false;
            vision = new BotVision(player != null ? player : GetComponent<PlayerController>());
            blockedUntil.Clear();
            path.Clear(); aimTarget = null; cover = huntPoint = exposed = detour = pathGoal = null;
            peeking = false; failures = 0; stuckTimer = 0f; repathLeft = decideLeft = 0f;
            burstFired = 0; burstPauseLeft = 0f; Intent = BotIntent.Advance; lastSeen = null; noPath = 0;
        }

        void Update()
        {
            var game = GameSession.Instance;
            float dt = Mathf.Min(Time.deltaTime, 0.1f);
            if (game == null || !game.CanControl || dt <= 0f) return;
            clock += dt;
            vision.Tick(guards, clock, Profile.MemorySeconds);
            var seen = vision.Visible;
            if (seen != null && lastSeen == null) coverRoll = rng.NextDouble();
            lastSeen = seen;
            if (seen != null) exposed = player.transform.position;

            decideLeft -= dt;
            if (decideLeft <= 0f)
            {
#if UNITY_EDITOR
                decideLeft = TrainingPolicy != null ? .2f : .1f;
#else
                decideLeft = .1f;
#endif
                Decide();
            }

            var rifle = player.rifle;
            if (Intent == BotIntent.Reload) rifle.TryReload();
            var goal = PickGoal(game);
            Move(goal, dt);
            Look(dt);
            Fire(rifle, dt);
        }

        void Decide()
        {
            var rifle = player.rifle;
            var pos = player.transform.position;
            coverSearchLeft -= decideLeft;
            if (!vision.LastKnown.HasValue) cover = null;
            else if (coverSearchLeft <= 0f &&
                !(cover.HasValue && Blocked(vision.LastKnown.Value, cover.Value + Vector3.up * 1.5f)))
            {
                coverSearchLeft = 0.5f;
                cover = FindCover(vision.LastKnown.Value, pos);
            }
            bool inCover = Intent == BotIntent.TakeCover && cover.HasValue && Flat(cover.Value - pos).magnitude < 1f;
            var s = new BotSenses
            {
                SeesGuard = vision.Visible != null, HasMemory = vision.LastKnown.HasValue, IsReloading = rifle.IsReloading,
                CoverAvailable = cover.HasValue, InCover = inCover,
                UnderFire = clock - lastDamagedClock < 1f,
                MemoryAge = clock - vision.LastSeenAt, Health01 = player.health.Current / player.health.maximum,
                Ammo = rifle.Ammo, Magazine = rifle.magazineSize, Reserve = rifle.Reserve, Goal = Goal,
            };
            var next = BotBrain.Decide(s, Profile, coverRoll);
#if UNITY_EDITOR
            s.EngagementCommitted = CommitTrainingEngagement && Intent == BotIntent.Engage &&
                clock < engagementUntil && s.SeesGuard && vision.Visible == committedTarget && s.Ammo > 0 && !s.IsReloading;
            next = TrainingPolicy?.Invoke(s) ?? next;
            if (s.EngagementCommitted) next = BotIntent.Engage;
            if (CommitTrainingEngagement && next == BotIntent.Engage &&
                (Intent != BotIntent.Engage || vision.Visible != committedTarget))
            {
                committedTarget = vision.Visible;
                engagementUntil = clock + Mathf.Clamp(Profile.ReactionSeconds + .55f, .7f, 1.15f);
            }
#endif
            if (next != Intent) { peeking = false; if (next != BotIntent.Engage) aimTarget = null; }
            Intent = next;
            if (Intent == BotIntent.TakeCover && inCover && rifle.Ammo > 0 && exposed.HasValue && Flat(exposed.Value - cover.Value).magnitude > 1f)
            {
                if (!peeking && vision.Visible == null && clock - vision.LastSeenAt > 1f && clock >= nextPeekAt) { peeking = true; peekUntil = clock + Profile.PeekSeconds; }
                else if (peeking && clock >= peekUntil) { peeking = false; nextPeekAt = clock + PeekDwell; }
            }
        }

        // Nearest cover markers first, then random walkable points, up to 8 candidates; the first blocked from the threat wins.
        Vector3? FindCover(Vector3 threat, Vector3 pos)
        {
            var sorted = new List<Vector3>(covers);
            sorted.Sort((a, b) => (a - pos).sqrMagnitude.CompareTo((b - pos).sqrMagnitude));
            var grid = AStarPathfinder.Instance != null ? AStarPathfinder.Instance.grid : null;
            for (int i = 0; i < 8; i++)
            {
                Vector3 c;
                if (i < sorted.Count) c = sorted[i];
                else if (grid == null || !grid.TryRandomWalkable(pos, 3f, 12f, out c)) continue;
                if (Blocked(threat, c)) return c;
            }
            return null;
        }

        static bool Blocked(Vector3 from, Vector3 coverPoint)
        {
            return Physics.Linecast(from, coverPoint + Vector3.up * 1.5f, Mask, QueryTriggerInteraction.Ignore);
        }

        Vector3? PickGoal(GameSession game)
        {
            interactTarget = null;
            var pos = player.transform.position;
            switch (Intent)
            {
                case BotIntent.Search: if (vision.LastKnown.HasValue) return vision.LastKnown; break;
                case BotIntent.TakeCover:
                    if (cover.HasValue) return peeking && exposed.HasValue ? exposed : cover;
                    break;
                case BotIntent.Engage: return null;
            }
            if (Goal == BotGoal.Objective)
            {
                WorldInteractable best = null;
                float bestSqr = float.MaxValue;
                foreach (var t in game.objectives)
                {
                    if (t.Completed || IsBlocked(t)) continue;
                    float sqr = (t.transform.position - pos).sqrMagnitude;
                    if (sqr < bestSqr) { best = t; bestSqr = sqr; }
                }
                if (best == null && game.ExitUnlocked && game.exitGate != null && !IsBlocked(game.exitGate)) best = game.exitGate;
                if (best != null) { interactTarget = best; return best.transform.position; }
            }
            if (!huntPoint.HasValue || Flat(huntPoint.Value - pos).magnitude < 1.5f) huntPoint = RandomPoint(pos, 3f, 15f);
            return huntPoint;
        }

        static Vector3? RandomPoint(Vector3 center, float min, float max)
        {
            var grid = AStarPathfinder.Instance != null ? AStarPathfinder.Instance.grid : null;
            if (grid != null && grid.TryRandomWalkable(center, min, max, out var p)) return p;
            return null;
        }

        static Vector3 Flat(Vector3 v) { v.y = 0f; return v; }

        void Move(Vector3? goal, float dt)
        {
            Vector2 move = Vector2.zero;
            bool close = false;
            var pos = player.transform.position;
            bool sprint = Intent == BotIntent.Advance && vision.Visible == null && Profile.Aggression > 0.5f;
            if (detour.HasValue && (clock > detourUntil || Flat(detour.Value - pos).magnitude < 1f)) detour = null;
            var target = detour ?? goal;
            if (!target.HasValue) path.Clear();
            else
            {
                repathLeft -= dt;
                if (repathLeft <= 0f || !pathGoal.HasValue || Flat(pathGoal.Value - target.Value).magnitude > 1f) Repath(target.Value);
                while (pathIndex < path.Count && Flat(path[pathIndex] - pos).magnitude < 0.6f) pathIndex++;
                close = interactTarget != null && Flat(target.Value - pos).magnitude < 2f;
                if (pathIndex < path.Count && !close)
                {
                    var local = transform.InverseTransformDirection(Flat(path[pathIndex] - pos).normalized);
                    move = new Vector2(local.x, local.z);
                }
            }
            player.ApplyControls(move, Vector2.zero, sprint && move != Vector2.zero, false, false, dt,
                desiredInteraction: interactTarget);
            TrackStuck(move != Vector2.zero, dt, goal);
            // Standing next to the target without it in focus is also stuck: nudge once, then give the target up.
            if (close && player.Focus != interactTarget)
            {
                closeTimer += dt;
                if (closeTimer >= 3f)
                {
                    closeTimer = 0f;
                    if (!closeNudged && goal.HasValue) { closeNudged = true; Detour(goal.Value); }
                    else { closeNudged = false; ChangeTarget(); }
                }
            }
            else { closeTimer = 0f; if (!close) closeNudged = false; }
        }

        void Repath(Vector3 target)
        {
            repathLeft = 1f; pathGoal = target; pathIndex = 0;
            var found = AStarPathfinder.Instance != null ? AStarPathfinder.Instance.FindPath(player.transform.position, target) : null;
            path.Clear();
            if (found != null && found.Count > 0) { noPath = 0; path.AddRange(found); return; }
            if (Flat(target - player.transform.position).magnitude < 2f) return; // already there
            if (++noPath >= 3) { noPath = 0; ChangeTarget(); } else Detour(target);
        }

        void Detour(Vector3 target)
        {
            var p = RandomPoint(target, 1f, 4f);
            if (p.HasValue) { detour = p; detourUntil = clock + 4f; repathLeft = 0f; }
        }

        void ChangeTarget()
        {
            failures = 0; noPath = 0; detour = null; huntPoint = null; pathGoal = null; repathLeft = 0f;
            if (interactTarget != null) blockedUntil[interactTarget] = clock + 6f;
        }

        bool IsBlocked(WorldInteractable target) =>
            blockedUntil.TryGetValue(target, out float retryAt) && clock < retryAt;

        void TrackStuck(bool moving, float dt, Vector3? goal)
        {
            var pos = player.transform.position;
            if (!moving || (pos - stuckAnchor).magnitude > 0.3f)
            {
                if (moving && (progressTime += dt) > 5f) failures = 0; // only consecutive stucks count
                stuckAnchor = pos; stuckTimer = 0f; return;
            }
            stuckTimer += dt;
            if (stuckTimer < 3f) return;
            stuckTimer = 0f; progressTime = 0f;
            failures++;
            if (failures >= 3) ChangeTarget();
            else if (goal.HasValue) Detour(goal.Value);
        }

        void Look(float dt)
        {
            float yaw = transform.eulerAngles.y, pitch = player.Pitch;
            Vector3 eye = player.viewCamera.transform.position;
            if (Intent == BotIntent.Engage && vision.Visible != null)
            {
                var g = vision.Visible;
                var cur = new Vector2(yaw, pitch);
                var tgt = Angles(eye, g.chest.bounds.center);
                if (aimTarget != g) { aimTarget = g; aim = BotAim.Acquire(cur, tgt, Profile, rng); }
                var d = BotAim.Step(ref aim, cur, tgt, Profile, dt);
                player.BotLook(d.x, d.y);
                player.rifle.BotAiming = (g.chest.bounds.center - eye).magnitude > 8f;
                return;
            }
            player.rifle.BotAiming = false;
            Vector2 want;
            if (interactTarget != null && (interactTarget.transform.position - eye).magnitude < 4f)
            {
                var col = interactTarget.GetComponentInChildren<Collider>();
                want = Angles(eye, col != null ? col.bounds.center : interactTarget.transform.position);
            }
            else if (pathIndex < path.Count) { want = Angles(eye, path[pathIndex]); want.y = 0f; }
            else return;
            float max = Profile.TurnSpeedDegrees * dt;
            player.BotLook(Mathf.Clamp(Mathf.DeltaAngle(yaw, want.x), -max, max), Mathf.Clamp(want.y - pitch, -max, max));
        }

        // x = yaw degrees, y = pitch degrees (positive looks down, matching PlayerController).
        static Vector2 Angles(Vector3 from, Vector3 to)
        {
            var d = to - from;
            return new Vector2(Mathf.Atan2(d.x, d.z) * Mathf.Rad2Deg, -Mathf.Atan2(d.y, Flat(d).magnitude) * Mathf.Rad2Deg);
        }

        void Fire(Rifle rifle, float dt)
        {
            if (Intent != BotIntent.Engage || vision.Visible == null) { burstFired = 0; return; }
            if (burstPauseLeft > 0f) { burstPauseLeft -= dt; return; }
            var cur = new Vector2(transform.eulerAngles.y, player.Pitch);
            var tgt = Angles(player.viewCamera.transform.position, vision.Visible.chest.bounds.center);
            if (aimTarget != vision.Visible || !BotAim.OnTarget(cur, tgt, aim, Mathf.Max(1f, 1.5f * Profile.AimErrorDegrees))) return;
            if (!rifle.TryFire()) return;
#if UNITY_EDITOR
            TrainingShot?.Invoke(aimTarget);
#endif
            if (++burstFired >= Profile.BurstShots)
            {
                burstFired = 0;
                burstPauseLeft = Profile.BurstPause;
#if UNITY_EDITOR
                engagementUntil = clock;
#endif
            }
        }
    }
}
