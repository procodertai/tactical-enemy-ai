"""Validate the game's ML CSV logs and write Parquet. Exit 1 (and write nothing) on any validation error."""
import argparse
import sys
from pathlib import Path

import numpy as np
import pandas as pd

CONTEXT_COLUMNS = (
    "session_id,round_id,seed,t_s,player_control,player_invulnerable,time_scale,difficulty,ai_mode,bot_skill,bot_goal,"
    "reaction_s,aim_error_deg,overshoot,turn_speed_deg,burst_shots,burst_pause_s,reload_below,cover_chance,peek_s,aggression,memory_s").split(",")
# Must match Assets/TacticalGame/Scripts/MLData/MLCsv.cs, same order.
ACTION_COLUMNS = CONTEXT_COLUMNS + (
    "guard_id,current_play,role,move_action,health01,ammo,magazine_size,reserve,is_reloading,sees_player,has_clear_shot,has_contact,"
    "contact_distance,contact_age_s,heard_noise,planned_movement,arrived,blocked,cover_required,covered_by_partner,in_shelter,can_move,"
    "own_signal,partner_signal,alive_teammates,teammates_seeing,prev_action,held_s,avail_move,avail_reload,avail_fire,utility_choice,"
    "forced,chosen_action,explored,propensity,commit_age_s,dmg_dealt_3s,dmg_taken_3s,died_3s,window_complete,label_swing").split(",")
STRATEGY_COLUMNS = CONTEXT_COLUMNS + (
    "segment_index,prev_play,avail_freestyle,avail_pin_and_flank,avail_bounding_advance,avail_covered_retreat,avail_split_search,avail_contain,"
    "knows_target,heard_noise,contact_age_s,alive_count,min_health,mean_health,total_ammo,count_seeing,count_clear_shot,count_can_cover,"
    "count_needs_cover,utility_choice,chosen_play,explored,propensity,duration_s,dmg_dealt,dmg_taken,deaths,end_reason,label_swing,"
    "label_swing_per_s").split(",")
# Must match MLCsv.TrialColumns: ActionColumns through commit_age_s minus avail_reload/avail_fire, then the trial columns.
_through_commit = ACTION_COLUMNS[:ACTION_COLUMNS.index("commit_age_s") + 1]
TRIAL_COLUMNS = [c for c in _through_commit if c not in ("avail_reload", "avail_fire")] + (
    "group_id,replicate,step_dt,stratum,sample_weight,avail_reload,avail_fire,avail_hold,avail_investigate,avail_takecover,"
    "avail_flank,avail_fallback,avail_support,bot_aware,group_valid,dmg_to_player,dmg_taken,died,window_complete,reward").split(",")
COLUMNS = {"actions": ACTION_COLUMNS, "strategy": STRATEGY_COLUMNS, "trials": TRIAL_COLUMNS}

ACTIONS = "Reload Fire Hold Investigate TakeCover Flank FallBack Support".split()
PLAYS = "Freestyle PinAndFlank BoundingAdvance CoveredRetreat SplitSearch Contain".split()
ROLES = "None Pinner Flanker Mover Overwatch Retreater Coverer Searcher Shelter Scout Support".split()
SIGNALS = "Idle Covering Moving CoverMe Reloading Arrived Blocked".split()
DIFFICULTY = ["Easy", "Medium", "Hard"]
ENUMS = {
    "player_control": ["bot", "manual", "scripted"], "ai_mode": ["UtilityAI", "Explore", "ML", "MLAction"],
    "bot_skill": ["Pro", "Amateur", "Casual"], "bot_goal": ["Objective", "Hunt"], "difficulty": DIFFICULTY,
    "current_play": PLAYS, "prev_play": PLAYS, "chosen_play": PLAYS, "role": ROLES,
    "move_action": ACTIONS, "prev_action": ACTIONS, "utility_choice": None, "chosen_action": ACTIONS,
    "own_signal": SIGNALS, "partner_signal": SIGNALS, "end_reason": ["play_change", "round_end", "log_off"],
}
UTILITY_CHOICE = {"actions": ACTIONS, "strategy": PLAYS, "trials": ACTIONS}

BINARY = set(
    "player_invulnerable is_reloading sees_player has_clear_shot has_contact heard_noise planned_movement arrived blocked "
    "cover_required covered_by_partner in_shelter can_move avail_move avail_reload avail_fire forced explored died_3s "
    "window_complete avail_freestyle avail_pin_and_flank avail_bounding_advance avail_covered_retreat avail_split_search "
    "avail_contain knows_target avail_hold avail_investigate avail_takecover avail_flank avail_fallback avail_support bot_aware group_valid died".split())
STRINGS = {"session_id", "round_id", "guard_id", "group_id", "stratum"}
CONTEXT_OPTIONAL = set(CONTEXT_COLUMNS[CONTEXT_COLUMNS.index("bot_skill"):]) | {"seed"}
OPTIONAL = {
    "actions": CONTEXT_OPTIONAL | {"contact_distance", "contact_age_s", "partner_signal", "prev_action", "commit_age_s"},
    "trials": CONTEXT_OPTIONAL | {"contact_distance", "contact_age_s", "partner_signal", "prev_action", "commit_age_s"},
    "strategy": CONTEXT_OPTIONAL | {"prev_play", "contact_age_s", "min_health", "mean_health", "label_swing_per_s"},
}
UNIT = {"health01", "min_health", "mean_health"}
NON_NEGATIVE = set(
    "ammo magazine_size reserve alive_teammates teammates_seeing dmg_dealt_3s dmg_taken_3s dmg_dealt dmg_taken deaths "
    "alive_count total_ammo count_seeing count_clear_shot count_can_cover count_needs_cover segment_index "
    "dmg_to_player sample_weight step_dt replicate".split())


def files(kind, logs_dir):
    # *.old-*.csv never matches; trials come only from trials-* sessions (determinism-/stepres- are gate runs with replicates)
    return sorted(p for p in Path(logs_dir).glob(f"{'trials-*' if kind == 'trials' else '*'}/{kind}.csv"))


def load(kind, logs_dir):
    parts = []
    for p in files(kind, logs_dir):
        df = pd.read_csv(p, dtype=str, keep_default_na=False)
        df["_file"] = str(p)
        parts.append(df)
    return pd.concat(parts, ignore_index=True) if parts else pd.DataFrame()


def validate(df, kind):
    cols = COLUMNS[kind]
    if df.empty:
        return [f"{kind}: no rows found"]
    errors = []
    for f, g in df.groupby("_file"):
        got = [c for c in g.columns if c != "_file"]
        if got != cols:
            errors.append(f"{f}: columns differ from contract (extra {sorted(set(got) - set(cols))}, missing {sorted(set(cols) - set(got))}, or wrong order)")
    if errors:
        return errors
    data = df[cols + ["_file"]]
    if kind == "trials":
        for f in sorted(set(data._file[~data.group_id.str.contains(":", regex=False)])):
            errors.append(f"{f}: group_id has no ':' (pre-fix session with integer group ids; re-collect or delete it)")
        steps = sorted(set(pd.to_numeric(data.step_dt, errors="coerce").dropna().round(6)))
        if len(steps) > 1:
            errors.append(f"trials mix step_dt values {steps}: collect or keep one step only (move the other sessions aside)")
        if errors:
            return errors
    label = lambda c, rows: f"{kind} column {c}, {rows}"

    def where(mask):
        return [f"{data._file[i]} row {i}" for i in data.index[mask]][:5]

    for c in cols:
        s = data[c]
        empty = s == ""
        if c not in OPTIONAL[kind]:
            for w in where(empty):
                errors.append(f"{w}: column {c} is empty")
        full = s[~empty]
        if c in BINARY:
            bad = ~empty & ~s.isin(["0", "1"])
        elif c in ENUMS:
            allowed = UTILITY_CHOICE[kind] if ENUMS[c] is None else ENUMS[c]
            bad = ~empty & ~s.isin(allowed)
        elif c in STRINGS:
            continue
        else:
            num = pd.to_numeric(s.where(~empty), errors="coerce")
            bad = ~empty & (num.isna() | np.isinf(num))
            if c in UNIT:
                bad |= num.notna() & ((num < 0) | (num > 1))
            elif c == "propensity":
                bad |= num.notna() & ((num <= 0) | (num > 1))
            elif c in NON_NEGATIVE:
                bad |= num.notna() & (num < 0)
        for w in where(bad):
            errors.append(f"{w}: column {c} has invalid value {data[c][int(w.rsplit(' ', 1)[1])]!r}")
    if not errors:
        n = lambda c: pd.to_numeric(data[c])
        if kind == "trials":
            for w in where((n("reward") - (n("dmg_to_player") - 0.5 * n("dmg_taken") - 50 * n("died"))).abs() > 1e-3):
                errors.append(f"{w}: reward != dmg_to_player - 0.5*dmg_taken - 50*died")
            for w in where(data[cols].duplicated(keep=False)):
                errors.append(f"{w}: duplicate row")
            return errors
        dealt, taken = ("dmg_dealt_3s", "dmg_taken_3s") if kind == "actions" else ("dmg_dealt", "dmg_taken")
        for w in where(n("label_swing") > n(dealt) - n(taken) + 1e-3):
            errors.append(f"{w}: label_swing exceeds dmg_dealt - dmg_taken")
        for w in where(data[cols].duplicated(keep=False)):
            errors.append(f"{w}: duplicate row")
    return errors


def to_typed(df, kind):
    cols = COLUMNS[kind]
    out = pd.DataFrame(index=df.index)
    for c in cols:
        s = df[c]
        if c in BINARY:
            out[c] = s.map({"": pd.NA, "0": False, "1": True}).astype("boolean")
        elif c == "difficulty":
            out[c] = pd.Categorical(s, categories=DIFFICULTY, ordered=True)
        elif c in ENUMS:
            # fixed enum categories, never inferred: encodings must not depend on which values occurred
            out[c] = pd.Categorical(s.replace("", pd.NA), categories=UTILITY_CHOICE[kind] if ENUMS[c] is None else ENUMS[c])
        elif c in STRINGS:
            out[c] = s.astype("string")
        else:
            out[c] = pd.to_numeric(s.replace("", pd.NA)).astype("float64")
    out["round_key"] = (df["session_id"] + ":" + df["round_id"]).astype("string")
    return out


def attach_rounds(strategy_df, rounds_csv):
    """Add round_outcome and round_duration_s from rounds.csv (join on session_id, round_id); raise if any strategy row has no round."""
    r = pd.read_csv(rounds_csv, dtype=str, keep_default_na=False)
    r = r[["session_id", "round_id", "outcome", "duration_s"]].rename(columns={"outcome": "round_outcome", "duration_s": "round_duration_s"})
    if r.duplicated(["session_id", "round_id"]).any():
        raise ValueError(f"{rounds_csv}: duplicate (session_id, round_id) keys")
    r["round_duration_s"] = pd.to_numeric(r.round_duration_s.replace("", pd.NA)).astype("float64")
    r["round_outcome"] = r.round_outcome.astype("string")
    bad = ~r.round_outcome.isin(["Won", "Lost", "Timeout"]) | ~np.isfinite(r.round_duration_s) | (r.round_duration_s <= 0)
    # only keys that strategy rows actually use matter
    used = set(zip(strategy_df.session_id, strategy_df.round_id))
    badkeys = [k for k in zip(r.session_id[bad], r.round_id[bad]) if k in used]
    if badkeys:
        raise ValueError(f"{rounds_csv}: invalid round_outcome (not Won/Lost/Timeout) or round_duration_s (not finite > 0) for (session_id, round_id): {badkeys[:20]}")
    # a session with no rows in rounds.csv at all is not a bot session: drop its strategy rows
    foreign = ~strategy_df.session_id.isin(set(r.session_id))
    if foreign.any():
        print(f"dropped {int(foreign.sum())} strategy rows from sessions absent in {rounds_csv}: {sorted(set(strategy_df.session_id[foreign]))}")
        strategy_df = strategy_df[~foreign]
    out = strategy_df.merge(r.astype({"session_id": "string", "round_id": "string"}), on=["session_id", "round_id"], how="left", validate="many_to_one")
    miss = out.round_outcome.isna()
    if miss.any():
        keys = sorted(set(zip(out.session_id[miss], out.round_id[miss])))
        raise ValueError(f"{int(miss.sum())} strategy rows have no round in {rounds_csv}; missing (session_id, round_id): {keys[:20]}")
    return out


def describe(df, kind):
    print(f"{kind}: {len(df)} rows, {df.round_key.nunique()} rounds, explored share {df.explored.mean():.3f}")
    for c in {"trials": ["reward"], "actions": ["label_swing"], "strategy": ["label_swing", "label_swing_per_s"]}[kind]:
        print(f"{c}:\n{df[c].describe().to_string()}")


def main(argv=None):
    ap = argparse.ArgumentParser()
    ap.add_argument("--logs", default="Artifacts/ml-logs")
    ap.add_argument("--out", default="Artifacts/ml-data")
    ap.add_argument("--rounds", default=None, help="rounds.csv (default <logs>/../bot-rounds/rounds.csv, i.e. Artifacts/bot-rounds/rounds.csv)")
    ap.add_argument("--no-rounds", action="store_true", help="skip the strategy/rounds join (strategy gets no round_outcome/round_duration_s)")
    args = ap.parse_args(argv)
    typed, errors = {}, []
    for kind in COLUMNS:
        if kind == "trials" and not files(kind, args.logs):
            continue  # optional kind
        raw = load(kind, args.logs)
        errs = validate(raw, kind)
        errors += errs
        if not errs:
            typed[kind] = to_typed(raw, kind)
    rounds = Path(args.rounds) if args.rounds else Path(args.logs).parent / "bot-rounds" / "rounds.csv"
    if "strategy" in typed and not args.no_rounds:
        try:
            typed["strategy"] = attach_rounds(typed["strategy"], rounds)  # raises OSError (FileNotFoundError) if rounds.csv is missing
        except (ValueError, OSError) as e:
            errors.append(str(e))
    if errors:
        print("Validation failed, nothing written:", file=sys.stderr)
        for e in errors[:50]:
            print("  " + e, file=sys.stderr)
        if len(errors) > 50:
            print(f"  ... and {len(errors) - 50} more", file=sys.stderr)
        return 1
    out = Path(args.out)
    out.mkdir(parents=True, exist_ok=True)
    for kind, df in typed.items():
        df.to_parquet(out / f"{kind}.parquet", index=False)
        describe(df, kind)
    return 0


if __name__ == "__main__":
    sys.exit(main())
