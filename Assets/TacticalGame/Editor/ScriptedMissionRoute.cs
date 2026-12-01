using System;
using System.Collections.Generic;
using UnityEngine;

namespace TacticalGame.Editor
{
    // The original objective course shared by both headless comparisons.
    sealed class ScriptedMissionRoute
    {
        readonly List<Waypoint> waypoints = new List<Waypoint>();
        readonly GameSession game;
        int waypoint;
        float lastProgressAt;
        Vector3 lastProgressPosition;

        struct Waypoint
        {
            public Vector3 Position, Aim;
            public WorldInteractable Interact;
        }

        public ScriptedMissionRoute(GameSession game, bool east)
        {
            this.game = game;
            lastProgressAt = Time.time;
            lastProgressPosition = game.player.transform.position;
            Vector3 start = game.player.transform.position;
            AddRoute(AStarPathfinder.Instance.FindPath(start, new Vector3(east ? 6f : -6f, 0f, -9f)));
            Vector3 from = waypoints[waypoints.Count - 1].Position;
            foreach (var target in new WorldInteractable[] { game.objectives[east ? 1 : 0], game.objectives[east ? 0 : 1], game.exitGate })
                from = AddApproach(from, target, game.player);
        }

        void AddRoute(List<Vector3> path)
        {
            if (path == null || path.Count == 0) throw new InvalidOperationException("The scripted route has an unreachable leg.");
            foreach (var point in path) waypoints.Add(new Waypoint { Position = point });
        }

        Vector3 AddApproach(Vector3 from, WorldInteractable target, PlayerController player)
        {
            List<Vector3> best = null;
            Vector3 aim = default;
            float cost = float.PositiveInfinity;
            foreach (var collider in target.GetComponentsInChildren<Collider>())
            {
                Vector3 center = collider.bounds.center;
                for (int i = 0; i < 16; i++)
                {
                    float angle = i * Mathf.PI / 8f;
                    Vector3 candidate = center + new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle)) * 1.8f;
                    var path = AStarPathfinder.Instance.FindPath(from, candidate);
                    if (path == null || path.Count == 0) continue;
                    Vector3 point = path[path.Count - 1];
                    Vector3 eyes = new Vector3(point.x, player.viewCamera.transform.position.y, point.z);
                    if (!CanReach(eyes, center, player, target, true)) continue;
                    float length = Vector3.Distance(from, path[0]);
                    for (int j = 1; j < path.Count; j++) length += Vector3.Distance(path[j - 1], path[j]);
                    if (length >= cost) continue;
                    best = path;
                    aim = center;
                    cost = length;
                }
            }
            if (best == null) throw new InvalidOperationException("No scripted interaction position for " + target.displayName);
            AddRoute(best);
            Vector3 end = best[best.Count - 1];
            waypoints.Add(new Waypoint { Position = end, Aim = aim, Interact = target });
            return end;
        }

        static bool CanReach(Vector3 eyes, Vector3 aim, PlayerController player, WorldInteractable target, bool ignoreGuards)
        {
            Vector3 direction = aim - eyes;
            float distance = player.interactionDistance;
            if (direction.sqrMagnitude > distance * distance) return false;
            var hits = Physics.RaycastAll(eyes, direction.normalized, distance, ~(1 << 2), QueryTriggerInteraction.Ignore);
            Array.Sort(hits, (a, b) => a.distance.CompareTo(b.distance));
            foreach (var hit in hits)
            {
                if (ignoreGuards && hit.collider.GetComponentInParent<TargetDummy>() != null) continue;
                return hit.collider.GetComponentInParent<WorldInteractable>() == target;
            }
            return false;
        }

        public bool Walk()
        {
            var player = game.player;
            var next = waypoints[waypoint];
            Vector3 offset = next.Position - player.transform.position;
            offset.y = 0f;
            if (offset.sqrMagnitude <= .07f * .07f)
            {
                if (next.Interact != null)
                {
                    player.viewCamera.transform.LookAt(next.Aim);
                    if (!CanReach(player.viewCamera.transform.position, next.Aim, player, next.Interact, false))
                    {
                        player.UpdateInteraction(null, false, false, 0f);
                        return Time.time - lastProgressAt <= 4f;
                    }
                    player.UpdateInteraction(next.Interact, true, true, Time.deltaTime);
                    if (next.Interact is ObjectiveTerminal terminal && !terminal.Completed)
                    {
                        lastProgressAt = Time.time;
                        return true;
                    }
                }
                waypoint++;
                lastProgressAt = Time.time;
                lastProgressPosition = player.transform.position;
                if (waypoint == waypoints.Count && game.State != RoundState.Won)
                    throw new InvalidOperationException("The scripted route reached the exit without finishing the round.");
                return true;
            }

            var step = Vector3.ClampMagnitude(offset, player.walkSpeed * Time.deltaTime);
            player.UpdateInteraction(null, false, false, 0f);
            player.transform.rotation = Quaternion.LookRotation(offset);
            player.viewCamera.transform.localRotation = Quaternion.identity;
            player.GetComponent<CharacterController>().Move(step + Vector3.down * (2f * Time.deltaTime));
            if ((player.transform.position - lastProgressPosition).sqrMagnitude >= .05f * .05f)
            {
                lastProgressAt = Time.time;
                lastProgressPosition = player.transform.position;
            }
            return Time.time - lastProgressAt <= 4f;
        }
    }
}
