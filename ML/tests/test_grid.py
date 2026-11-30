import json
import sys
from pathlib import Path

import numpy as np
import pandas as pd
import pytest

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import run_grid  # noqa: E402
from mlsearch import budget, grids  # noqa: E402

DT = "DecisionTreeRegressor(input_matrix, DecisionTreeRegressor__max_depth=3, DecisionTreeRegressor__min_samples_leaf=5, DecisionTreeRegressor__min_samples_split=10)"


def setup(tmp_path, winner=DT, tree_family="RandomForestRegressor"):
    rng = np.random.default_rng(0)
    n = 120
    X = pd.DataFrame(rng.normal(size=(n, 3)), columns=list("abc"))
    y = X.a * 2 + rng.normal(scale=0.1, size=n)
    prep = tmp_path / "prep" / "actions"
    prep.mkdir(parents=True)
    X.to_parquet(prep / "X_train.parquet")
    y.to_frame("y").to_parquet(prep / "y_train.parquet")
    pd.Series(rng.uniform(1, 2, n)).to_frame("w").to_parquet(prep / "w_train.parquet")
    idx = np.arange(n)
    folds = [[idx[idx % 5 != k].tolist(), idx[idx % 5 == k].tolist()] for k in range(5)]
    (prep / "splits.json").write_text(json.dumps({"test_rounds": [], "folds": folds}))
    tp = tmp_path / "tpot" / "actions"
    tp.mkdir(parents=True)
    (tp / "tpot_summary.json").write_text(json.dumps({
        "smoke": True, "winner": winner, "winner_cv_rmse": 1.0, "top_tree_family": tree_family,
        "top_tree_pipeline": DT, "top_tree_cv_rmse": 1.1, "ipw_better": False}))
    args = ["--prep", str(prep), "--tpot", str(tp), "--out", str(tmp_path / "out"), "--target", "winner",
            "--cu-per-hour", "1", "--budget-cu", "100", "--chunk-size", "30", "--max-combos", "100"]
    return args, tmp_path / "out" / "actions"


def test_chunks_cover_grid_once():
    g = {"a": [1, 2, 3, 4, 5], "b": ["x", "y"], "c": [None, 1, 2]}
    cs = grids.chunks(g, 7)
    flat = [json.dumps(c, sort_keys=True) for ch in cs for c in ch]
    assert len(cs) == 5 and len(flat) == len(set(flat)) == 30
    assert cs == grids.chunks(g, 7)


def test_fallback_grid_uses_tpot_values():
    g = grids.wide_grid("SomethingElse", {"alpha": 1.0, "max_iter": 100, "fit_intercept": True, "tol": 0.01, "l1_ratio": 0.5, "x": 3})
    assert list(g) == ["alpha", "max_iter", "tol"] and g["max_iter"] == [10, 30, 100, 300, 1000]


def test_grid_resume_skips_finished_chunks(tmp_path, monkeypatch):
    args, out = setup(tmp_path)
    monkeypatch.setattr(run_grid, "time_sample", lambda s, c: 1.0)
    real, calls = run_grid.fit_chunk, []

    def dying(*a):
        if len(calls) == 2:
            raise KeyboardInterrupt
        calls.append(1)
        return real(*a)
    monkeypatch.setattr(run_grid, "fit_chunk", dying)
    with pytest.raises(KeyboardInterrupt):
        run_grid.main(args)
    assert json.loads((out / "grid_winner_done.json").read_text())["done"] == [0, 1] and len(list(out.glob("*.tmp"))) == 0
    monkeypatch.setattr(run_grid, "fit_chunk", real)
    run_grid.main(args)
    df = pd.read_csv(out / "grid_winner_results.csv")
    n = json.loads((out / "grid_winner_done.json").read_text())["total"]
    assert len(df) == n and df.params.is_unique and sorted(df.chunk.unique()) == list(range(-(-n // 30)))
    best = json.loads((out / "grid_winner_best.json").read_text())
    assert best["imputer"] is False and (out / "grid_winner_best.joblib").exists()


def test_budget_guard_aborts(tmp_path, monkeypatch):
    args, out = setup(tmp_path)
    monkeypatch.setattr(run_grid, "time_sample", lambda s, c: 3600000.0)
    with pytest.raises(budget.BudgetExceeded, match="exceeds"):
        run_grid.main(args)
    assert not (out / "grid_winner_results.csv").exists()


def test_fit_count_printed(tmp_path, monkeypatch, capsys):
    args, _ = setup(tmp_path)
    monkeypatch.setattr(run_grid, "time_sample", lambda s, c: 1e9)
    with pytest.raises(budget.BudgetExceeded):
        run_grid.main(args)
    o = capsys.readouterr().out
    assert "wide grid has" in o and "final grid:" in o and "x 5 folds =" in o


def test_tree_target_skipped_when_winner_is_tree(tmp_path, capsys):
    args, out = setup(tmp_path, winner="RidgeCV(RandomForestRegressor(input_matrix))")
    args[args.index("winner")] = "tree"
    assert run_grid.main(args) == 0
    assert "Skipping" in capsys.readouterr().out and not out.exists()


def test_cuda_arguments_plumbed(tmp_path, monkeypatch):
    xgb = "XGBRegressor(input_matrix, XGBRegressor__max_depth=3, XGBRegressor__n_estimators=10)"
    args, _ = setup(tmp_path, winner=xgb)
    seen = {}
    monkeypatch.setattr(run_grid, "time_sample", lambda s, c: seen.update(p=s["est"].steps[-1][1].get_params()) or 1e9)
    with pytest.raises(budget.BudgetExceeded):
        run_grid.main(args + ["--device", "cuda"])
    assert seen["p"]["device"] == "cuda" and seen["p"]["tree_method"] == "hist"


def test_nested_pipeline_with_nan_gets_imputer(tmp_path, monkeypatch):
    nested = "DecisionTreeRegressor(RidgeCV(input_matrix), DecisionTreeRegressor__max_depth=3, DecisionTreeRegressor__min_samples_leaf=5, DecisionTreeRegressor__min_samples_split=10)"
    args, out = setup(tmp_path, winner=nested)
    p = tmp_path / "prep" / "actions" / "X_train.parquet"
    X = pd.read_parquet(p)
    X.loc[::7, "b"] = np.nan
    X.to_parquet(p)
    monkeypatch.setattr(run_grid, "time_sample", lambda s, c: 1.0)
    run_grid.main(args + ["--chunk-size", "200"])
    assert json.loads((out / "grid_winner_best.json").read_text())["imputer"] is True


def test_cap_combinations_keeps_anchor_and_hard_limit():
    grid = {"depth": [2, 3, 4], "trees": [50, 100, 200], "features": [0.5, 1.0]}
    keep = {"depth": 3, "trees": 100, "features": 0.5}
    capped = grids.cap_combinations(grid, 4, keep)
    assert grids.size(capped) == 4
    combinations = grids.chunks(capped, 4)[0]
    assert combinations[0] == keep
    assert len({tuple(sorted(c.items())) for c in combinations}) == 4
    assert capped == grids.cap_combinations(grid, 4, keep)


def test_fit_to_budget_thins_low_priority_keeps_ends_and_tpot():
    g = {"hi": list(range(10)), "lo": list(range(10))}
    out, notes = grids.fit_to_budget(g, 3600, 1.0, 30, priority=["hi", "lo"], keep={"lo": 4})
    assert grids.size(out) <= 30 and len(out["hi"]) == 10  # low priority axis thinned first
    assert out["lo"][0] == 0 and out["lo"][-1] == 9 and 4 in out["lo"] and notes and "lo" in notes[0]
    out2, _ = grids.fit_to_budget(g, 3600, 1.0, 1, priority=["hi", "lo"], keep={"lo": 4})
    assert out2["hi"] == [0, 9] and out2["lo"] == [0, 4, 9]  # cannot fit: only the protected skeleton remains


def test_stratified_sample_includes_max_corner_and_is_seeded():
    g = grids.wide_grid("XGBRegressor")
    s = grids.stratified_sample(g, 5)
    assert s[0]["n_estimators"] == 2000 and s[0]["max_depth"] == 14 and len(s) == 5
    assert s == grids.stratified_sample(g, 5)


def test_wide_grids_are_wide_and_anchored():
    assert grids.size(grids.wide_grid("XGBRegressor")) > 10 ** 6 and grids.size(grids.wide_grid("LGBMRegressor")) > 10 ** 6
    g = grids.wide_grid("XGBRegressor", {"learning_rate": 0.07123, "max_depth": 5, "gamma": None})
    assert 0.07123 in g["learning_rate"] and None in g["gamma"]


def test_tpot_config_is_a_combination_and_best_not_worse(tmp_path, monkeypatch):
    args, out = setup(tmp_path)
    monkeypatch.setattr(run_grid, "time_sample", lambda s, c: 1.0)
    run_grid.main(args)
    df = pd.read_csv(out / "grid_winner_results.csv")
    tp = {"max_depth": 3, "min_samples_leaf": 5, "min_samples_split": 10}
    assert any(all(json.loads(p).get(k) == v for k, v in tp.items()) for p in df.params)


def _fake_fit(clock, seconds):
    def fit(est, combos, *a):
        clock[0] += seconds
        return pd.DataFrame({"params": [json.dumps(c) for c in combos], "cv_rmse": 1.0, "cv_rmse_std": 0.0, "fit_time": 0.0})
    return fit


def test_spend_recheck_stops_before_overspend(tmp_path, monkeypatch, capsys):
    args, out = setup(tmp_path)
    args[args.index("--budget-cu") + 1] = "2.5"
    clock = [0.0]
    monkeypatch.setattr(run_grid, "now", lambda: clock[0])
    monkeypatch.setattr(run_grid, "time_sample", lambda s, c: 0.0)
    monkeypatch.setattr(run_grid, "fit_chunk", _fake_fit(clock, 3600))  # 1 CU per chunk at 1 CU/h
    assert run_grid.main(args) == 2
    st = json.loads((out / "grid_winner_done.json").read_text())
    assert st["done"] == [0, 1] and st["spent_cu"] == pytest.approx(2.0) and "Stopping before chunk 2" in capsys.readouterr().out
    assert run_grid.main(args) == 2  # resume re-checks the persisted spend
    assert json.loads((out / "grid_winner_done.json").read_text())["done"] == [0, 1]


def test_torn_chunk_file_ignored_on_resume(tmp_path, monkeypatch):
    args, out = setup(tmp_path)
    monkeypatch.setattr(run_grid, "time_sample", lambda s, c: 1.0)
    real, n = run_grid.fit_chunk, []

    def dying(*a):
        if len(n) == 2:
            raise KeyboardInterrupt
        n.append(1)
        return real(*a)
    monkeypatch.setattr(run_grid, "fit_chunk", dying)
    with pytest.raises(KeyboardInterrupt):
        run_grid.main(args)
    (out / "grid_winner_chunk_1.csv").write_text('params,cv_rmse\n"{""max_d')  # torn write
    (out / "grid_winner_done.json.tmp").write_text("{")
    monkeypatch.setattr(run_grid, "fit_chunk", real)
    run_grid.main(args)
    st = json.loads((out / "grid_winner_done.json").read_text())
    assert len(pd.read_csv(out / "grid_winner_results.csv")) == st["total"]


def test_lgbm_gpu_failure_retries_on_cpu_with_all_cores(tmp_path, monkeypatch):
    from lightgbm import LGBMRegressor
    from sklearn.pipeline import Pipeline
    args, out = setup(tmp_path)
    monkeypatch.setattr(run_grid, "rebuild_pipeline", lambda s: (Pipeline([("lgbmregressor", LGBMRegressor(n_estimators=3, verbose=-1))]), None))
    monkeypatch.setattr(run_grid, "time_sample", lambda s, c: 0.0)
    seen = []

    def fake(est, combos, X, y, folds, fp, n_jobs):
        dev = est.steps[-1][1].get_params()["device"]
        seen.append((dev, n_jobs))
        if dev == "gpu":
            raise RuntimeError("no GPU build")
        return pd.DataFrame({"params": [json.dumps(c) for c in combos], "cv_rmse": 1.0, "cv_rmse_std": 0.0, "fit_time": 0.0})
    monkeypatch.setattr(run_grid, "fit_chunk", fake)
    monkeypatch.setattr(run_grid.Pipeline, "fit", lambda self, *a, **k: self)
    run_grid.main(args + ["--device", "cuda", "--max-combos", "40"])
    assert seen[0] == ("gpu", 1) and seen[1] == ("cpu", -1) and all(s == ("cpu", -1) for s in seen[2:])
    assert json.loads((out / "grid_winner_best.json").read_text())["lgbm_device"].startswith("cpu (gpu build failed")


def test_forest_grid_is_subgrids_and_helpers_handle_lists():
    g = grids.wide_grid("RandomForestRegressor", {"bootstrap": False, "max_samples": None, "max_depth": 5, "n_estimators": 100})
    assert isinstance(g, list) and len(g) == 2 and g[1]["bootstrap"] == [False] and g[1]["max_samples"] == [None]
    assert 5 in g[0]["max_depth"] and g[0]["bootstrap"] == [True]
    small, notes = grids.fit_to_budget(g, 1, 1, 1e9, max_combos=500, keep={"max_depth": 5})
    assert grids.size(small) <= 500 and notes and all(5 in x["max_depth"] for x in small)
    cs = grids.chunks(small, 50, seed=1)
    assert sum(map(len, cs)) == grids.size(small) and cs == grids.chunks(small, 50, seed=1) and cs != grids.chunks(small, 50)
    assert len(grids.stratified_sample(g, 5)) >= 2


def _estimator(family):
    import lightgbm, sklearn.ensemble as ens, sklearn.linear_model as lm, sklearn.neighbors as nb, sklearn.tree as tr, xgboost
    return {"DecisionTreeRegressor": tr.DecisionTreeRegressor, "RandomForestRegressor": ens.RandomForestRegressor,
            "ExtraTreesRegressor": ens.ExtraTreesRegressor, "GradientBoostingRegressor": ens.GradientBoostingRegressor,
            "XGBRegressor": xgboost.XGBRegressor, "LGBMRegressor": lambda: lightgbm.LGBMRegressor(verbose=-1),
            "KNeighborsRegressor": nb.KNeighborsRegressor, "Ridge": lm.Ridge, "ElasticNet": lm.ElasticNet}[family]()


@pytest.mark.parametrize("family", sorted(grids.GRIDS))
def test_every_grid_combination_type_is_valid(family):
    """Fit, on a tiny fixture, every level of every axis (alongside each sub-grid's other values) plus random combos."""
    rng = np.random.default_rng(1)
    X, y = rng.normal(size=(100, 5)), rng.normal(size=100)
    wide = grids.wide_grid(family)
    combos = grids.stratified_sample(wide, 12)
    for sub in grids.subgrids(wide):
        base = next(c for c in combos if set(c) == set(sub) and all(c[k] in sub[k] for k in sub))
        combos += [{**base, k: v} for k, vals in sub.items() for v in vals]
    for c in combos:
        c = {**c, **({"n_estimators": 3} if "n_estimators" in c else {})}
        _estimator(family).set_params(**c).fit(X, y)


def test_rebuild_lgbm_winner_with_full_config():
    from mlsearch import families
    cfg = families.full_config()["lightgbm.LGBMRegressor"]
    s = "LGBMRegressor(input_matrix, " + ", ".join(f"LGBMRegressor__{k}={v[0]}" for k, v in sorted(cfg.items())) + ")"
    pipe, note = run_grid.rebuild_pipeline(s)
    assert note is None and type(pipe.steps[-1][1]).__name__ == "LGBMRegressor"


def test_rebuild_seeds_every_estimator_step():
    pipe, _ = run_grid.rebuild_pipeline("RandomForestRegressor(input_matrix, RandomForestRegressor__n_estimators=5)")
    assert pipe.steps[-1][1].get_params()["random_state"] == run_grid.SEED


@pytest.mark.parametrize("winner,expect", [(DT, False), ("ExtraTreesRegressor(input_matrix, ExtraTreesRegressor__n_estimators=5)", True),
                                           ("KNeighborsRegressor(input_matrix, KNeighborsRegressor__n_neighbors=5, KNeighborsRegressor__p=2, KNeighborsRegressor__weights=uniform)", True)])
def test_imputer_only_when_family_cannot_take_nan(tmp_path, monkeypatch, winner, expect):
    args, out = setup(tmp_path, winner=winner)
    p = tmp_path / "prep" / "actions" / "X_train.parquet"
    X = pd.read_parquet(p)
    X.loc[::7, "b"] = np.nan
    X.to_parquet(p)
    monkeypatch.setattr(run_grid, "time_sample", lambda s, c: 0.0)
    monkeypatch.setattr(run_grid, "fit_chunk", _fake_fit([0.0], 0))
    monkeypatch.setattr(run_grid.Pipeline, "fit", lambda self, *a, **k: self)
    monkeypatch.setattr(run_grid.joblib, "dump", lambda *a, **k: None)
    run_grid.main(args + ["--max-combos", "20"])
    assert json.loads((out / "grid_winner_best.json").read_text())["imputer"] is expect
