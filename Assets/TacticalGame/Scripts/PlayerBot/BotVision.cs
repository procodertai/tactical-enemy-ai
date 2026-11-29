using System.Collections.Generic;
using UnityEngine;

namespace TacticalGame
{
    // The bot's only knowledge of guards: what a human could see (camera frustum + clear linecast) or the shooter position after being hit.
    public sealed class BotVision
    {
        const int Mask = ~(1 << 2);
        readonly PlayerController player;
        readonly Plane[] planes = new Plane[6];
        float seenHitTime = -99f;

        public BotVision(PlayerController player) { this.player = player; }

        public TargetDummy Visible { get; private set; }
        public Vector3? LastKnown { get; private set; }
        public float LastSeenAt { get; private set; }

        // Trial setup only: the bot starts t0 already knowing where the guard is.
        public void Seed(Vector3 point, float now) { LastKnown = point; LastSeenAt = now; }

        public void Tick(IReadOnlyList<TargetDummy> guards, float now, float memorySeconds)
        {
            var cam = player.viewCamera;
            GeometryUtility.CalculateFrustumPlanes(cam, planes);
            Vector3 eye = cam.transform.position;
            TargetDummy best = null;
            float bestSqr = float.MaxValue;
            for (int i = 0; i < guards.Count; i++)
            {
                var g = guards[i];
                if (g == null || !g.IsAlive || g.chest == null) continue;
                var bounds = g.chest.bounds;
                if (!GeometryUtility.TestPlanesAABB(planes, bounds)) continue;
                float sqr = (bounds.center - eye).sqrMagnitude;
                if (sqr >= bestSqr) continue;
                if (Physics.Linecast(eye, bounds.center, out var hit, Mask, QueryTriggerInteraction.Ignore) && hit.collider.GetComponentInParent<TargetDummy>() == g)
                { best = g; bestSqr = sqr; }
            }
            Visible = best;
            if (best != null) { LastKnown = best.chest.bounds.center; LastSeenAt = now; }
            var game = GameSession.Instance;
            if (game != null && game.LastHitTime != seenHitTime)
            {
                seenHitTime = game.LastHitTime;
                if (best == null) { LastKnown = game.LastHitFrom; LastSeenAt = now; }
            }
            if (LastKnown.HasValue && best == null && now - LastSeenAt > memorySeconds) LastKnown = null;
        }
    }
}
