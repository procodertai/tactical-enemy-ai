using System.Collections.Generic;
using UnityEngine;

namespace TacticalGame
{
    // Cell builders shared by the logger (training rows) and MLPolicy (model input); same order and format as MLCsv columns.
    // Outcome cells (the trailing label columns) are left for the logger to fill.
    public static class MLRows
    {
        public static readonly int ActionChosen = System.Array.IndexOf(MLCsv.ActionColumns, "chosen_action");
        public static readonly int StrategyChosen = System.Array.IndexOf(MLCsv.StrategyColumns, "chosen_play");

        public static void Teammates(IReadOnlyList<UtilityEnemyController> guards, UtilityEnemyController self, out int alive, out int seeing)
        {
            alive = 0; seeing = 0;
            foreach (var o in guards)
                if (o != self && o.Alive) { alive++; if (o.LastDemoDecision.SeesPlayer) seeing++; }
        }

        public static void ActionCells(string[] cells, string[] context, UtilityEnemyController u, UtilityEnemyController.DemoDecision d,
            SquadPlay currentPlay, bool heard, float contactTime, int alive, int seeing, string prevAction,
            string chosen, bool explored, float propensity, float? commitAge)
        {
            var contact = d.Contact;
            System.Array.Copy(context, cells, MLCsv.ContextColumns.Length);
            int c = MLCsv.ContextColumns.Length;
            cells[c++] = u.Id;
            cells[c++] = currentPlay.ToString();
            cells[c++] = d.Role.ToString();
            cells[c++] = d.MoveAction.ToString();
            cells[c++] = MLCsv.F(d.Health01);
            cells[c++] = MLCsv.I(d.Ammo);
            cells[c++] = MLCsv.I(u.DemoCapacity);
            cells[c++] = MLCsv.I(d.Reserve);
            cells[c++] = MLCsv.B(d.IsReloading);
            cells[c++] = MLCsv.B(d.SeesPlayer);
            cells[c++] = MLCsv.B(d.HasClearShot);
            cells[c++] = MLCsv.B(contact.HasValue);
            cells[c++] = contact.HasValue ? MLCsv.F(UtilityEnemyController.FlatDistance(u.transform.position, contact.Value)) : "";
            cells[c++] = contact.HasValue ? MLCsv.F(Time.time - contactTime) : "";
            cells[c++] = MLCsv.B(heard);
            cells[c++] = MLCsv.B(d.PlannedMovement);
            cells[c++] = MLCsv.B(d.Arrived);
            cells[c++] = MLCsv.B(d.Blocked);
            cells[c++] = MLCsv.B(d.CoverRequired);
            cells[c++] = MLCsv.B(d.Covered);
            cells[c++] = MLCsv.B(d.InShelter);
            cells[c++] = MLCsv.B(d.CanMove);
            cells[c++] = d.OwnSignal.ToString();
            cells[c++] = d.PartnerSignal.HasValue ? d.PartnerSignal.Value.ToString() : "";
            cells[c++] = MLCsv.I(alive);
            cells[c++] = MLCsv.I(seeing);
            cells[c++] = MLCsv.S(prevAction);
            cells[c++] = MLCsv.F(d.HeldSeconds);
            cells[c++] = MLCsv.B(d.AvailMove);
            cells[c++] = MLCsv.B(d.AvailReload);
            cells[c++] = MLCsv.B(d.AvailFire);
            cells[c++] = d.UtilityChoice.ToString();
            cells[c++] = MLCsv.B(d.Forced);
            cells[c++] = chosen;
            cells[c++] = MLCsv.B(explored);
            cells[c++] = MLCsv.F(propensity);
            cells[c++] = MLCsv.F(commitAge);
        }

        static bool Avail(PlayScore[] scores, SquadPlay play)
        {
            bool a = false;
            if (scores != null) foreach (var s in scores) if (s.Play == play) a = s.Available;
            return a;
        }

        // prevPlay is "" for an initial segment; snap.Members may be null (no first Think yet).
        public static void StrategyCells(string[] cells, string[] context, SquadTactician t, SquadSnapshot snap, PlayScore[] scores,
            int segmentIndex, string prevPlay, SquadPlay chosenPlay, bool explored, float propensity)
        {
            int alive = 0, ammo = 0, seeing = 0, clear = 0, canCover = 0, needs = 0;
            float min = float.MaxValue, sum = 0f;
            if (snap.Members != null)
                foreach (var m in snap.Members)
                {
                    if (!m.Alive) continue;
                    alive++; ammo += m.Ammo; sum += m.Health; if (m.Health < min) min = m.Health;
                    if (m.SeesPlayer) seeing++;
                    if (m.HasClearShot) clear++;
                    if (m.CanCover) canCover++;
                    if (m.NeedsCover) needs++;
                }
            System.Array.Copy(context, cells, MLCsv.ContextColumns.Length);
            int c = MLCsv.ContextColumns.Length;
            cells[c++] = MLCsv.I(segmentIndex);
            cells[c++] = prevPlay;
            cells[c++] = MLCsv.B(Avail(scores, SquadPlay.Freestyle));
            cells[c++] = MLCsv.B(Avail(scores, SquadPlay.PinAndFlank));
            cells[c++] = MLCsv.B(Avail(scores, SquadPlay.BoundingAdvance));
            cells[c++] = MLCsv.B(Avail(scores, SquadPlay.CoveredRetreat));
            cells[c++] = MLCsv.B(Avail(scores, SquadPlay.SplitSearch));
            cells[c++] = MLCsv.B(Avail(scores, SquadPlay.Contain));
            cells[c++] = MLCsv.B(t.KnowsTarget);
            cells[c++] = MLCsv.B(t.HeardContact);
            cells[c++] = t.KnowsTarget ? MLCsv.F(Time.time - t.ContactTime) : "";
            cells[c++] = MLCsv.I(alive);
            cells[c++] = alive > 0 ? MLCsv.F(min) : "";
            cells[c++] = alive > 0 ? MLCsv.F(sum / alive) : "";
            cells[c++] = MLCsv.I(ammo);
            cells[c++] = MLCsv.I(seeing);
            cells[c++] = MLCsv.I(clear);
            cells[c++] = MLCsv.I(canCover);
            cells[c++] = MLCsv.I(needs);
            cells[c++] = t.UtilityPlay.ToString();
            cells[c++] = chosenPlay.ToString();
            cells[c++] = MLCsv.B(explored);
            cells[c++] = MLCsv.F(propensity);
        }
    }
}
