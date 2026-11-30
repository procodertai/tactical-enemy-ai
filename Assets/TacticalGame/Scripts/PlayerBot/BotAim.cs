using System;
using UnityEngine;

namespace TacticalGame
{
    public struct AimState
    {
        public float ReactLeft;
        public Vector2 Offset;    // per-engagement miss, degrees (x yaw, y pitch)
        public Vector2 Overshoot; // extra travel past the target until first reached
        public bool Settled;
    }

    // Pure human-like aim: reaction delay, capped turn speed with a slow final 5 degrees, overshoot then correction.
    public static class BotAim
    {
        const float Arrive = 0.5f, SlowZone = 5f;

        public static AimState Acquire(Vector2 current, Vector2 target, BotProfile p, System.Random rng)
        {
            return new AimState
            {
                ReactLeft = p.ReactionSeconds,
                Offset = new Vector2(Gauss(rng) * p.AimErrorDegrees, Gauss(rng) * p.AimErrorDegrees),
                Overshoot = Delta(current, target) * p.Overshoot,
            };
        }

        public static Vector2 Step(ref AimState s, Vector2 current, Vector2 target, BotProfile p, float dt)
        {
            if (dt <= 0f) return Vector2.zero;
            if (s.ReactLeft > 0f)
            {
                s.ReactLeft = s.ReactLeft - dt < 1e-5f ? 0f : s.ReactLeft - dt;
                return Vector2.zero;
            }
            var move = Vector2.zero;
            float budget = p.TurnSpeedDegrees * dt;
            // Up to two legs per step (overshoot point, then the real aim point) so frame size barely changes settle time.
            for (int leg = 0; leg < 2 && budget > 1e-6f; leg++)
            {
                var toGoal = Delta(current + move, target + s.Offset + s.Overshoot);
                float dist = toGoal.magnitude;
                float step = Mathf.Min(dist, budget, p.TurnSpeedDegrees * Mathf.Min(1f, dist / SlowZone) * dt);
                if (dist > 1e-6f) move += toGoal * (step / dist);
                budget -= step;
                if (dist - step >= Arrive) break;
                if (s.Overshoot == Vector2.zero) { s.Settled = true; break; }
                s.Overshoot = Vector2.zero;
            }
            return move;
        }

        public static bool OnTarget(Vector2 current, Vector2 target, AimState s, float toleranceDegrees)
        {
            return Delta(current, target + s.Offset).magnitude <= toleranceDegrees;
        }

        // Shortest signed yaw (wraps through +-180), plain pitch.
        static Vector2 Delta(Vector2 from, Vector2 to)
        {
            return new Vector2(Mathf.DeltaAngle(from.x, to.x), to.y - from.y);
        }

        static float Gauss(System.Random rng)
        {
            double u1 = 1.0 - rng.NextDouble(), u2 = rng.NextDouble();
            return (float)(Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Cos(2.0 * Math.PI * u2));
        }
    }
}
