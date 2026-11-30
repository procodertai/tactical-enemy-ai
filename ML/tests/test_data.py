import sys
from pathlib import Path

import pandas as pd
import pytest

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import convert_logs as cl  # noqa: E402
from mlsearch import data  # noqa: E402
from test_convert_logs import row  # noqa: E402

NEVER = ("session_id round_id round_key seed t_s guard_id segment_index player_control player_invulnerable time_scale "
         "ai_mode utility_choice explored propensity commit_age_s forced window_complete duration_s end_reason deaths "
         "died_3s bot_skill bot_goal reaction_s aim_error_deg overshoot turn_speed_deg burst_shots burst_pause_s "
         "reload_below cover_chance peek_s aggression memory_s").split()


def typed(kind, rows):
    cols = cl.COLUMNS[kind]
    df = cl.to_typed(pd.DataFrame([row(kind, cols, **r) for r in rows]), kind)
    if kind == "strategy":  # what convert --rounds adds, plus the computed target
        df = df.assign(round_outcome="Timeout", round_duration_s=100.0)
        df["target_v2"] = data.strategy_target(df)
    return df


def many(kind, n=30, **over):
    return typed(kind, [{"round_id": str(i % 10), "session_id": f"s{i % 3}", **over} for i in range(n)])


def test_filter_drops_non_bot_forced_incomplete(tmp_path):
    rows = [{}, {"player_control": "manual"}, {"ai_mode": "UtilityAI"}, {"forced": "1"}, {"window_complete": "0"}]
    typed("actions", rows).to_parquet(tmp_path / "actions.parquet")
    assert len(data.load("actions", tmp_path)) == 1
    srows = [{}, {"player_control": "manual"}, {"ai_mode": "UtilityAI"}, {"duration_s": "0"}, {"label_swing_per_s": ""}]
    typed("strategy", srows).to_parquet(tmp_path / "strategy.parquet")
    assert len(data.load("strategy", tmp_path)) == 1


def test_encoding_fixed_width_with_missing_category():
    df = typed("actions", [{"chosen_action": "Fire"}, {"chosen_action": "Hold", "role": "Pinner"}])
    X, y, p, g, spec = data.encode(df, "actions")
    assert "chosen_action=CoveredRetreat" not in X and "chosen_action=Flank" in X
    assert [f"chosen_action={a}" for a in cl.ACTIONS] == [c for c in X if c.startswith("chosen_action=")]
    assert X["chosen_action=Fire"].tolist() == [1, 0] and X["role=Pinner"].tolist() == [0, 1]
    assert X["role=Support"].sum() == 0
    assert list(X.columns) == [f["name"] for f in spec["features"]] and spec["options"] == cl.ACTIONS
    assert X.shape[1] == data.encode(df.iloc[:1], "actions")[0].shape[1]
    assert y.tolist() == [5, 5] and spec["target"] == "label_swing"
    assert X["difficulty"].tolist() == [1, 1] and X["sees_player"].dtype.kind in "iu"


def test_never_features_absent():
    for kind in ("actions", "strategy"):
        X = data.encode(many(kind, 4), kind)[0]
        assert not [c for c in X if c.split("=")[0].removesuffix("_missing") in NEVER or c.startswith(("dmg_", "label_"))]
        assert "bot_skill=Pro" not in X
    X = data.encode(many("actions", 4), "actions", with_bot_skill=True)[0]
    assert X["bot_skill=Pro"].tolist() == [1] * 4 and "bot_skill=Casual" in X


def test_missing_indicator_for_empty_numeric():
    df = typed("actions", [{"contact_distance": "", "partner_signal": ""}, {"contact_distance": "3", "partner_signal": "Idle"}])
    X = data.encode(df, "actions")[0]
    assert X["contact_distance_missing"].tolist() == [1, 0] and pd.isna(X["contact_distance"][0])
    assert X["partner_signal_missing"].tolist() == [1, 0] and X["partner_signal=Idle"].tolist() == [0, 1]
    assert "commit_age_s_missing" not in X
    S = data.encode(typed("strategy", [{"min_health": ""}]), "strategy")[0]
    assert S["min_health_missing"].tolist() == [1] and S["prev_play_missing"].tolist() == [1]


def test_no_round_in_two_splits():
    g = pd.Series([f"s:{i % 25}" for i in range(100)])
    sp = data.split(g)
    test = set(sp["test_rounds"])
    assert len(test) == 5 and len(sp["folds"]) == 5
    rest = g[~g.isin(test)].reset_index(drop=True)
    seen = set()
    for tr, va in sp["folds"]:
        assert not set(rest[tr]) & set(rest[va])
        assert not set(rest[va]) & seen
        seen |= set(rest[va])
    assert seen == set(rest) and not seen & test
    assert data.split(g) == sp


def test_minimum_data_refused_without_allow_small(tmp_path):
    import prepare
    many("actions").to_parquet(tmp_path / "actions.parquet")
    args = ["--kind", "actions", "--data", str(tmp_path), "--out", str(tmp_path / "out")]
    with pytest.raises(SystemExit):
        prepare.main(args)
    assert prepare.main(args + ["--allow-small"]) == 0
    assert (tmp_path / "out/actions/X_train.parquet").exists() and (tmp_path / "out/actions/SMOKE").exists()


def test_spec_is_self_contained_and_out_of_enum_raises():
    df = typed("actions", [{"contact_distance": ""}])
    spec = data.encode(df, "actions")[4]
    f = {x["name"]: x for x in spec["features"]}
    assert f["difficulty"]["categories"] == ["Easy", "Medium", "Hard"]
    assert f["contact_distance"]["empty"] == "NaN" and f["contact_distance"]["missing_indicator"] == "contact_distance_missing"
    assert f["sees_player"]["true"] == 1 and f["role=Pinner"]["source"] == "role" and f["role=Pinner"]["category"] == "Pinner"
    assert "nan_policy" in spec
    bad = df.copy()
    bad["role"] = pd.Categorical(["Bogus"])
    with pytest.raises(ValueError, match="role.*Bogus"):
        data.encode(bad, "actions")
    bad = df.copy()
    bad["current_play"] = pd.Categorical([None], categories=cl.PLAYS)
    with pytest.raises(ValueError, match="current_play"):
        data.encode(bad, "actions")
