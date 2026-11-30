import json
import sys
from pathlib import Path

import joblib
import numpy as np
import pandas as pd
from sklearn.tree import DecisionTreeRegressor

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import export_trees as ex  # noqa: E402
import prepare  # noqa: E402
import run_grid  # noqa: E402
from test_data import many  # noqa: E402
from test_grid import setup  # noqa: E402


def _prep(tmp_path, mode):
    d = tmp_path / "data"
    d.mkdir(exist_ok=True)
    df = many("actions", 60)
    df["label_swing"] = np.arange(len(df)) % 7 - 3.0
    df["health01"] = np.linspace(0, 1, len(df))
    df.to_parquet(d / "actions.parquet")
    args = ["--kind", "actions", "--data", str(d), "--out", str(tmp_path / mode), "--allow-small"]
    assert prepare.main(args + ["--target-mode", mode]) == 0
    return d, tmp_path / mode / ("actions_adv" if mode == "advantage" else "actions")


def test_advantage_prep_files_residual_and_same_folds(tmp_path):
    _, raw = _prep(tmp_path, "raw")
    _, adv = _prep(tmp_path, "advantage")
    for n in ("y_raw_train", "y_raw_test", "v_test"):
        assert (adv / f"{n}.parquet").exists() and not (raw / f"{n}.parquet").exists()
    assert json.loads((adv / "splits.json").read_text()) == json.loads((raw / "splits.json").read_text())
    assert json.loads((adv / "feature_spec.json").read_text())["target_mode"] == "advantage"
    y_raw = pd.read_parquet(adv / "y_raw_train.parquet").y
    assert y_raw.equals(pd.read_parquet(raw / "y_train.parquet").y)
    res = pd.read_parquet(adv / "y_train.parquet").y
    assert abs(res.mean()) < 0.5 * y_raw.std()


def test_grid_family_without_tpot(tmp_path):
    args, out = setup(tmp_path)
    i = args.index("--tpot")
    args = args[:i] + args[i + 2:]
    args[args.index("winner")] = "family"
    assert run_grid.main(args + ["--family", "RandomForestRegressor", "--max-combos", "2"]) == 0
    info = json.loads(next(out.glob("grid_randomforestregressor_best.json")).read_text())
    assert info["tpot_cv_rmse"] is None and info["ipw"] is False and info["smoke"] is False


def test_export_margin_uses_raw_std(tmp_path, monkeypatch):
    d, adv = _prep(tmp_path, "advantage")
    seen = {}
    real = ex.export_model
    monkeypatch.setattr(ex, "export_model", lambda m, s, u, y: seen.setdefault("y", y) is not None and real(m, s, u, y))
    monkeypatch.setattr(ex, "build_parity", lambda *a: {"rowCount": 0})
    m = DecisionTreeRegressor(max_depth=2).fit(pd.read_parquet(adv / "X_train.parquet"), pd.read_parquet(adv / "y_train.parquet").y)
    joblib.dump(m, tmp_path / "m.joblib")
    ex.main(["--model", str(tmp_path / "m.joblib"), "--prep", str(adv), "--data", str(d), "--out", str(tmp_path / "o")])
    assert np.array_equal(seen["y"], pd.read_parquet(adv / "y_raw_train.parquet").y.to_numpy())
