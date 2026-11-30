"""Group TPOT pipeline strings by their final estimator."""
import re
from functools import lru_cache

import pandas as pd

TREE_FAMILIES = ["DecisionTreeRegressor", "RandomForestRegressor", "XGBRegressor", "LGBMRegressor"]


def full_config():
    """TPOT's complete default regressor config plus LightGBM (absent from 0.12.2): extends the search space, never restricts it."""
    from tpot.config import regressor_config_dict
    cfg = dict(regressor_config_dict)
    cfg["lightgbm.LGBMRegressor"] = {
        "n_estimators": [100], "num_leaves": [8, 16, 31, 63, 127], "max_depth": [-1, 3, 5, 8, 12],
        "learning_rate": [1e-3, 1e-2, 1e-1, 0.5, 1.0], "min_child_samples": [5, 10, 20, 50],
        "subsample": [0.5, 0.75, 1.0], "colsample_bytree": [0.5, 0.75, 1.0],
        "reg_alpha": [0.0, 0.1, 1.0, 10.0], "reg_lambda": [0.0, 0.1, 1.0, 10.0], "verbose": [-1], "n_jobs": [1],
    }
    return cfg


@lru_cache(maxsize=1)
def regressor_names():
    """TPOT operators (default regressor config) whose class is an sklearn regressor; the rest are transformers."""
    from importlib import import_module

    from sklearn.base import RegressorMixin
    names = set()
    for path in full_config():
        mod, _, cls = path.rpartition(".")
        try:
            if issubclass(getattr(import_module(mod), cls), RegressorMixin):
                names.add(cls)
        except Exception:  # optional dependency missing (e.g. lightgbm): not in the search space either
            pass
    return frozenset(names)


def _regressors(pipeline_str):
    return [n for n in re.findall(r"(\w+)\(", pipeline_str) if n in regressor_names()]


def is_single_estimator(pipeline_str):
    return len(_regressors(pipeline_str)) == 1


def family_of(pipeline_str):
    regs = _regressors(pipeline_str)
    # TPOT strings are outermost-first, so regs[0] is the final (root) estimator
    return regs[0] if len(regs) == 1 else "Stacked"


def family_table(evaluated):
    """evaluated: columns pipeline, cv_rmse. One row per family with its best pipeline."""
    df = evaluated.assign(family=evaluated.pipeline.map(family_of))
    best = df.sort_values("cv_rmse").groupby("family", sort=False).first()
    out = pd.DataFrame({"best_cv_rmse": best.cv_rmse, "pipeline": best.pipeline, "n_evaluated": df.groupby("family").size()})
    return out.reset_index().sort_values("best_cv_rmse").reset_index(drop=True)[["family", "best_cv_rmse", "pipeline", "n_evaluated"]]


def best_single(evaluated):
    s = evaluated[evaluated.pipeline.map(is_single_estimator)]
    return s.loc[s.cv_rmse.idxmin()]


def top_tree_family(table):
    t = table[table.family.isin(TREE_FAMILIES)]
    return None if t.empty else t.iloc[0]
