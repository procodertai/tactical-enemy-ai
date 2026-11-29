import json
import subprocess
import sys
from pathlib import Path

import joblib
import numpy as np
import pandas as pd
import pytest
from lightgbm import LGBMRegressor
from sklearn.ensemble import ExtraTreesRegressor, RandomForestRegressor
from sklearn.impute import SimpleImputer
from sklearn.neighbors import KNeighborsRegressor
from sklearn.pipeline import make_pipeline
from sklearn.preprocessing import MinMaxScaler, RobustScaler, StandardScaler
from sklearn.tree import DecisionTreeRegressor
from xgboost import XGBRanker, XGBRegressor

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import export_trees as ex  # noqa: E402
import prepare  # noqa: E402
from test_data import many  # noqa: E402

N, P = 400, 5
SPEC = {"kind": "strategy", "target": "label_swing_per_s", "option_column": "chosen_play", "options": ["A", "B"],
        "features": [{"name": f"f{i}", "source": f"f{i}", "type": "numeric", "empty": "NaN"} for i in range(P)]}


@pytest.fixture(scope="module")
def xy():
    r = np.random.default_rng(1)
    X = r.normal(size=(N, P)) * [1, 10, 100, 0.1, 5] + [0, 3, -50, 1, 0]
    X[:, 4] = np.round(X[:, 4])  # many repeated values -> ties at thresholds
    y = X[:, 0] + 0.05 * X[:, 1] * (X[:, 2] > -50) + np.sin(X[:, 4]) + r.normal(size=N) * 0.1
    X[r.random((N, P)) < 0.15] = np.nan
    return X, y


def models():
    return {
        "dt": DecisionTreeRegressor(max_depth=6, random_state=0),
        "rf": RandomForestRegressor(n_estimators=8, max_depth=6, random_state=0),
        "et": ExtraTreesRegressor(n_estimators=8, max_depth=6, random_state=0),
        "xgb": XGBRegressor(n_estimators=15, max_depth=3, learning_rate=0.3),
        "xgb_exact": XGBRegressor(n_estimators=15, max_depth=3, learning_rate=0.3, tree_method="exact"),
        "lgbm": LGBMRegressor(n_estimators=15, num_leaves=8, min_child_samples=5, verbose=-1),
    }


@pytest.mark.parametrize("name", list(models()))
def test_predict_json_matches_model(name, xy):
    X, y = xy
    m = models()[name]
    try:
        m.fit(X, y)
    except ValueError as e:  # this sklearn may not accept NaN in this estimator
        pytest.skip(str(e))
    mj = ex.export_model(m, SPEC)
    assert mj["modelType"] == ("mean" if name in ("rf", "et") else "sum")
    pred = m.predict(X.astype(np.float32))
    np.testing.assert_allclose(ex.predict_json(mj, X), pred, atol=1e-6)
    Xn = np.where(np.isnan(X), np.nan, X)
    Xn[::7, 1] = np.nan  # extra NaNs unseen in training
    np.testing.assert_allclose(ex.predict_json(mj, Xn), m.predict(Xn.astype(np.float32)), atol=1e-6)


@pytest.mark.parametrize("name", ["et", "rf", "dt"])
def test_sklearn_models_without_nan(name, xy):
    X, y = xy
    X = np.nan_to_num(X)
    m = models()[name].fit(X, y)
    mj = ex.export_model(m, SPEC)
    np.testing.assert_allclose(ex.predict_json(mj, X), m.predict(X), atol=1e-6)


@pytest.mark.parametrize("name", ["dt", "xgb_exact", "lgbm"])
@pytest.mark.parametrize("scaler", [StandardScaler, MinMaxScaler, RobustScaler])
def test_scaler_thresholds_mapped_to_raw_space(name, scaler, xy):
    X, y = xy
    p = make_pipeline(scaler(), models()[name]).fit(X, y)
    mj = ex.export_model(p, SPEC)
    np.testing.assert_allclose(ex.predict_json(mj, X), p.predict(X), atol=1e-4)


def test_refuses_knn_and_imputer(xy):
    X, y = xy
    knn = make_pipeline(SimpleImputer(), KNeighborsRegressor()).fit(X, y)
    with pytest.raises(ValueError, match="SimpleImputer"):
        ex.export_model(knn, SPEC)
    with pytest.raises(ValueError, match="KNeighborsRegressor"):
        ex.export_model(KNeighborsRegressor().fit(np.nan_to_num(X), y), SPEC)
    imp = make_pipeline(SimpleImputer(), DecisionTreeRegressor()).fit(X, y)
    with pytest.raises(ValueError, match="imputer"):
        ex.export_model(imp, SPEC)


def test_refuses_other_objective(xy):
    X, y = xy
    with pytest.raises(ValueError, match="objective"):
        ex.export_model(XGBRegressor(n_estimators=3, objective="reg:absoluteerror").fit(X, y), SPEC)
    with pytest.raises(ValueError, match="objective"):
        ex.export_model(LGBMRegressor(n_estimators=3, objective="l1", verbose=-1).fit(X, y), SPEC)


def test_export_action_ranker_scores(xy):
    X, y = xy
    qid = np.repeat(np.arange(len(y) // 2), 2)
    relevance = (y.reshape(-1, 2) >= y.reshape(-1, 2).mean(axis=1, keepdims=True)).ravel().astype(int)
    model = XGBRanker(objective="rank:pairwise", n_estimators=5, max_depth=3, n_jobs=1)
    model.fit(X, relevance, qid=qid)
    exported = ex.export_model(model, {**SPEC, "kind": "actions", "target": "reward_centred"})
    np.testing.assert_allclose(ex.predict_json(exported, X), model.predict(X.astype(np.float32)), atol=1e-6)


@pytest.mark.parametrize("flag", ["true", "false"])
def test_cli_writes_model_and_parity(tmp_path, flag):
    _cli_export(tmp_path, DecisionTreeRegressor(max_depth=4, random_state=0), flag)


def _cli_export(tmp_path, m, flag="true"):
    data_dir, prep = tmp_path / "data", tmp_path / "prep"
    data_dir.mkdir()
    df = many("actions", 60)
    df["label_swing"] = np.arange(len(df)) % 7 - 3.0
    df["health01"] = np.linspace(0, 1, len(df))
    df["contact_distance"] = [np.nan if i % 5 == 0 else i * 0.37 for i in range(len(df))]
    df["difficulty"] = pd.Categorical(["Easy", "Medium", "Hard"] * 20, categories=["Easy", "Medium", "Hard"], ordered=True)
    df.to_parquet(data_dir / "actions.parquet")
    assert prepare.main(["--kind", "actions", "--data", str(data_dir), "--out", str(prep), "--allow-small"]) == 0
    pdir = prep / "actions"
    Xtr = pd.read_parquet(pdir / "X_train.parquet")
    ytr = pd.read_parquet(pdir / "y_train.parquet")["y"]
    try:
        m.fit(Xtr, ytr)
    except ValueError as e:  # this sklearn may not accept NaN in this estimator
        pytest.skip(str(e))
    joblib.dump(m, tmp_path / "m.joblib")
    out = tmp_path / "out"
    assert ex.main(["--model", str(tmp_path / "m.joblib"), "--prep", str(pdir), "--data", str(data_dir),
                    "--out", str(out), "--use-in-game", flag]) == 0
    mj = json.loads((out / "action_model.json").read_text())
    pj = json.loads((out / "action_parity.json").read_text())
    assert mj["useInGame"] is (flag == "true")
    spec = json.loads((pdir / "feature_spec.json").read_text())
    assert len(mj["featureName"]) == len(mj["featureType"]) == len(spec["features"])
    assert mj["ordinalCategories"] == "Easy|Medium|Hard" and mj["optionColumn"] == "chosen_action"
    n, c, f = pj["rowCount"], len(pj["columns"]), len(spec["features"])
    assert n == len(pj["prediction"]) > 0
    assert len(pj["rows"]) == n * c and len(pj["encodedText"]) == n * f
    assert "NaN" in pj["encodedText"]
    Xe = np.array(pj["encodedText"], dtype=np.float32).reshape(n, f)
    np.testing.assert_allclose(ex.predict_json(mj, Xe), pj["prediction"], atol=1e-6)
    assert pj["rows"][pj["columns"].index("is_reloading")] in ("0", "1")
    return out / "action_model.json", out / "action_parity.json"


PARITY_SH = Path(__file__).resolve().parents[2] / "Tools" / "run-ml-parity.sh"
UNITY_SDK = Path("/Applications/Unity/Hub/Editor/6000.6.0f1/Unity.app/Contents/Resources/Scripting/DotNetSdk/dotnet")


@pytest.mark.skipif(not UNITY_SDK.exists(), reason=f"Unity bundled DotNetSdk not found at {UNITY_SDK}")
@pytest.mark.parametrize("name", ["dt", "rf", "et", "xgb", "lgbm"])
def test_csharp_parity(tmp_path, name):
    model, parity = _cli_export(tmp_path, models()[name])
    r = subprocess.run(["bash", str(PARITY_SH), str(model), str(parity)], capture_output=True, text=True)
    assert r.returncode == 0, r.stdout + r.stderr
    assert "PASS action encoder rows=" in r.stdout and "PASS action predict rows=" in r.stdout
    print(r.stdout)


def test_nan_at_predict_on_tree_trained_without_nan(xy):
    X, y = xy
    Xc = np.nan_to_num(X)
    m = DecisionTreeRegressor(max_depth=6, random_state=0).fit(Xc, y)
    Xn = Xc.copy()
    Xn[::3, 0] = np.nan
    Xn[::5, 2] = np.nan
    np.testing.assert_allclose(ex.predict_json(ex.export_model(m, SPEC), Xn), m.predict(Xn), atol=1e-6)


def test_lgbm_missing_type_none(xy):
    X, y = xy
    Xc = np.nan_to_num(X)
    m = LGBMRegressor(n_estimators=15, num_leaves=8, min_child_samples=5, verbose=-1).fit(Xc, y)
    mj = ex.export_model(m, SPEC)
    Xn = Xc.copy()
    Xn[::3, 0] = np.nan
    Xn[::4, 1] = np.nan
    np.testing.assert_allclose(ex.predict_json(mj, Xn), m.predict(Xn), atol=1e-6)


def test_xgb_explicit_base_score(xy):
    X, y = xy
    m = XGBRegressor(n_estimators=5, max_depth=3, base_score=3.5).fit(X, y)
    mj = ex.export_model(m, SPEC)
    assert mj["baseScore"] == pytest.approx(3.5)
    np.testing.assert_allclose(ex.predict_json(mj, X), m.predict(X), atol=1e-5)


def test_refuses_rf_boosting_categorical_multioutput(xy):
    X, y = xy
    with pytest.raises(ValueError, match="rf"):
        ex.export_model(LGBMRegressor(boosting_type="rf", n_estimators=3, bagging_fraction=0.8, bagging_freq=1,
                                      verbose=-1).fit(X, y), SPEC)
    Xc = pd.DataFrame(np.nan_to_num(X)).astype({0: "category"})
    with pytest.raises(ValueError, match="categorical"):
        ex.export_model(XGBRegressor(n_estimators=3, enable_categorical=True).fit(Xc, y), SPEC)
    with pytest.raises(ValueError, match="multi-"):
        ex.export_model(DecisionTreeRegressor().fit(np.nan_to_num(X), np.c_[y, y]), SPEC)
    with pytest.raises(ValueError, match="multi-"):
        ex.export_model(XGBRegressor(n_estimators=3).fit(X, np.c_[y, y]), SPEC)


def test_parity_guard_rejects_nan(tmp_path, monkeypatch):
    monkeypatch.setattr(ex, "predict_json", lambda mj, X: np.full(len(X), np.nan))
    d = tmp_path / "d"
    d.mkdir()
    df = many("actions", 60)
    df["label_swing"] = np.arange(len(df)) % 7 - 3.0
    df.to_parquet(d / "actions.parquet")
    prepare.main(["--kind", "actions", "--data", str(d), "--out", str(tmp_path / "p"), "--allow-small"])
    pdir = tmp_path / "p" / "actions"
    Xtr, ytr = pd.read_parquet(pdir / "X_train.parquet"), pd.read_parquet(pdir / "y_train.parquet")["y"]
    m = DecisionTreeRegressor(max_depth=3).fit(Xtr, ytr)
    spec = json.loads((pdir / "feature_spec.json").read_text())
    with pytest.raises(ValueError, match="differ"):
        ex.build_parity(m, ex.export_model(m, spec), spec, pdir, d)


def test_infinite_thresholds_clamped_and_json_strict(xy):
    X, y = xy
    Xn = X.copy()
    Xn[:, 3] = np.where(np.arange(N) % 2 == 0, np.nan, 1.0)  # NaN-only split candidate
    Xn[:, 0] = np.where(np.arange(N) % 2 == 0, y, np.nan)
    m = DecisionTreeRegressor(max_depth=5, random_state=0).fit(Xn, y)
    mj = ex.export_model(m, SPEC)
    text = json.dumps(mj, allow_nan=False)
    assert "Infinity" not in text and "NaN" not in text
    assert np.isfinite(mj["threshold"]).all()
    np.testing.assert_allclose(ex.predict_json(mj, Xn), m.predict(Xn), atol=1e-6)
    t = m.tree_
    t.threshold[0] = np.inf  # force an infinite threshold regardless of sklearn's choice
    if t.children_left[0] != -1:
        np.testing.assert_allclose(ex.predict_json(ex.export_model(m, SPEC), Xn), m.predict(Xn), atol=1e-6)


def test_switch_margin_strategy_only(xy):
    X, y = xy
    m = DecisionTreeRegressor(max_depth=3, random_state=0).fit(np.nan_to_num(X), y)
    assert ex.export_model(m, SPEC, y_train=y)["switchMargin"] == pytest.approx(0.07 * np.std(y))
    assert ex.export_model(m, SPEC)["switchMargin"] == 0.0
    assert ex.export_model(m, {**SPEC, "kind": "actions"}, y_train=y)["switchMargin"] == 0.0
