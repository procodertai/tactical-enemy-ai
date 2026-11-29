import json
import sys
from pathlib import Path

import numpy as np
import pandas as pd

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import run_tpot  # noqa: E402
from mlsearch import families  # noqa: E402

# literals captured from a real TPOT 0.12.2 run
RF = "RandomForestRegressor(input_matrix, RandomForestRegressor__bootstrap=True, RandomForestRegressor__max_features=0.4, RandomForestRegressor__min_samples_leaf=1, RandomForestRegressor__min_samples_split=5, RandomForestRegressor__n_estimators=100)"
XGB = "XGBRegressor(MinMaxScaler(input_matrix), XGBRegressor__max_depth=3)"  # shape as TPOT emits it (preprocessor nested)
KNN = "KNeighborsRegressor(MaxAbsScaler(input_matrix), KNeighborsRegressor__n_neighbors=72, KNeighborsRegressor__p=1, KNeighborsRegressor__weights=distance)"
DT_PCA = "DecisionTreeRegressor(PCA(input_matrix, PCA__iterated_power=6, PCA__svd_solver=randomized), DecisionTreeRegressor__max_depth=2, DecisionTreeRegressor__min_samples_leaf=12, DecisionTreeRegressor__min_samples_split=4)"
STACK = "AdaBoostRegressor(RidgeCV(input_matrix), AdaBoostRegressor__learning_rate=1.0, AdaBoostRegressor__loss=exponential, AdaBoostRegressor__n_estimators=100)"
STACK2 = "XGBRegressor(RobustScaler(RidgeCV(input_matrix)), XGBRegressor__max_depth=3)"


def test_family_of_known_strings():
    assert families.family_of(RF) == "RandomForestRegressor"
    assert families.family_of(XGB) == "XGBRegressor"
    assert families.family_of(DT_PCA) == "DecisionTreeRegressor"
    assert families.family_of(STACK) == families.family_of(STACK2) == "Stacked"
    assert families.is_single_estimator(DT_PCA) and not families.is_single_estimator(STACK)


def test_config_is_superset_with_lightgbm():
    from tpot.config import regressor_config_dict
    cfg = families.full_config()
    assert set(regressor_config_dict) <= set(cfg) and "lightgbm.LGBMRegressor" in cfg
    assert "LGBMRegressor" in families.regressor_names()
    assert families.family_of("LGBMRegressor(input_matrix, LGBMRegressor__n_estimators=100)") == "LGBMRegressor"


def test_family_table_and_single_estimator_pick():
    ev = pd.DataFrame({"pipeline": [STACK, KNN, RF, XGB, RF], "cv_rmse": [1.0, 3.0, 2.5, 2.0, 2.6]})
    t = families.family_table(ev)
    assert list(t.family) == ["Stacked", "XGBRegressor", "RandomForestRegressor", "KNeighborsRegressor"]
    assert t.set_index("family").n_evaluated["RandomForestRegressor"] == 2
    assert families.best_single(ev).pipeline == XGB
    assert families.top_tree_family(t).family == "XGBRegressor"


def test_tpot_smoke_runs(tmp_path):
    rng = np.random.default_rng(0)
    n = 200
    X = pd.DataFrame(rng.normal(size=(n, 4)), columns=list("abcd"))
    X.loc[::9, "b"] = np.nan
    X.loc[::9, "b"] = np.nan
    y = X.a * 2 + rng.normal(scale=0.1, size=n)
    prep = tmp_path / "prep" / "actions"
    prep.mkdir(parents=True)
    X.to_parquet(prep / "X_train.parquet")
    y.to_frame("y").to_parquet(prep / "y_train.parquet")
    pd.Series(rng.uniform(1, 2, n)).to_frame("w").to_parquet(prep / "w_train.parquet")
    idx = np.arange(n)
    folds = [[idx[idx % 3 != k].tolist(), idx[idx % 3 == k].tolist()] for k in range(3)]
    (prep / "splits.json").write_text(json.dumps({"test_rounds": [], "folds": folds}))
    out = tmp_path / "out"
    run_tpot.main(["--prep", str(prep), "--out", str(out), "--minutes", "1", "--cu-per-hour", "1", "--budget-cu", "1", "--smoke"])
    d = out / "actions"
    for f in "tpot_evaluated.csv tpot_best_overall.py tpot_best_single.py family_table.csv tpot_summary.json".split():
        assert (d / f).stat().st_size > 0, f
    s = json.loads((d / "tpot_summary.json").read_text())
    assert s["winner_cv_rmse_plain"] is not None and s["winner_cv_rmse_ipw"] is not None and s["final"]
