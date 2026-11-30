import sys
from pathlib import Path

import pandas as pd
import pytest

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import convert_logs as cl  # noqa: E402

CTX = {"session_id": "s1", "round_id": "1", "seed": "7", "t_s": "1.5", "player_control": "bot",
       "player_invulnerable": "0", "time_scale": "1", "difficulty": "Medium", "ai_mode": "Explore",
       "bot_skill": "Pro", "bot_goal": "Hunt"}
ACTION = {"guard_id": "g1", "current_play": "Freestyle", "role": "None", "move_action": "Hold", "health01": "0.5",
          "ammo": "5", "magazine_size": "10", "reserve": "20", "is_reloading": "0", "sees_player": "1",
          "has_clear_shot": "1", "has_contact": "0", "heard_noise": "0", "planned_movement": "0", "arrived": "0",
          "blocked": "0", "cover_required": "0", "covered_by_partner": "0", "in_shelter": "0", "can_move": "1",
          "own_signal": "Idle", "alive_teammates": "2", "teammates_seeing": "1", "held_s": "0.4", "avail_move": "1",
          "avail_reload": "0", "avail_fire": "1", "utility_choice": "Fire", "forced": "0", "chosen_action": "Fire",
          "explored": "0", "propensity": "0.9", "dmg_dealt_3s": "10", "dmg_taken_3s": "5", "died_3s": "0",
          "window_complete": "1", "label_swing": "5"}
STRAT = {"segment_index": "0", "avail_freestyle": "1", "avail_pin_and_flank": "1", "avail_bounding_advance": "0",
         "avail_covered_retreat": "0", "avail_split_search": "0", "avail_contain": "1", "knows_target": "1",
         "heard_noise": "0", "alive_count": "3", "total_ammo": "30", "count_seeing": "1", "count_clear_shot": "1",
         "count_can_cover": "2", "count_needs_cover": "0", "utility_choice": "Freestyle", "chosen_play": "Contain",
         "explored": "1", "propensity": "0.1", "duration_s": "4", "dmg_dealt": "10", "dmg_taken": "5", "deaths": "0",
         "end_reason": "play_change", "label_swing": "5", "label_swing_per_s": "1.25"}


def row(kind, cols, **over):
    d = {c: "" for c in cols}
    d.update(CTX)
    d.update(ACTION if kind == "actions" else STRAT)
    d.update(over)
    return d


def write(root, session, kind, rows, name=None):
    cols = cl.ACTION_COLUMNS if kind == "actions" else cl.STRATEGY_COLUMNS
    p = root / session
    p.mkdir(parents=True, exist_ok=True)
    lines = [",".join(cols)] + [",".join(r[c] for c in cols) for r in rows]
    (p / (name or kind + ".csv")).write_text("\n".join(lines) + "\n")


def make_logs(root, **over):
    for s in ("s1", "s2"):
        write(root, s, "actions", [row("actions", cl.ACTION_COLUMNS, session_id=s, **over),
                                   row("actions", cl.ACTION_COLUMNS, session_id=s, t_s="1.7", **over)])
        write(root, s, "strategy", [row("strategy", cl.STRATEGY_COLUMNS, session_id=s, min_health="0.4",
                                        mean_health="0.6", **{k: v for k, v in over.items() if k in STRAT or k in CTX})])


def run(tmp_path):
    out = tmp_path / "out"
    rc = cl.main(["--logs", str(tmp_path / "logs"), "--out", str(out), "--no-rounds"])
    return rc, out


def test_valid_roundtrip(tmp_path):
    make_logs(tmp_path / "logs")
    rc, out = run(tmp_path)
    assert rc == 0
    a = pd.read_parquet(out / "actions.parquet")
    s = pd.read_parquet(out / "strategy.parquet")
    assert len(a) == 4 and len(s) == 2
    assert set(a.round_key) == {"s1:1", "s2:1"}
    assert str(a.sees_player.dtype) == "boolean"
    assert str(a.chosen_action.dtype) == "category"
    assert list(a.difficulty.cat.categories) == ["Easy", "Medium", "Hard"] and a.difficulty.cat.ordered
    assert a.health01.dtype == "float64" and pd.isna(a.contact_distance).all()
    assert str(s.avail_contain.dtype) == "boolean"


@pytest.mark.parametrize("col,val", [
    ("propensity", "0"), ("health01", "1.2"), ("sees_player", "2"), ("session_id", ""),
    ("chosen_action", "Dance"), ("dmg_taken_3s", "-1"), ("label_swing", "99"), ("forced", ""),
    ("held_s", "inf"), ("held_s", "-inf"), ("t_s", "Infinity"), ("t_s", "nan"),
])
def test_invalid_values_rejected(tmp_path, col, val):
    logs = tmp_path / "logs"
    make_logs(logs)
    write(logs, "s3", "actions", [row("actions", cl.ACTION_COLUMNS, **{"session_id": "s3", col: val})])
    rc, out = run(tmp_path)
    assert rc == 1 and not out.exists()


def test_unknown_column_rejected(tmp_path):
    logs = tmp_path / "logs"
    make_logs(logs)
    p = logs / "s1" / "actions.csv"
    p.write_text(p.read_text().replace("label_swing", "label_swingg", 1))
    rc, out = run(tmp_path)
    assert rc == 1 and not out.exists()


def test_duplicate_rows_rejected(tmp_path):
    logs = tmp_path / "logs"
    r = row("actions", cl.ACTION_COLUMNS)
    write(logs, "s1", "actions", [r, r])
    write(logs, "s1", "strategy", [row("strategy", cl.STRATEGY_COLUMNS)])
    rc, out = run(tmp_path)
    assert rc == 1 and not out.exists()


def test_old_files_ignored(tmp_path):
    logs = tmp_path / "logs"
    make_logs(logs)
    (logs / "s1" / "actions.old-1.csv").write_text("garbage\n")
    rc, out = run(tmp_path)
    assert rc == 0


def test_log_off_end_reason_converts(tmp_path):
    logs = tmp_path / "logs"
    make_logs(logs)
    write(logs, "s3", "strategy", [row("strategy", cl.STRATEGY_COLUMNS, session_id="s3", end_reason="log_off")])
    rc, out = run(tmp_path)
    assert rc == 0
    assert "log_off" in set(pd.read_parquet(out / "strategy.parquet").end_reason)


def test_ml_action_mode_converts(tmp_path):
    make_logs(tmp_path / "logs", ai_mode="MLAction")
    rc, out = run(tmp_path)
    assert rc == 0
    for kind in ("actions", "strategy"):
        assert set(pd.read_parquet(out / f"{kind}.parquet").ai_mode) == {"MLAction"}


def test_categories_are_fixed_enum_lists(tmp_path):
    make_logs(tmp_path / "logs")  # only one value per enum occurs in the data
    rc, out = run(tmp_path)
    assert rc == 0
    a = pd.read_parquet(out / "actions.parquet")
    s = pd.read_parquet(out / "strategy.parquet")
    assert list(a.chosen_action.cat.categories) == cl.ACTIONS
    assert list(a.utility_choice.cat.categories) == cl.ACTIONS
    assert list(s.utility_choice.cat.categories) == cl.PLAYS
    assert list(a.role.cat.categories) == cl.ROLES and list(a.own_signal.cat.categories) == cl.SIGNALS
    assert list(s.end_reason.cat.categories) == ["play_change", "round_end", "log_off"]
    assert list(a.player_control.cat.categories) == ["bot", "manual", "scripted"]
