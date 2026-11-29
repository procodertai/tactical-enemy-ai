"""Training-row filters, fixed-width encoding and shared splits for the ML search."""
import sys
from pathlib import Path

import pandas as pd
from sklearn.model_selection import GroupKFold, GroupShuffleSplit

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from convert_logs import ACTIONS, DIFFICULTY, PLAYS, ROLES, SIGNALS  # noqa: E402

SEED = 20261128
BOT_SKILL = ["Pro", "Amateur", "Casual"]
TARGET = {"actions": "label_swing", "strategy": "target_v2", "trials": "reward"}
GROUP = {"actions": "round_key", "strategy": "round_key", "trials": "group_id"}
OPTION = {"actions": ("chosen_action", ACTIONS), "strategy": ("chosen_play", PLAYS), "trials": ("chosen_action", ACTIONS)}
# Constant or fixed by the warmup in trials but varying in play: kept out of the action model in training and in the game.
EXCLUDE_ACTION_FEATURES = {"prev_action", "held_s", "commit_age_s", "explored", "propensity",
                          "contact_age_s", "heard_noise"}
# MLReward.Outcome mirrored: +100 when the bot lost (guards won), -100 when it won.
OUTCOME_BONUS = {"Lost": 100.0, "Won": -100.0, "Timeout": 0.0}
# Feature columns in encoded order: (name, type, categories). The order is the contract with the C# exporter.
_AVAIL = "avail_freestyle avail_pin_and_flank avail_bounding_advance avail_covered_retreat avail_split_search avail_contain".split()
FEATURES = {
    "actions": [
        ("difficulty", "ordinal", DIFFICULTY), ("current_play", "nominal", PLAYS), ("role", "nominal", ROLES),
        ("move_action", "nominal", ACTIONS), ("health01", "numeric", None), ("ammo", "numeric", None),
        ("magazine_size", "numeric", None), ("reserve", "numeric", None)]
        + [(c, "binary", None) for c in "is_reloading sees_player has_clear_shot has_contact".split()]
        + [("contact_distance", "numeric", None), ("contact_age_s", "numeric", None)]
        + [(c, "binary", None) for c in "heard_noise planned_movement arrived blocked cover_required covered_by_partner in_shelter can_move".split()]
        + [("own_signal", "nominal", SIGNALS), ("partner_signal", "nominal", SIGNALS),
           ("alive_teammates", "numeric", None), ("teammates_seeing", "numeric", None),
           ("prev_action", "nominal", ACTIONS), ("held_s", "numeric", None)]
        + [(c, "binary", None) for c in "avail_move avail_reload avail_fire".split()],
    "strategy": [("difficulty", "ordinal", DIFFICULTY), ("prev_play", "nominal", PLAYS)]
        + [(c, "binary", None) for c in _AVAIL + ["knows_target", "heard_noise"]]
        + [(c, "numeric", None) for c in "contact_age_s alive_count min_health mean_health total_ammo count_seeing "
           "count_clear_shot count_can_cover count_needs_cover".split()],
}
MAY_BE_EMPTY = {
    "actions": {"contact_distance", "contact_age_s", "partner_signal", "prev_action"},
    "strategy": {"contact_age_s", "min_health", "mean_health", "prev_play"},
}


def strategy_target(df):
    """target_v2: guard-side reward per second of the segment plus the round outcome bonus per second of the round."""
    miss = [c for c in ("round_outcome", "round_duration_s") if c not in df.columns]
    if miss:
        raise ValueError(f"strategy data lacks {miss}: re-run convert_logs.py with --rounds <rounds.csv>")
    bonus = df.round_outcome.astype(object).map(OUTCOME_BONUS)
    if bonus.isna().any():
        raise ValueError("strategy round_outcome has values other than Won/Lost/Timeout")
    return ((df.dmg_dealt - 0.5 * df.dmg_taken - 50 * df.deaths) / df.duration_s + bonus / df.round_duration_s).astype(float)


def group_centre(df):
    """One row per (group_id, option): replicate-mean reward, then minus the group's mean over its options (state is shared in a group)."""
    opt, agg = "chosen_action", {"reward": "mean", "sample_weight": "mean"}
    first = df.drop_duplicates(["group_id", opt]).drop(columns=list(agg)).set_index(["group_id", opt])
    out = first.join(df.groupby(["group_id", opt], observed=True).agg(agg)).reset_index()
    out["reward_centred"] = out.reward - out.groupby("group_id").reward.transform("mean")
    return out


def load(kind, data_dir, target_mode="raw"):
    df = pd.read_parquet(Path(data_dir) / f"{kind}.parquet")
    foreign = {"trials": {"label_swing", "dmg_dealt_3s"}, "actions": {"group_id", "reward"}}.get(kind, set()) & set(df.columns)
    if foreign:
        raise ValueError(f"{kind}.parquet mixes schemas: it has {sorted(foreign)} from the other action kind")
    if kind == "trials":
        steps = sorted(df.step_dt.dropna().round(6).unique())
        if len(steps) > 1:
            raise ValueError(f"trials.parquet mixes step_dt values {steps}: re-convert from a single step only")
        n0 = len(df)
        df = df[df.group_valid.fillna(False).astype(bool)]
        n1 = len(df)
        df = df[~df.forced.fillna(False).astype(bool)]  # the ML policy never overrides a forced action
        dropped = {"invalid_group_rows": n0 - n1, "forced_rows": n1 - len(df), "single_option_groups": 0}
        if target_mode == "group":  # one option gives no contrast
            few = df.groupby("group_id").chosen_action.nunique() < 2
            dropped["single_option_groups"] = int(few.sum())
            df = df[~df.group_id.isin(few[few].index)]
        df = df.reset_index(drop=True)
        df = group_centre(df) if target_mode == "group" else df
        df.attrs["dropped"] = dropped
        return df
    keep = (df.player_control == "bot") & (df.ai_mode == "Explore")
    if kind == "actions":
        keep &= (df.forced == False) & (df.window_complete == True)  # noqa: E712 (nullable boolean)
    else:
        keep &= (df.duration_s > 0) & df.label_swing_per_s.notna()
    df = df[keep.fillna(False).astype(bool)].reset_index(drop=True)
    if kind == "strategy":
        df["target_v2"] = strategy_target(df)
    return df


def _check(s, cats, name, may_be_empty):
    bad = s[~s.isin(cats) & (may_be_empty is False or s.notna())]
    if len(bad):
        raise ValueError(f"column {name}: value {bad.iloc[0]!r} is not one of {list(cats)}" if bad.notna().iloc[0]
                         else f"column {name}: unexpected empty value")


def _onehot(s, cats, name, may_be_empty, out):
    for c in cats:
        out[f"{name}={c}"] = (s == c).astype(int)
    if may_be_empty:
        out[f"{name}_missing"] = s.isna().astype(int)


def encode(df, kind, with_bot_skill=False, target=None):
    """kind trials reuses the actions features; its spec says kind=actions, source=trials. p = propensity (1/sample_weight for trials)."""
    out, spec = {}, []
    source, kind = kind, ("actions" if kind == "trials" else kind)
    target = target or TARGET[source]
    option, options = OPTION[kind]
    feats = [f for f in FEATURES[kind] if kind == "strategy" or f[0] not in EXCLUDE_ACTION_FEATURES]
    cols = feats + ([("bot_skill", "nominal", BOT_SKILL)] if with_bot_skill else []) + [(option, "nominal", options)]
    for name, typ, cats in cols:
        s, empty = df[name], name in MAY_BE_EMPTY[kind]
        if typ in ("nominal", "ordinal"):
            _check(s.astype(object), cats, name, empty)
        if typ == "nominal":
            _onehot(s.astype(object), cats, name, empty, out)
            spec += [{"name": f"{name}={c}", "source": name, "type": "onehot", "category": c} for c in cats]
            if empty:
                spec.append({"name": f"{name}_missing", "source": name, "type": "missing", "value": "1 if source empty else 0"})
        else:
            if typ == "ordinal":
                out[name] = s.astype(object).map({c: i for i, c in enumerate(cats)}).astype(float)
            elif typ == "binary":
                out[name] = s.astype(float).astype(int)
            else:
                out[name] = s.astype("float64")
            entry = {"name": name, "source": name, "type": typ}
            if typ == "ordinal":
                entry["categories"] = list(cats)  # index in this list is the encoded value
            elif typ == "binary":
                entry["true"] = 1
            else:
                entry["empty"] = "NaN"
                if empty:
                    entry["missing_indicator"] = f"{name}_missing"
            spec.append(entry)
            if empty:
                out[f"{name}_missing"] = s.isna().astype(int)
                spec.append({"name": f"{name}_missing", "source": name, "type": "missing", "value": "1 if source empty else 0"})
    X = pd.DataFrame(out, index=df.index)
    feature_spec = {"kind": kind, "source": source, "target": target, "features": spec, "option_column": option, "options": list(options),
                    "nan_policy": "empty numeric -> NaN in the value column plus 1 in <col>_missing; empty nominal -> all-zero one-hot plus 1 in <col>_missing"}
    p = 1 / df.sample_weight.astype(float) if source == "trials" else df.propensity.astype(float)
    return X, df[target].astype(float), p, df[GROUP[source]].astype(str), feature_spec


def split(groups, seed=SEED):
    """20% of rounds held out; 5 GroupKFold folds over the rest (indices into the non-test rows, in order)."""
    groups = groups.reset_index(drop=True)
    _, test_idx = next(GroupShuffleSplit(n_splits=1, test_size=0.2, random_state=seed).split(groups, groups=groups))
    test_rounds = sorted(groups.iloc[test_idx].unique())
    rest = groups[~groups.isin(test_rounds)].reset_index(drop=True)
    folds = [[tr.tolist(), va.tolist()] for tr, va in GroupKFold(n_splits=5).split(rest, groups=rest)]
    return {"test_rounds": test_rounds, "folds": folds}
