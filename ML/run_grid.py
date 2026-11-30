"""GridSearchCV refinement of TPOT's winner / top tree family, in checkpointed chunks with a CU budget guard."""
import argparse
import importlib
import json
import math
import os
import sys
import time
from pathlib import Path

import joblib
import numpy as np
import pandas as pd
from sklearn.impute import SimpleImputer
from sklearn.model_selection import GridSearchCV
from sklearn.pipeline import Pipeline
from sklearn.utils.validation import has_fit_parameter

from mlsearch import budget, families, grids

SEED = 20261128
NAN_OK = {"DecisionTreeRegressor", "RandomForestRegressor", "XGBRegressor", "LGBMRegressor", "HistGradientBoostingRegressor"}  # sklearn 1.5.2
SAFETY = 1.3  # timing-sample cost multiplier
now = time.time


def rebuild_pipeline(pipeline_str):
    """TPOT string -> sklearn Pipeline via TPOT's own pset/toolbox. Fallback: bare final estimator with defaults."""
    try:
        from deap import creator
        from tpot import TPOTRegressor
        t = TPOTRegressor(random_state=SEED, config_dict=families.full_config())  # same space TPOT ran with (incl. LightGBM)
        t._fit_init()
        from tpot.export_utils import set_param_recursive
        pipe = t._toolbox.compile(expr=creator.Individual.from_string(pipeline_str, t._pset))
        set_param_recursive(pipe.steps, "random_state", SEED)  # as run_tpot.rebuild does: reproducible grid CV and refit
        return pipe, None
    except Exception as e:
        pipe = bare_pipeline(pipeline_str.split("(", 1)[0].strip())
        return pipe, f"rebuild failed ({e!r}); final-estimator grid with no preprocessing"


def bare_pipeline(name):
    """Single-step Pipeline of the named full_config regressor with library defaults plus random_state."""
    path = next((k for k in families.full_config() if k.rsplit(".", 1)[-1] == name), None)
    if path is None:
        sys.exit(f"cannot rebuild: unknown estimator {name}")
    mod, cls = path.rsplit(".", 1)
    est = getattr(importlib.import_module(mod), cls)()
    if "random_state" in est.get_params():
        est.set_params(random_state=SEED)
    return Pipeline([(name.lower(), est)])


def atomic(path, write):
    tmp = path.with_name(path.name + ".tmp")
    write(tmp)
    os.replace(tmp, path)


def fit_chunk(est, combos, X, y, folds, fit_params, n_jobs):
    """combos use unprefixed final-estimator parameter names."""
    last = est.steps[-1][0]
    gs = GridSearchCV(est, [{f"{last}__{k}": [v] for k, v in c.items()} for c in combos], cv=folds,
                      scoring="neg_root_mean_squared_error", refit=False, n_jobs=n_jobs, error_score="raise")
    gs.fit(X, y, **fit_params)
    r = gs.cv_results_
    return pd.DataFrame({"params": [json.dumps(c) for c in combos], "cv_rmse": -r["mean_test_score"],
                         "cv_rmse_std": r["std_test_score"], "fit_time": r["mean_fit_time"]})


def guarded(state, combos):
    """fit_chunk, with the one CPU retry for a failed LightGBM GPU build."""
    args = (state["est"], combos, state["X"], state["y"], state["folds"], state["fit_params"], state["n_jobs"])
    try:
        return fit_chunk(*args)
    except Exception as e:
        if state["lgbm_device"] != "gpu":
            raise
        state["lgbm_device"] = f"cpu (gpu build failed: {e})"
        state["est"].set_params(**{f"{state['last']}__device": "cpu"})
        state["n_jobs"] = -1
        print(f"WARNING: LightGBM GPU build failed ({e}); retrying on CPU with all cores. Run LGBM grids on the CPU notebook instead.")
        return fit_chunk(*args[:-1], -1)


def time_sample(state, combos):
    t0 = now()
    guarded(state, combos)
    return now() - t0


def main(argv=None):
    ap = argparse.ArgumentParser()
    ap.add_argument("--prep", required=True)
    ap.add_argument("--tpot", default=None, help="TPOT dir; optional only with --target family")
    ap.add_argument("--out", required=True)
    ap.add_argument("--target", choices=["winner", "tree", "family"], required=True)
    ap.add_argument("--family", default=None, help="regressor name from families.full_config(); required for --target family")
    ap.add_argument("--device", choices=["cpu", "cuda"], default="cpu")
    ap.add_argument("--cu-per-hour", type=float, required=True)
    ap.add_argument("--budget-cu", type=float, required=True)
    ap.add_argument("--chunk-size", type=int, default=50)
    ap.add_argument("--ipw", choices=["auto", "on", "off"], default="auto")
    ap.add_argument("--max-combos", type=int, default=None, help="extra cap on the number of combinations")
    ap.add_argument("--target-frac", type=float, default=0.8, help="size the grid to this fraction of --budget-cu")
    ap.add_argument("--sample-max", type=int, default=40, help="cap on the timing sample (1%% of a huge grid is too slow to time)")
    a = ap.parse_args(argv)
    if a.max_combos is not None and a.max_combos < 1:
        ap.error("--max-combos must be positive")
    prep = Path(a.prep)
    out = Path(a.out) / prep.name
    if a.tpot is None and a.target != "family":
        sys.exit(f"--target {a.target} needs --tpot")
    summ = json.loads((Path(a.tpot) / "tpot_summary.json").read_text()) if a.tpot else {}  # empty: ipw off, smoke false

    if a.target == "family":
        if not a.family:
            sys.exit("--target family needs --family NAME")
        pipe_str = f"{a.family}(input_matrix)"
    elif a.target == "tree":
        tf = summ.get("top_tree_family")
        if tf is None or tf in summ["winner"]:
            print(f"Skipping --target tree: " + ("no tree family was evaluated" if tf is None
                  else f"TPOT's winner already is or contains {tf}; use --target winner"))
            return 0
        pipe_str = summ["top_tree_pipeline"]
    else:
        pipe_str = summ["winner"]

    X = pd.read_parquet(prep / "X_train.parquet").to_numpy(dtype=float)
    y = pd.read_parquet(prep / "y_train.parquet").y.to_numpy()
    w = pd.read_parquet(prep / "w_train.parquet").w.to_numpy()
    folds = [(np.array(tr), np.array(va)) for tr, va in json.loads((prep / "splits.json").read_text())["folds"]]

    pipe, rebuild_note = (bare_pipeline(a.family), None) if a.target == "family" else rebuild_pipeline(pipe_str)
    last, final = pipe.steps[-1]
    family = type(final).__name__
    info = {"target": a.target, "pipeline": pipe_str, "family": family, "rebuild_note": rebuild_note, "device": a.device,
            "smoke": bool(summ.get("smoke")), "imputer": False}
    # a lone NaN-native estimator stays imputer-free so the deployed model is exportable; stacks and others need the imputer
    if np.isnan(X).any() and not (family in NAN_OK and len(pipe.steps) == 1):  # TPOT imputes internally before fitting, so its CV scores assume imputed data; fit the imputer inside each fold
        pipe = Pipeline([("simpleimputer", SimpleImputer(strategy="median"))] + pipe.steps)
        info["imputer"] = True
    trials = (prep / "feature_spec.json").exists() and json.loads((prep / "feature_spec.json").read_text()).get("source") == "trials"  # sample_weight undoes oversampling: always on
    use_w = (trials or {"on": True, "off": False, "auto": bool(summ.get("ipw_better"))}[a.ipw]) and has_fit_parameter(final, "sample_weight")
    if a.ipw == "on" and not use_w:
        print(f"note: --ipw on ignored; {family} has no sample_weight")
    info["ipw"] = use_w
    fit_params = {f"{last}__sample_weight": w} if use_w else {}

    state = {"est": pipe, "X": X, "y": y, "folds": folds, "fit_params": fit_params, "last": last, "lgbm_device": None,
             "n_jobs": 1 if a.device == "cuda" else -1}
    if family == "XGBRegressor" and a.device == "cuda":
        pipe.set_params(**{f"{last}__device": "cuda", f"{last}__tree_method": "hist"})
    elif family == "LGBMRegressor":
        pipe.set_params(**{f"{last}__verbose": -1})
        if a.device == "cuda":
            pipe.set_params(**{f"{last}__device": "gpu"})
            state["lgbm_device"] = "gpu"

    params = final.get_params()
    wide = grids.wide_grid(family, params)
    tag = a.family.lower() if a.target == "family" else a.target
    out_f = lambda n: out / f"grid_{tag}_{n}"  # noqa: E731
    done_f, csv_f = out_f("done.json"), out_f("results.csv")
    if done_f.exists():
        st = json.loads(done_f.read_text())
        if st["chunk_size"] != a.chunk_size:
            sys.exit(f"{done_f} was made with --chunk-size {st['chunk_size']}; use the same value or delete it")
        grid, spc, sample_cu = st["grid"], st["seconds_per_combo"], st["sample_cu"]
    else:
        n_wide = grids.size(wide)
        print(f"{a.target}: {family} wide grid has {n_wide} combinations x {len(folds)} folds = {n_wide * len(folds)} fits")
        picks = grids.stratified_sample(wide, min(max(3, math.ceil(n_wide * 0.01)), a.sample_max), SEED)
        secs = time_sample(state, picks)
        spc, sample_cu = secs / len(picks) * SAFETY, a.cu_per_hour * secs / 3600
        print(f"timed {len(picks)} combinations in {secs:.1f}s ({spc:.2f}s/combo incl. safety x{SAFETY}); wide grid would cost "
              f"{budget.estimate_cu(spc * n_wide, 1, a.cu_per_hour):.2f} CU")
        remaining_cu = a.budget_cu * a.target_frac - sample_cu
        grid, notes = grids.fit_to_budget(wide, spc, a.cu_per_hour, remaining_cu, grids.PRIORITY.get(family), params, a.max_combos)
        if a.max_combos is not None:
            combo_cost = budget.estimate_cu(spc, 1, a.cu_per_hour)
            combo_limit = a.max_combos
            if combo_cost > 0:
                combo_limit = min(combo_limit, max(1, int(remaining_cu / combo_cost)))
            if grids.size(grid) > combo_limit:
                grid = grids.cap_combinations(grid, combo_limit, params, SEED)
                notes.append(f"sampled {grids.size(grid)} whole combinations to fit the cap")
        est = budget.estimate_cu(spc * grids.size(grid), 1, a.cu_per_hour)
        print(f"final grid: {grids.size(grid)} combinations x {len(folds)} folds = {grids.size(grid) * len(folds)} fits; "
              f"estimated {est:.2f} CU (budget {a.budget_cu}); thinned: {'; '.join(notes) or 'nothing'}")
        budget.check(est + sample_cu, a.budget_cu)
    chunk_list = grids.chunks(grid, a.chunk_size, SEED)
    total = sum(map(len, chunk_list))
    out.mkdir(parents=True, exist_ok=True)

    def chunk_f(cid):
        return out_f(f"chunk_{cid}.csv")

    done, fit_s, fit_n = [], 0.0, 0
    for cid in range(len(chunk_list)):  # chunk files are the truth; a torn or missing one counts as not done. Spend lives in them too.
        try:
            c = pd.read_csv(chunk_f(cid))
            if len(c) == len(chunk_list[cid]):
                done.append(cid)
                fit_s, fit_n = fit_s + float(c.elapsed_s.iloc[0]), fit_n + len(c)
        except Exception:
            pass
    spent = sample_cu + a.cu_per_hour * fit_s / 3600
    if done_f.exists():
        print(f"resuming: {len(done)}/{len(chunk_list)} chunks done, {spent:.2f} CU spent so far")

    def save():
        atomic(done_f, lambda t: t.write_text(json.dumps({
            "grid": grid, "chunk_size": a.chunk_size, "n_chunks": len(chunk_list), "total": total, "done": done,
            "spent_cu": spent, "sample_cu": sample_cu, "seconds_per_combo": spc})))
    save()
    for cid, combos in enumerate(chunk_list):
        if cid in done:
            continue
        per = fit_s / fit_n if fit_n else spc
        nxt = a.cu_per_hour * per * len(combos) / 3600
        if spent + nxt > a.budget_cu:
            print(f"Stopping before chunk {cid}: spent {spent:.2f} + next ~{nxt:.2f} CU > budget {a.budget_cu}. "
                  f"{len(done)}/{len(chunk_list)} chunks done; resume with a larger --budget-cu.")
            return 2
        t0 = now()
        res = guarded(state, combos)
        el = now() - t0
        res = res.assign(chunk=cid, elapsed_s=el)
        atomic(chunk_f(cid), lambda t: res.to_csv(t, index=False))  # chunk results and its spend land in one atomic step
        done.append(cid)
        spent += a.cu_per_hour * el / 3600
        fit_s, fit_n = fit_s + el, fit_n + len(combos)
        save()
        print(f"chunk {cid + 1}/{len(chunk_list)} done; spent {spent:.2f} CU")

    res = pd.concat([pd.read_csv(chunk_f(c)) for c in range(len(chunk_list))], ignore_index=True)
    atomic(csv_f, lambda t: res.to_csv(t, index=False))
    best = res.loc[res.cv_rmse.idxmin()]
    bp = json.loads(best.params)
    pipe.set_params(**{f"{last}__{k}": v for k, v in bp.items()}).fit(X, y, **fit_params)
    joblib.dump(pipe, out / f"grid_{tag}_best.joblib")
    info.update(best_params=bp, top5=res.nsmallest(5, 'cv_rmse')[['params', 'cv_rmse']].to_dict('records'), spent_cu=spent, thinned=grid, best_cv_rmse=float(best.cv_rmse), n_combinations=total, lgbm_device=state["lgbm_device"],
                tpot_cv_rmse=summ["winner_cv_rmse"] if a.target == "winner" else summ.get("top_tree_cv_rmse") if a.target == "tree" else None)
    (out / f"grid_{tag}_best.json").write_text(json.dumps(info, indent=1))
    print(json.dumps(info, indent=1))
    return 0


if __name__ == "__main__":
    try:
        sys.exit(main())
    except budget.BudgetExceeded as e:
        sys.exit(f"Aborting: {e}")
