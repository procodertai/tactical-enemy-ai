"""Run TPOT unrestricted on prepared data and write the pipeline log and family table."""
import argparse
import json
import sys
import time
from pathlib import Path

import numpy as np
import pandas as pd
from sklearn.base import clone
from sklearn.metrics import mean_squared_error

from mlsearch import families

SEED = 20261128


def make_tpot(a_kwargs, folds):
    from tpot import TPOTRegressor
    return TPOTRegressor(cv=folds, scoring="neg_root_mean_squared_error", config_dict=families.full_config(), n_jobs=-1, random_state=SEED, verbosity=2, max_eval_time_mins=2, **a_kwargs)


def rebuild(tpot, pipeline_str):
    """Sklearn pipeline for a TPOT string, flattened behind a per-fold median imputer (X may hold NaN)."""
    from deap import creator
    from tpot.export_utils import set_param_recursive
    from sklearn.impute import SimpleImputer
    from sklearn.pipeline import make_pipeline
    pipe = tpot._toolbox.compile(expr=creator.Individual.from_string(pipeline_str, tpot._pset))
    set_param_recursive(pipe.steps, "random_state", tpot.random_state)
    return make_pipeline(SimpleImputer(strategy="median"), *[s for _, s in pipe.steps])


def cv_rmse(pipe, X, y, folds, w=None):
    errs = []
    for tr, va in folds:
        m = clone(pipe)
        kw = {f"{m.steps[-1][0]}__sample_weight": w[tr]} if w is not None else {}
        m.fit(X[tr], y[tr], **kw)
        errs.append(mean_squared_error(y[va], m.predict(X[va])) ** 0.5)
    return float(np.mean(errs))


def export_code(tpot, pipeline_str, rmse):
    from deap import creator
    from tpot.export_utils import export_pipeline
    ind = creator.Individual.from_string(pipeline_str, tpot._pset)
    return export_pipeline(ind, tpot.operators, tpot._pset, tpot._imputed, -rmse, tpot.random_state)


def evaluated_frame(tpot):
    rows = [(k, v["internal_cv_score"]) for k, v in tpot.evaluated_individuals_.items()]
    df = pd.DataFrame(rows, columns=["pipeline", "score"])
    df = df[np.isfinite(df.score)]  # failed pipelines score -inf
    return df.assign(cv_rmse=-df.score).drop(columns="score").sort_values("cv_rmse").reset_index(drop=True)


def main(argv=None):
    ap = argparse.ArgumentParser()
    ap.add_argument("--prep", required=True, help="<prepare out>/<kind>")
    ap.add_argument("--out", required=True)
    ap.add_argument("--minutes", type=float, required=True)
    ap.add_argument("--cu-per-hour", type=float, required=True)
    ap.add_argument("--budget-cu", type=float, required=True)
    ap.add_argument("--smoke", action="store_true")
    a = ap.parse_args(argv)
    prep = Path(a.prep)
    out = Path(a.out) / prep.name
    out.mkdir(parents=True, exist_ok=True)
    X = pd.read_parquet(prep / "X_train.parquet").to_numpy(dtype=float)
    y = pd.read_parquet(prep / "y_train.parquet").y.to_numpy()
    w = pd.read_parquet(prep / "w_train.parquet").w.to_numpy()
    folds = [(np.array(tr), np.array(va)) for tr, va in json.loads((prep / "splits.json").read_text())["folds"]]
    trials = (prep / "feature_spec.json").exists() and json.loads((prep / "feature_spec.json").read_text()).get("source") == "trials"  # sample_weight undoes oversampling: always on
    smoke = a.smoke or (prep / "SMOKE").exists()

    if not a.smoke:
        sample_min = max(1.0, a.minutes * 0.01)
        t0 = time.time()
        make_tpot(dict(max_time_mins=sample_min, population_size=20), folds).fit(X, y)
        wall = time.time() - t0
        # overshoot past the time limit (pipelines finishing after it) is a fixed cost, not proportional to the budget
        est = a.cu_per_hour * (a.minutes + max(0.0, wall - sample_min * 60) / 60) / 60
        print(f"timing run {wall:.0f}s; estimated full run {est:.2f} CU (budget {a.budget_cu})")
        if est > a.budget_cu:
            sys.exit(f"Aborting: estimated {est:.2f} CU exceeds budget {a.budget_cu} CU")

    ckpt = out / "checkpoints"
    prev = out / "tpot_evaluated.csv"
    old = pd.read_csv(prev) if prev.exists() else None  # a rerun keeps the log of the interrupted run (budget restarts)
    base = dict(population_size=8 if a.smoke else 100, periodic_checkpoint_folder=str(ckpt), warm_start=True)
    tpot = make_tpot(base, folds)
    start, chunk, ev = time.time(), 0, None
    # Chunked warm-start fits: the evaluated log is on disk after every chunk, so a disconnect loses at most one chunk.
    while True:
        left = a.minutes - (time.time() - start) / 60
        if chunk >= (2 if a.smoke else 10**9) or (chunk and left <= 0):
            break
        tpot.set_params(generations=1 if a.smoke else 2, max_time_mins=None if a.smoke else max(left, 0.1))
        tpot.fit(X, y)  # plain scoring; weights are compared after the run
        chunk += 1
        ev = evaluated_frame(tpot)
        if old is not None:
            ev = pd.concat([ev, old]).sort_values("cv_rmse").drop_duplicates("pipeline").reset_index(drop=True)
        ev.to_csv(out / "tpot_evaluated.csv", index=False)
        families.family_table(ev).to_csv(out / "family_table.csv", index=False)
        (out / "tpot_summary.json").write_text(json.dumps({"final": False, "chunks_done": chunk, "best_so_far": ev.iloc[0].pipeline,
                                                          "best_cv_rmse_so_far": ev.iloc[0].cv_rmse, "n_evaluated": len(ev)}, indent=1))

    table = families.family_table(ev)
    best, single = ev.iloc[0], families.best_single(ev)
    (out / "tpot_best_overall.py").write_text(export_code(tpot, best.pipeline, best.cv_rmse))
    (out / "tpot_best_single.py").write_text(export_code(tpot, single.pipeline, single.cv_rmse))
    tree = families.top_tree_family(table)
    # plain vs IPW for the same pipeline reported as winner, rebuilt from its string (not fitted_pipeline_)
    pipe = rebuild(tpot, best.pipeline)
    plain = cv_rmse(pipe, X, y, folds)  # raises if the winner cannot be refit
    ipw, ipw_error = None, None
    try:
        ipw = cv_rmse(pipe, X, y, folds, w)
    except Exception as e:  # final step may not accept sample_weight
        ipw_error = repr(e)
    summary = {
        "final": True, "smoke": smoke, "winner": best.pipeline, "winner_cv_rmse": best.cv_rmse,
        "winner_family": families.family_of(best.pipeline),
        "best_single_pipeline": single.pipeline, "best_single_cv_rmse": single.cv_rmse,
        "top_tree_family": None if tree is None else tree.family,
        "top_tree_pipeline": None if tree is None else tree.pipeline,
        "top_tree_cv_rmse": None if tree is None else tree.best_cv_rmse,
        "winner_cv_rmse_plain": plain, "winner_cv_rmse_ipw": ipw,
        "ipw_better": bool(ipw is not None and (trials or ipw < plain)),
        "ipw_weighted_step": pipe.steps[-1][0], "ipw_error": ipw_error, "n_evaluated": len(ev), "chunks": chunk,
    }
    (out / "tpot_summary.json").write_text(json.dumps(summary, indent=1))
    print(json.dumps(summary, indent=1))
    return 0


if __name__ == "__main__":
    sys.exit(main())
