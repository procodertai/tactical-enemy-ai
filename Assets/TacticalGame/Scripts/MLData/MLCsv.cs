using System;
using System.Globalization;
using System.Linq;

namespace TacticalGame
{
    public static class MLCsv
    {
        public static readonly string[] ContextColumns = (
            "session_id,round_id,seed,t_s,player_control,player_invulnerable,time_scale,difficulty,ai_mode,bot_skill,bot_goal," +
            "reaction_s,aim_error_deg,overshoot,turn_speed_deg,burst_shots,burst_pause_s,reload_below,cover_chance,peek_s,aggression,memory_s").Split(',');

        public static readonly string[] ActionColumns = ContextColumns.Concat((
            "guard_id,current_play,role,move_action,health01,ammo,magazine_size,reserve,is_reloading,sees_player,has_clear_shot,has_contact," +
            "contact_distance,contact_age_s,heard_noise,planned_movement,arrived,blocked,cover_required,covered_by_partner,in_shelter,can_move," +
            "own_signal,partner_signal,alive_teammates,teammates_seeing,prev_action,held_s,avail_move,avail_reload,avail_fire,utility_choice," +
            "forced,chosen_action,explored,propensity,commit_age_s,dmg_dealt_3s,dmg_taken_3s,died_3s,window_complete,label_swing").Split(',')).ToArray();

        // Same feature columns as ActionColumns (through commit_age_s) so the in-game encoder is unchanged; avail_* follow EnemyAction order.
        public static readonly string[] TrialColumns = ActionColumns
            .TakeWhile((c, i) => i == 0 || ActionColumns[i - 1] != "commit_age_s")
            .Where(c => c != "avail_reload" && c != "avail_fire") // superseded by the full avail_* set below
            .Concat(("group_id,replicate,step_dt,stratum,sample_weight,avail_reload,avail_fire,avail_hold,avail_investigate,avail_takecover," +
                "avail_flank,avail_fallback,avail_support,bot_aware,group_valid,dmg_to_player,dmg_taken,died,window_complete,reward").Split(',')).ToArray();

        public static readonly string[] StrategyColumns = ContextColumns.Concat((
            "segment_index,prev_play,avail_freestyle,avail_pin_and_flank,avail_bounding_advance,avail_covered_retreat,avail_split_search,avail_contain," +
            "knows_target,heard_noise,contact_age_s,alive_count,min_health,mean_health,total_ammo,count_seeing,count_clear_shot,count_can_cover," +
            "count_needs_cover,utility_choice,chosen_play,explored,propensity,duration_s,dmg_dealt,dmg_taken,deaths,end_reason,label_swing," +
            "label_swing_per_s").Split(',')).ToArray();

        public static string Header(string[] columns) { return string.Join(",", columns); }

        public static string Row(string[] columns, string[] cells)
        {
            if (cells.Length != columns.Length) throw new ArgumentException("Expected " + columns.Length + " cells, got " + cells.Length);
            foreach (var c in cells)
                if (c.IndexOfAny(new[] { ',', '\n', '\r' }) >= 0) throw new ArgumentException("Cell contains a separator: " + c);
            return string.Join(",", cells);
        }

        public static string F(float? v) { return v == null || float.IsNaN(v.Value) ? "" : v.Value.ToString("0.######", CultureInfo.InvariantCulture); }
        public static string F(float v) { return F((float?)v); }
        public static string B(bool v) { return v ? "1" : "0"; }
        public static string B(bool? v) { return v == null ? "" : B(v.Value); }
        public static string I(int v) { return v.ToString(CultureInfo.InvariantCulture); }
        public static string S(string v) { return v ?? ""; }
    }
}
