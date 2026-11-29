import json
import sys
from pathlib import Path

import numpy as np
import pandas as pd
import pytest
from sklearn.ensemble import RandomForestRegressor
from sklearn.impute import SimpleImputer
from sklearn.neighbors import KNeighborsRegressor
from sklearn.pipeline import make_pipeline
from sklearn.decomposition import PCA
from sklearn.preprocessing import StandardScaler

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import evaluate  # noqa: E402
import run_grid  # noqa: E402
import run_tpot  # noqa: E402
import prepare  # noqa: E402
from mlsearch import data  # noqa: E402
from test_data import typed  # noqa: E402


SPEC = {"kind": "actions", "target": "t", "option_column": "c", "options": [],
        "features": [{"name": f"f{i}", "source": f"f{i}", "type": "numeric"} for i in range(4)]}


def test_exportable_flags():
    X, y = np.random.default_rng(0).normal(size=(30, 4)), np.arange(30.0)
    ok = lambda *steps: evaluate.is_exportable(make_pipeline(*steps).fit(X, y), SPEC)  # noqa: E731
    assert ok(RandomForestRegressor(n_estimators=3))
    assert ok(StandardScaler(), RandomForestRegressor(n_estimators=3))
    assert not ok(SimpleImputer(), StandardScaler(), RandomForestRegressor(n_estimators=3))  # imputer is refused by export_trees
    assert not ok(PCA(), RandomForestRegressor(n_estimators=3))
    assert not ok(KNeighborsRegressor())
    assert not ok(StandardScaler(), KNeighborsRegressor())


DT = "DecisionTreeRegressor(input_matrix, DecisionTreeRegressor__max_depth=3, DecisionTreeRegressor__min_samples_leaf=5, DecisionTreeRegressor__min_samples_split=10)"


@pytest.mark.parametrize("ipw", [True, False])
def test_tpot_best_ipw_and_no_imputer_for_nan_capable(tmp_path, ipw):
    rng = np.random.default_rng(0)
    X = rng.normal(size=(120, 4))
    X[::7, 1] = np.nan
    y = np.nan_to_num(X[:, 0]) * 2
    w = rng.uniform(1, 3, 120)
    idx = np.arange(120)
    folds = [(idx[idx % 3 != k], idx[idx % 3 == k]) for k in range(3)]
    pd.DataFrame({"family": ["DecisionTreeRegressor"], "best_cv_rmse": [1.0], "pipeline": [DT], "n_evaluated": [1]}).to_csv(tmp_path / "family_table.csv", index=False)
    (tmp_path / "tpot_summary.json").write_text(json.dumps({"ipw_better": ipw}))
    t, models = evaluate.results_table(SPEC, tmp_path, tmp_path / "nogrid", folds, X, y, w, X[:20], y[:20])
    r = t.iloc[0]
    assert r.ipw_used == ipw and r.exportable  # tree takes NaN natively: no imputer, so export_trees accepts it
    assert "simpleimputer" not in [n for n, _ in models[("DecisionTreeRegressor", "TPOT best")].steps]


class FireModel:
    def __init__(self, cols):
        self.i = cols.index("chosen_action=Fire")

    def predict(self, X):
        return X[:, self.i].astype(float)


def test_offpolicy_counts_only_explored_rows():
    df = typed("actions", [
        {"chosen_action": "Fire", "explored": "1", "utility_choice": "Fire", "label_swing": "10"},
        {"chosen_action": "Hold", "explored": "1", "utility_choice": "Fire", "label_swing": "2"},
        {"chosen_action": "Fire", "explored": "1", "utility_choice": "Hold", "label_swing": "4"},
        {"chosen_action": "Fire", "explored": "0", "utility_choice": "Fire", "label_swing": "100"}])
    X, y, _, _, spec = data.encode(df, "actions")
    off = evaluate.offpolicy(FireModel(list(X.columns)), df, X, y.to_numpy(), spec)
    assert off["explored_rows"] == 3
    # rows 0 and 2; row 3 is not explored. Equal propensities, so the IPW mean equals the plain mean here.
    assert off["model_pick_equals_taken"] == {"n": 2, "mean_realized_label": 7.0, "ipw_mean_label": 7.0}
    assert off["utility_choice_equals_taken"] == {"n": 1, "mean_realized_label": 10.0, "ipw_mean_label": 10.0}


def test_offpolicy_ipw_weights_by_inverse_propensity_and_strategy_kind():
    df = typed("strategy", [{"chosen_play": "Contain", "explored": "1", "propensity": "0.5", "label_swing_per_s": "10"},
                            {"chosen_play": "Contain", "explored": "1", "propensity": "0.25", "label_swing_per_s": "2"}])
    df["target_v2"] = df.label_swing_per_s  # this test checks the IPW arithmetic on chosen labels
    X, y, _, _, spec = data.encode(df, "strategy")
    assert data._AVAIL == ["avail_" + p for p in
                           "freestyle pin_and_flank bounding_advance covered_retreat split_search contain".split()]
    class ContainModel:
        i = list(X.columns).index("chosen_play=Contain")
        predict = lambda self, X: X[:, self.i].astype(float)  # noqa: E731
    off = evaluate.offpolicy(ContainModel(), df, X, y.to_numpy(), spec)
    r = off["model_pick_equals_taken"]
    assert r["n"] == 2 and r["mean_realized_label"] == 6.0
    assert abs(r["ipw_mean_label"] - (10 * 2 + 2 * 4) / 6) < 1e-9


def test_offpolicy_unavailable_option_never_picked_and_ties_follow_utility():
    df = typed("actions", [{"chosen_action": "Reload", "explored": "1", "utility_choice": "Hold", "avail_fire": "0",
                            "avail_reload": "1", "label_swing": "3"}])
    X, y, _, _, spec = data.encode(df, "actions")
    zero = type("Z", (), {"predict": staticmethod(lambda X: np.zeros(len(X)))})()
    off = evaluate.offpolicy(zero, df, X, y.to_numpy(), spec)  # all tied -> utility_choice (Hold), not Reload
    assert off["model_pick_equals_taken"]["n"] == 0 and off["utility_choice_equals_taken"]["n"] == 0
    fire = FireModel(list(X.columns))  # Fire unavailable: scores -inf, tie among Reload/Hold/Move -> utility
    assert evaluate.offpolicy(fire, df, X, y.to_numpy(), spec)["model_pick_equals_taken"]["n"] == 0


def make_data(path, n_rounds=40):
    rng = np.random.default_rng(1)
    rows = []
    for r in range(n_rounds):
        for k in range(8):
            a = ["Fire", "Hold", "Reload"][int(rng.integers(3))]
            rows.append({"round_id": str(r), "t_s": str(k), "chosen_action": a, "utility_choice": ["Fire", "Hold"][k % 2],
                         "explored": str(int(rng.integers(2))), "propensity": "0.5", "avail_reload": "1",
                         "health01": f"{rng.uniform():.3f}", "contact_distance": "" if k % 4 == 0 else f"{rng.uniform(1, 9):.2f}",
                         "label_swing": str(int(10 * (a == 'Fire') + rng.integers(-3, 4)))})
    typed("actions", rows).to_parquet(path / "actions.parquet")


@pytest.fixture(scope="module")
def smoke_run(tmp_path_factory):
    t = tmp_path_factory.mktemp("smoke")
    make_data(t)
    assert prepare.main(["--kind", "actions", "--data", str(t), "--out", str(t / "prep"), "--allow-small"]) == 0
    prep = t / "prep" / "actions"
    run_tpot.main(["--prep", str(prep), "--out", str(t / "tpot"), "--minutes", "1", "--cu-per-hour", "1", "--budget-cu", "1", "--smoke"])
    run_grid.main(["--prep", str(prep), "--tpot", str(t / "tpot" / "actions"), "--out", str(t / "grid"), "--target", "winner",
                   "--cu-per-hour", "1", "--budget-cu", "100", "--chunk-size", "5", "--max-combos", "10"])
    assert evaluate.main(["--prep", str(prep), "--tpot", str(t / "tpot" / "actions"), "--grid", str(t / "grid" / "actions"),
                          "--data", str(t), "--out", str(t / "eval" / "actions")]) == 0
    return t / "eval" / "actions"


def test_forced_family_grid_is_picked_up(smoke_run):
    t = smoke_run.parent.parent
    run_grid.main(["--prep", str(t / "prep" / "actions"), "--tpot", str(t / "tpot" / "actions"), "--out", str(t / "grid"),
                   "--target", "family", "--family", "XGBRegressor", "--device", "cpu", "--cu-per-hour", "1", "--budget-cu", "100",
                   "--chunk-size", "5", "--max-combos", "6"])
    g = t / "grid" / "actions"
    info = json.loads((g / "grid_xgbregressor_best.json").read_text())
    assert info["pipeline"] == "XGBRegressor(input_matrix)" and info["rebuild_note"] is None
    assert evaluate.main(["--prep", str(t / "prep" / "actions"), "--tpot", str(t / "tpot" / "actions"), "--grid", str(g),
                          "--data", str(t), "--out", str(t / "eval2" / "actions")]) == 0
    assert "XGBRegressor" in set(pd.read_csv(t / "eval2" / "actions" / "results.csv").query("source == 'GridSearch best'").family)


def test_results_table_columns(smoke_run):
    df = pd.read_csv(smoke_run / "results.csv")
    assert list(df.columns) == "family source cv_rmse cv_mae test_rmse test_mae exportable ipw_used".split()
    assert {"TPOT best", "GridSearch best"} <= set(df.source) and df[df.columns[2:6]].notna().all().all()


def test_pipeline_smoke(smoke_run):
    off = json.loads((smoke_run / "offpolicy.json").read_text())
    assert off["smoke"] is True and off["explored_rows"] > 0
    assert (smoke_run / "best_overall.joblib").exists()
    rep = (smoke_run / "report.md").read_text()
    t = pd.read_csv(smoke_run / "results.csv")
    assert t.exportable.any() == (smoke_run / "best_exportable.joblib").exists() == ("export_trees.py --model" in rep)
    assert (smoke_run / "report.md").read_text().startswith("# Evaluation report [SMOKE")


def test_stacked_grid_winner_is_not_labelled_single(tmp_path):
    import joblib
    from sklearn.ensemble import StackingRegressor
    rng = np.random.default_rng(0)
    X, y = rng.normal(size=(60, 4)), rng.normal(size=60)
    idx = np.arange(60)
    folds = [(idx[idx % 3 != k], idx[idx % 3 == k]) for k in range(3)]
    g = tmp_path / "grid"
    g.mkdir()
    joblib.dump(make_pipeline(RandomForestRegressor(n_estimators=3, random_state=0)).fit(X, y), g / "grid_winner_best.joblib")
    stacked = "RandomForestRegressor(StackingEstimator(RidgeCV(input_matrix)), RandomForestRegressor__n_estimators=3)"
    (g / "grid_winner_best.json").write_text(json.dumps({"best_cv_rmse": 1.0, "ipw": False, "pipeline": stacked}))
    t, _ = evaluate.results_table(SPEC, tmp_path / "notpot", g, folds, X, y, np.ones(60), X[:10], y[:10])
    assert list(t.family) == ["Stacked"]
    assert "Best single-estimator" not in evaluate.report(t, {}, False, None)
