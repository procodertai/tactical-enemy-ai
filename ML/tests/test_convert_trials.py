import sys
from pathlib import Path

import pandas as pd
import pytest

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import convert_logs as cl  # noqa: E402
from test_convert_logs import ACTION, CTX, make_logs, row, write  # noqa: E402

TRIAL = {**ACTION, "group_id": "trials-a-1:0", "replicate": "0", "step_dt": "0.02", "stratum": "base", "sample_weight": "1.5",
         "avail_hold": "1", "avail_investigate": "0", "avail_takecover": "0", "avail_flank": "0", "avail_fallback": "0",
         "avail_support": "0", "bot_aware": "1", "group_valid": "1", "dmg_to_player": "10", "dmg_taken": "4", "died": "0", "window_complete": "1",
         "reward": "8"}
for k in ("dmg_dealt_3s", "dmg_taken_3s", "died_3s", "label_swing"):
    TRIAL.pop(k)


def trial(**over):
    d = {c: "" for c in cl.TRIAL_COLUMNS}
    d.update(CTX)
    d.update(TRIAL)
    d.update(over)
    return d


def put(logs, session, rows):
    p = logs / session
    p.mkdir(parents=True, exist_ok=True)
    (p / "trials.csv").write_text("\n".join([",".join(cl.TRIAL_COLUMNS)] + [",".join(r[c] for c in cl.TRIAL_COLUMNS) for r in rows]) + "\n")


def run(tmp_path, *extra):
    if not (tmp_path / "logs" / "s1").exists():
        make_logs(tmp_path / "logs")  # converter needs actions + strategy too
    out = tmp_path / "out"
    if "--rounds" not in extra:
        extra = (*extra, "--no-rounds")
    return cl.main(["--logs", str(tmp_path / "logs"), "--out", str(out), *extra]), out


def test_trials_roundtrip(tmp_path):
    put(tmp_path / "logs", "trials-a-1", [trial(session_id="trials-a-1"), trial(session_id="trials-a-1", t_s="2"),
                                        trial(session_id="trials-a-1", group_id="trials-a-1:1", stratum="takecover")])
    rc, out = run(tmp_path)
    assert rc == 0
    t = pd.read_parquet(out / "trials.parquet")
    assert len(t) == 3 and t.group_id.nunique() == 2
    assert str(t.group_valid.dtype) == "boolean" and t.reward.dtype == "float64" and str(t.chosen_action.dtype) == "category"


def test_trials_reward_check(tmp_path):
    put(tmp_path / "logs", "trials-a-1", [trial(session_id="trials-a-1", reward="9")])
    rc, out = run(tmp_path)
    assert rc == 1 and not out.exists()


def test_trials_incomplete_window_kept(tmp_path):
    put(tmp_path / "logs", "trials-a-1", [trial(session_id="trials-a-1", window_complete="0", died="1", reward="-42")])
    rc, out = run(tmp_path)
    assert rc == 0
    assert (~pd.read_parquet(out / "trials.parquet").window_complete).all()


def test_trials_integer_group_id_rejected_names_file(tmp_path, capsys):
    put(tmp_path / "logs", "trials-a-1", [trial(session_id="trials-a-1", group_id="0")])
    rc, out = run(tmp_path)
    assert rc == 1 and "trials-a-1" in capsys.readouterr().err


def test_gate_sessions_skipped(tmp_path):
    put(tmp_path / "logs", "determinism-x-1", [trial(group_id="0")])
    put(tmp_path / "logs", "trials-a-1", [trial(session_id="trials-a-1")])
    rc, out = run(tmp_path)
    assert rc == 0 and len(pd.read_parquet(out / "trials.parquet")) == 1


def rounds(tmp_path, keys):
    p = tmp_path / "rounds.csv"
    p.write_text("session_id,round_id,outcome,duration_s\n" + "".join(f"{s},{r},Won,12.5\n" for s, r in keys))
    return p


def strat(tmp_path, *rids):
    make_logs(tmp_path / "logs")
    write(tmp_path / "logs", "s1", "strategy", [row("strategy", cl.STRATEGY_COLUMNS, session_id="s1", round_id=r) for r in rids])


def test_strategy_join_outcome(tmp_path):
    strat(tmp_path, "1", "2")
    rc, out = run(tmp_path, "--rounds", str(rounds(tmp_path, [("s1", "1"), ("s1", "2"), ("s2", "1"), ("other", "9")])))
    assert rc == 0
    s = pd.read_parquet(out / "strategy.parquet")
    assert set(s.round_outcome) == {"Won"} and (s.round_duration_s == 12.5).all() and len(s) == 3


def test_strategy_join_missing_raises(tmp_path):
    strat(tmp_path, "1", "2")
    r = rounds(tmp_path, [("s1", "1"), ("s2", "1")])
    with pytest.raises(ValueError, match="s1.*2"):
        cl.attach_rounds(cl.to_typed(cl.load("strategy", tmp_path / "logs"), "strategy"), r)
    rc, out = run(tmp_path, "--rounds", str(r))
    assert rc == 1 and not out.exists()


def test_missing_rounds_file_errors(tmp_path, capsys):
    make_logs(tmp_path / "logs")
    out = tmp_path / "out"
    assert cl.main(["--logs", str(tmp_path / "logs"), "--out", str(out)]) == 1
    assert "rounds.csv" in capsys.readouterr().err and not out.exists()


def test_no_rounds_skips_join(tmp_path):
    rc, out = run(tmp_path)
    assert rc == 0 and "round_outcome" not in pd.read_parquet(out / "strategy.parquet").columns


@pytest.mark.parametrize("outcome,dur", [("Draw", "5"), ("Won", "0"), ("Won", "inf")])
def test_bad_joined_values_raise(tmp_path, outcome, dur):
    strat(tmp_path, "1")
    p = tmp_path / "rounds.csv"
    p.write_text(f"session_id,round_id,outcome,duration_s\ns1,1,{outcome},{dur}\ns2,1,Won,5\n")
    with pytest.raises(ValueError, match="s1"):
        cl.attach_rounds(cl.to_typed(cl.load("strategy", tmp_path / "logs"), "strategy"), p)


def test_non_bot_session_dropped_and_counted(tmp_path, capsys):
    strat(tmp_path, "1")  # s1 round 1 and s2 round 1; only s1 is in rounds.csv
    rc, out = run(tmp_path, "--rounds", str(rounds(tmp_path, [("s1", "1")])))
    assert rc == 0
    assert list(pd.read_parquet(out / "strategy.parquet").session_id) == ["s1"]
    assert "dropped 1 strategy rows" in capsys.readouterr().out


def test_trials_mixed_step_dt_rejected(tmp_path):
    put(tmp_path / "logs", "trials-a-1", [trial(session_id="trials-a-1"), trial(session_id="trials-a-1", group_id="trials-a-1:1", step_dt="0.0166667")])
    rc, out = run(tmp_path)
    assert rc == 1 and not out.exists()


def test_trials_bot_aware_must_be_binary(tmp_path):
    put(tmp_path / "logs", "trials-a-1", [trial(session_id="trials-a-1", bot_aware="2")])
    rc, out = run(tmp_path)
    assert rc == 1 and not out.exists()
