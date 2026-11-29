import json
import sys
from pathlib import Path

import numpy as np
import pandas as pd
import pytest

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import convert_logs as cl  # noqa: E402
import evaluate  # noqa: E402
import pilot_power  # noqa: E402
import prepare  # noqa: E402
import shift_check  # noqa: E402
from mlsearch import data  # noqa: E402
from test_convert_trials import trial  # noqa: E402
from test_data import many  # noqa: E402

OPTS = ["Hold", "Fire", "Reload"]


def trials_df(n_groups=40, **per_group):
    rows = []
    for g in range(n_groups):
        for r in range(2):  # two replicates of each option
            for k, o in enumerate(OPTS):
                rows.append(trial(session_id="trials-a-1", group_id=f"trials-a-1:{g}", replicate=str(r), chosen_action=o,
                                  reward=str(float(10 * k + (g % 5) + r)), health01=str((g % 10) / 10), **per_group))
    return cl.to_typed(pd.DataFrame(rows), "trials")


def put(tmp_path, df, name="trials"):
    d = tmp_path / "data"
    d.mkdir(exist_ok=True)
    df.to_parquet(d / f"{name}.parquet")
    return d


def run(tmp_path, d, *extra):
    return prepare.main(["--kind", "trials", "--data", str(d), "--out", str(tmp_path / "prep"), "--allow-small", *extra])


def test_trials_groups_split_by_group_id(tmp_path):
    d = put(tmp_path, trials_df())
    assert run(tmp_path, d) == 0
    out = tmp_path / "prep" / "trials"
    tr, te = (pd.read_parquet(out / f"groups_{s}.parquet").round_key for s in ("train", "test"))
    assert len(te) and not set(tr) & set(te) and tr.str.startswith("trials-a-1:").all()
    assert json.loads((out / "feature_spec.json").read_text())["source"] == "trials"


def test_group_centred_mean_zero(tmp_path):
    d = put(tmp_path, trials_df())
    assert run(tmp_path, d, "--target-mode", "group") == 0
    out = tmp_path / "prep" / "trials_group"
    y = pd.concat([pd.read_parquet(out / f"y_{s}.parquet").y for s in ("train", "test")], ignore_index=True)
    g = pd.concat([pd.read_parquet(out / f"groups_{s}.parquet").round_key for s in ("train", "test")], ignore_index=True)
    assert len(y) == 40 * len(OPTS) and np.allclose(y.groupby(g).mean(), 0)
    assert json.loads((out / "feature_spec.json").read_text())["target_mode"] == "group"


def test_group_mode_only_for_trials(tmp_path):
    d = tmp_path / "data"
    d.mkdir()
    many("actions", 30).to_parquet(d / "actions.parquet")
    with pytest.raises(SystemExit):
        prepare.main(["--kind", "actions", "--data", str(d), "--out", str(tmp_path / "o"), "--allow-small", "--target-mode", "group"])


def test_invalid_groups_dropped(tmp_path):
    df = trials_df(10)
    df.loc[df.group_id == "trials-a-1:3", "group_valid"] = False
    d = put(tmp_path, df)
    kept = data.load("trials", d)
    assert kept.group_id.nunique() == 9 and "trials-a-1:3" not in set(kept.group_id)


def test_mixed_schema_refused(tmp_path):
    df = trials_df(10)
    df["label_swing"] = 1.0  # a v1 actions column in trials data
    d = put(tmp_path, df)
    with pytest.raises(SystemExit, match="mixes schemas"):
        run(tmp_path, d)
    with pytest.raises(ValueError, match="mixes schemas"):
        data.load("actions", put(tmp_path, many("actions", 5).assign(group_id="x"), "actions"))


def test_strategy_target_v2_formula(tmp_path):
    df = many("strategy", 3)
    df["dmg_dealt"], df["dmg_taken"], df["deaths"], df["duration_s"] = 40.0, 20.0, 1.0, 2.0
    df["round_outcome"], df["round_duration_s"] = ["Lost", "Won", "Timeout"], 50.0
    d = put(tmp_path, df, "strategy")
    t = data.load("strategy", d).target_v2.tolist()
    base = (40 - 10 - 50) / 2
    assert t == pytest.approx([base + 100 / 50, base - 100 / 50, base])
    put(tmp_path, df.drop(columns="round_outcome"), "strategy")
    with pytest.raises(ValueError, match="round_outcome"):
        data.load("strategy", d)


def test_trial_artefact_features_excluded():
    for kind, df in (("actions", many("actions", 5)), ("trials", trials_df(2))):
        spec = data.encode(df, kind)[4]
        assert not {f["source"] for f in spec["features"]} & data.EXCLUDE_ACTION_FEATURES
    assert spec["kind"] == "actions" and spec["source"] == "trials" and spec["target"] == "reward"


class Oracle:
    def __init__(self, sign):
        self.sign = sign

    def predict(self, A):
        return self.sign * self.yfun(A)


def test_pairwise_accuracy_perfect_and_reversed():
    spec = {"source": "trials", "option_column": "chosen_action", "options": OPTS}
    X = pd.DataFrame({f"chosen_action={o}": [int(o == p) for p in OPTS * 2] for o in OPTS})
    y = np.array([0, 10, 20, 5, 6, 30.0])
    groups = ["a"] * 3 + ["b"] * 3
    for sign, want in ((1, 1.0), (-1, 0.0)):
        m = Oracle(sign)
        m.yfun = lambda A: y
        r = evaluate.pairwise_accuracy(m, X, y, groups, spec)
        assert r["pairwise_acc"] == want and r["n_pairs"] == 6
    na = evaluate.pairwise_accuracy(m, X, y, groups, {**spec, "source": "actions"})
    assert na["pairwise_acc"] is None and na["n_pairs"] == 0


def test_pilot_power_formula():
    assert pilot_power.groups_needed(25, 8) == 77 and pilot_power.groups_needed(25, 5) == 196


def test_pilot_power_verdict(tmp_path):
    d = put(tmp_path, trials_df(30))
    out = tmp_path / "pilot.txt"
    assert pilot_power.main(["--data", str(d / "trials.parquet"), "--seconds-per-group", "10", "--out", str(out)]) == 0
    assert "verdict PASS" in out.read_text()
    pilot_power.main(["--data", str(d / "trials.parquet"), "--seconds-per-group", "1e6", "--out", str(out)])
    assert "verdict STOP" in out.read_text()


def test_shift_check_flags_shifted_feature(tmp_path):
    rng = np.random.default_rng(0)
    base = many("actions", 300)
    v1 = base.assign(contact_distance=rng.uniform(0, 10, 300), player_control="bot", ai_mode="Explore")
    same = base.assign(contact_distance=rng.uniform(0, 10, 300))
    far = base.assign(contact_distance=rng.uniform(20, 30, 300))
    assert shift_check.shift(same, v1) == []
    assert [f[0] for f in shift_check.shift(far, v1)] == ["contact_distance"]
    put(tmp_path, v1, "actions"), put(tmp_path, far, "trials")
    out = tmp_path / "shift.txt"
    shift_check.main(["--trials", str(tmp_path / "data/trials.parquet"), "--v1", str(tmp_path / "data/actions.parquet"), "--out", str(out)])
    assert "contact_distance" in out.read_text()


def test_forced_rows_and_single_option_groups_dropped(tmp_path):
    df = trials_df(10)
    df.loc[df.group_id == "trials-a-1:1", "forced"] = True  # a Rule-forced group
    df = df[~((df.group_id == "trials-a-1:2") & (df.chosen_action != "Hold"))]  # a one-option group
    d = put(tmp_path, df)
    raw = data.load("trials", d)
    assert "trials-a-1:1" not in set(raw.group_id) and "trials-a-1:2" in set(raw.group_id)  # raw keeps single-option groups
    assert raw.attrs["dropped"]["forced_rows"] == 6
    grp = data.load("trials", d, "group")
    assert grp.group_id.nunique() == 8 and grp.attrs["dropped"]["single_option_groups"] == 1


def test_pilot_sd_diff_is_paired_noise():
    rng = np.random.default_rng(1)
    base = {"Hold": 20.0, "Fire": 0.0, "Reload": 10.0}

    def frame(noise):
        rows = [(f"g{g}", o, base[o] + (rng.normal(0, noise) if noise else 0)) for g in range(300) for o in base]
        return pd.DataFrame(rows, columns=["group_id", "chosen_action", "reward"]).assign(group_valid=True)
    assert pilot_power.sd_diff(frame(0)) == pytest.approx(0, abs=1e-9)
    assert pilot_power.sd_diff(frame(10)) == pytest.approx(10 * 2 ** 0.5, rel=0.1)


def test_pairwise_reports_ties():
    spec = {"source": "trials", "option_column": "chosen_action", "options": OPTS}
    X = pd.DataFrame({f"chosen_action={o}": [int(o == p) for p in OPTS[:2]] for o in OPTS})
    m = Oracle(1)
    m.yfun = lambda A: np.zeros(len(A))
    r = evaluate.pairwise_accuracy(m, X, [0, 10], ["a", "a"], spec)
    assert r["pairwise_acc"] == 0.0 and r["n_ties"] == 1


def test_trials_prep_always_fits_with_weights(tmp_path):
    import run_grid
    from test_grid import setup
    args, out = setup(tmp_path)
    (tmp_path / "prep" / "actions" / "feature_spec.json").write_text(json.dumps({"source": "trials"}))
    assert run_grid.main(args) == 0  # summary says ipw_better False
    assert all(json.loads(p.read_text())["ipw"] for p in out.glob("grid_*_best.json"))


def test_pilot_power_counts_only_groups_with_the_pair(tmp_path):
    # Hold-Fire is present in 10 of 100 groups; the other 90 hold only Hold, so they add no pair observation.
    rng = np.random.default_rng(2)
    rows = [(f"g{g}", o, 20.0 * (o == "Hold") + rng.normal(0, 5)) for g in range(100) for o in (("Hold", "Fire") if g < 10 else ("Hold",))]
    df = pd.DataFrame(rows, columns=["group_id", "chosen_action", "reward"]).assign(group_valid=True)
    # Invalid groups still take time to collect and belong in the projection denominator.
    df.loc[df.group_id == "g99", "group_valid"] = False
    st = pilot_power.pair_stats(pilot_power.paired_rewards(df))
    assert st[("Fire", "Hold")][1] == 10
    out = tmp_path / "p.txt"
    d = tmp_path / "t.parquet"
    df.to_parquet(d)
    pilot_power.main(["--data", str(d), "--seconds-per-group", "10", "--budget-hours", "1", "--out", str(out)])
    text = out.read_text()
    assert "collected groups 100; valid groups 99" in text
    assert "n=10 (10% of groups)" in text and "most frequent pair Fire-Hold" in text


@pytest.mark.parametrize("paired", [False, True])
def test_pilot_power_stops_without_a_measurable_effect(tmp_path, paired):
    df = trials_df(10)
    if not paired:
        df = df[df.chosen_action == "Hold"]
    d = put(tmp_path, df.assign(reward=0.0))
    out = tmp_path / "pilot.txt"
    pilot_power.main(["--data", str(d / "trials.parquet"), "--seconds-per-group", "10", "--out", str(out)])
    assert "verdict STOP" in out.read_text()


def test_trials_mixed_step_dt_rejected(tmp_path):
    df = trials_df(3)
    df.loc[df.group_id == "trials-a-1:0", "step_dt"] = 0.0166667
    d = put(tmp_path, df)
    with pytest.raises(ValueError, match="step_dt"):
        data.load("trials", d)


def test_setup_driven_features_excluded_and_bot_aware_not_a_feature():
    assert {"contact_age_s", "heard_noise"} <= data.EXCLUDE_ACTION_FEATURES
    names = {f["source"] for f in data.encode(trials_df(2), "trials")[4]["features"]}
    assert "bot_aware" not in names and not names & {"contact_age_s", "heard_noise"}
