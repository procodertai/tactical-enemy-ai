using System;
using UnityEngine;

namespace TacticalGame.Editor
{
    sealed class PlayerCombatTrial
    {
        const float ResponseSeconds = 2.5f;
        const float BonusPerGuard = .12f;
        const float BonusPerEpisode = .30f;

        sealed class Encounter
        {
            public TargetDummy Guard;
            public float ResponseUntil = -1f;
            public float Rewarded;
            public bool Responded;
        }

        readonly Encounter[] encounters;
        readonly Health playerHealth;
        public int Opportunities { get; private set; }
        public int Responses { get; private set; }
        public int Hits { get; private set; }
        public float Bonus { get; private set; }

        public PlayerCombatTrial(GameSession game, PlayerBot bot)
        {
            playerHealth = game.player.health;
            encounters = new Encounter[game.targets.Length];
            for (int i = 0; i < encounters.Length; i++)
            {
                var encounter = new Encounter { Guard = game.targets[i] };
                encounters[i] = encounter;
                var weapon = encounter.Guard.GetComponent<EnemyWeapon>();
                if (weapon == null) throw new InvalidOperationException("Missing Utility guard weapon.");
                weapon.TrainingPlayerDamaged += () => OnPlayerDamaged(encounter);
            }
            bot.TrainingShot += OnShot;
            game.player.rifle.TrainingHit += OnHit;
        }

        void OnPlayerDamaged(Encounter encounter)
        {
            // Group repeated hits from one attacker into one response window.
            if (!playerHealth.IsAlive || Time.time <= encounter.ResponseUntil) return;
            Opportunities++;
            encounter.ResponseUntil = Time.time + ResponseSeconds;
            encounter.Responded = false;
        }

        void OnShot(TargetDummy aimedGuard)
        {
            foreach (var encounter in encounters)
            {
                if (encounter.Guard != aimedGuard || Time.time > encounter.ResponseUntil || encounter.Responded) continue;
                encounter.Responded = true;
                Responses++;
                return;
            }
        }

        void OnHit(Health target, float damage)
        {
            foreach (var encounter in encounters)
            {
                if (encounter.Guard.health != target || Time.time > encounter.ResponseUntil) continue;
                Hits++;
                float bonus = Mathf.Max(0f, Mathf.Min(.30f * damage / target.maximum,
                    BonusPerGuard - encounter.Rewarded, BonusPerEpisode - Bonus));
                encounter.Rewarded += bonus;
                Bonus += bonus;
                return;
            }
        }

        public static string ContestObjective(GameSession game, int seed)
        {
            int targetIndex = seed / 2 % (game.objectives.Length + 1);
            Transform objective = targetIndex < game.objectives.Length ? game.objectives[targetIndex].transform : game.exitGate.transform;
            var path = AStarPathfinder.Instance.FindPath(game.player.transform.position, objective.position);
            var guard = game.targets[seed / 2 % game.targets.Length];
            if (path != null)
            {
                // Use a walkable cell on the authored approach and leave regular squad movement enabled.
                for (int i = path.Count - 1; i >= 1; i--)
                {
                    var point = path[i];
                    var position = new Vector3(point.x, guard.Position.y, point.z);
                    float distance = Vector3.ProjectOnPlane(position - objective.position, Vector3.up).magnitude;
                    if (distance < 3f || distance > 6f || (position - game.player.transform.position).sqrMagnitude < 16f) continue;
                    bool occupied = false;
                    foreach (var other in game.targets)
                        if (other != guard && (other.Position - position).sqrMagnitude < 2.25f) occupied = true;
                    if (occupied) continue;

                    var facing = Vector3.ProjectOnPlane(path[i - 1] - point, Vector3.up);
                    guard.GetComponent<PathMover>().Stop();
                    guard.transform.position = position;
                    guard.body.rotation = Quaternion.LookRotation(facing);
                    Physics.SyncTransforms();
                    return targetIndex == game.objectives.Length ? "pressure_exit" : "pressure_terminal_" + (targetIndex + 1);
                }
            }
            throw new InvalidOperationException("No clear approach cell to contest " + objective.name);
        }
    }
}
