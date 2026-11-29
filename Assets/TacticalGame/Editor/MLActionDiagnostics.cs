using System;
using System.Globalization;
using System.IO;
using System.Linq;
using UnityEngine;

namespace TacticalGame.Editor
{
    sealed class MLActionDiagnostics : IDisposable
    {
        readonly GameSession game;
        readonly SquadDemoDirector director;
        readonly MLPolicy policy;
        readonly Health[] health;
        readonly EnemyWeapon[] weapons;
        readonly StreamWriter decisions, scores, frames;
        readonly int startFrame;
        int lastFrame = -1;

        public MLActionDiagnostics(string output, int index, GameSession game, SquadDemoDirector director, MLPolicy policy,
            Health[] health, EnemyWeapon[] weapons)
        {
            this.game = game;
            this.director = director;
            this.policy = policy;
            this.health = health;
            this.weapons = weapons;
            startFrame = Time.frameCount;
            decisions = File.CreateText(Path.Combine(output, "decisions-" + index + ".csv"));
            scores = File.CreateText(Path.Combine(output, "options-" + index + ".csv"));
            frames = File.CreateText(Path.Combine(output, "execution-" + index + ".csv"));
            decisions.WriteLine("frame,decision,guard,reason,prior_action,prior_remaining_s,utility_choice,selected,legal_move,legal_reload,legal_fire,forced,play,role,held_s,guard_health01,guard_damage_before,guard_x,guard_z,player_x,player_z");
            scores.WriteLine("frame,decision,guard,option,prediction,encoded," + string.Join(",", MLCsv.ActionColumns));
            frames.WriteLine("frame,guard,action,utility_choice,decision_is_this_frame,forced,legal_move,legal_reload,legal_fire,guard_x,guard_z,role,play,sees_player,guard_health,ammo,reserve,reloading,guard_shots,guard_dealt,player_x,player_z,player_health,player_shots,squad_dealt,squad_taken,squad_deaths,reward,round_state,objectives");
            policy.DiagnosticOption = OnOption;
            policy.DiagnosticDecision = OnDecision;
        }

        void OnOption(UtilityEnemyController guard, EnemyAction option, float prediction, string[] raw, float[] encoded)
        {
            scores.WriteLine(Line(Time.frameCount - startFrame, policy.Decisions, guard.Id, option, prediction,
                string.Join("|", encoded.Select(x => Text(x)))) + "," + string.Join(",", raw.Select(Quote)));
        }

        void OnDecision(UtilityEnemyController guard, UtilityEnemyController.DemoDecision d, MLActionCommit previous,
            EnemyAction choice, float now, string reason)
        {
            var self = guard.transform.position;
            var player = game.player.transform.position;
            decisions.WriteLine(Line(Time.frameCount - startFrame, policy.Decisions, guard.Id, reason, previous.Action,
                previous.Action.HasValue ? (float?)(previous.Until - now) : null, d.UtilityChoice, choice,
                d.AvailMove ? (EnemyAction?)d.MoveAction : null, d.AvailReload, d.AvailFire, d.Forced,
                director.Tactician.CurrentPlay, d.Role, d.HeldSeconds, d.Health01, d.DamageDealtBefore,
                self.x, self.z, player.x, player.z));
        }

        public void Capture(int frame, float taken, int deaths)
        {
            if (lastFrame == frame) return;
            lastFrame = frame;
            var dealt = weapons.Sum(w => w.DamageDealt);
            var player = game.player;
            for (int i = 0; i < director.Guards.Count; i++)
            {
                var guard = director.Guards[i];
                var d = guard.LastDemoDecision;
                var self = guard.transform.position;
                var target = player.transform.position;
                bool acted = frame > 0 && d.Time == Time.time;
                frames.WriteLine(Line(frame, guard.Id, guard.CurrentAction, d.UtilityChoice, acted, d.Forced,
                    d.AvailMove ? (EnemyAction?)d.MoveAction : null, d.AvailReload, d.AvailFire, self.x, self.z, guard.Role,
                    director.Tactician.CurrentPlay, d.SeesPlayer, health[i].Current, weapons[i].Ammo, weapons[i].Reserve,
                    weapons[i].IsReloading, weapons[i].ShotsFired, weapons[i].DamageDealt, target.x, target.z,
                    player.health.Current, game.ShotsFired, dealt, taken, deaths, MLReward.Squad(dealt, taken, deaths),
                    game.State, game.Completed));
            }
        }

        static string Text(object value) => value is float f ? f.ToString("R", CultureInfo.InvariantCulture)
            : Convert.ToString(value, CultureInfo.InvariantCulture);
        static string Quote(string value) => "\"" + (value ?? "").Replace("\"", "\"\"") + "\"";
        static string Line(params object[] values) => string.Join(",", values.Select(v => Quote(Text(v))));

        public void Dispose()
        {
            if (policy != null)
            {
                policy.DiagnosticOption = null;
                policy.DiagnosticDecision = null;
            }
            decisions.Dispose();
            scores.Dispose();
            frames.Dispose();
        }
    }
}
