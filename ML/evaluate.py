"""Held-out evaluation: results table (family x {TPOT best, GridSearch best}), off-policy check, report."""
import argparse
import json
import sys
from pathlib import Path

import joblib
import numpy as np
import pandas as pd
from sklearn.base import clone
from sklearn.impute import SimpleImputer
from sklearn.metrics import mean_absolute_error, mean_squared_error
from sklearn.pipeline import Pipeline
from sklearn.utils.validation import has_fit_parameter

sys.path.insert(0, str(Path(__file__).resolve().parent))
import export_trees  # noqa: E402
from mlsearch import data, families  # noqa: E402

TREE_ESTIMATORS = {"DecisionTreeRegressor", "RandomForestRegressor", "ExtraTreesRegressor", "XGBRegressor", "LGBMRegressor"}
COLUMNS = "family source cv_rmse cv_mae test_rmse test_mae exportable ipw_used".split()
NAN_CAPABLE = {"DecisionTreeRegressor", "RandomForestRegressor", "XGBRegressor", "LGBMRegressor", "HistGradientBoostingRegressor"}


def _steps(pipe):
    return list(pipe.steps) if isinstance(pipe, Pipeline) else [("model", pipe)]


def is_exportable(pipe, spec):
    """True iff export_trees accepts the fitted object as is (so an imputer step, a non-scaler or a non-tree final step is refused)."""
    try:
        export_trees.export_model(pipe, spec)
        return True
    except Exception as e:  # any refusal or crash in the exporter means "not exportable"; keep the reason visible
        print(f"not exportable: {type(e).__name__}: {e}")
        return False


def sw(pipe, w):
    """sample_weight routed to the final step, or None if it has no such parameter."""
    last, est = _steps(pipe)[-1]
    return {f"{last}__sample_weight": w} if w is not None and has_fit_parameter(est, "sample_weight") else {}


def cv_scores(pipe, X, y, folds, w=None):
    rm, ma = [], []
    for tr, va in folds:
        m = clone(pipe)
        m.fit(X[tr], y[tr], **sw(m, None if w is None else w[tr]))
        p = m.predict(X[va])
        rm.append(mean_squared_error(y[va], p) ** 0.5)
        ma.append(mean_absolute_error(y[va], p))
    return float(np.mean(rm)), float(np.mean(ma))


def _row(family, source, cv_rmse, cv_mae, pipe, X_test, y_test, spec, ipw_used):
    p = pipe.predict(X_test)
    return {"family": family, "source": source, "cv_rmse": cv_rmse, "cv_mae": cv_mae,
            "test_rmse": float(mean_squared_error(y_test, p) ** 0.5), "test_mae": float(mean_absolute_error(y_test, p)),
            "exportable": is_exportable(pipe, spec), "ipw_used": bool(ipw_used)}


def results_table(spec, tpot_dir, grid_dir, folds, X, y, w, X_test, y_test):
    import run_tpot
    tp = run_tpot.make_tpot({}, folds)
    tp._fit_init()  # private TPOT API, relies on the pinned tpot==0.12.2; builds the pset incl. the LightGBM config; run_grid.rebuild_pipeline lacks it
    rows, models = [], {}
    sm = tpot_dir / "tpot_summary.json"
    ipw_better = sm.exists() and bool(json.loads(sm.read_text()).get("ipw_better"))
    ft = tpot_dir / "family_table.csv"
    for t in (pd.read_csv(ft).itertuples() if ft.exists() else []):
        try:
            pipe = run_tpot.rebuild(tp, t.pipeline)  # median imputer first, as in run_tpot's CV
            if type(pipe.steps[-1][1]).__name__ in NAN_CAPABLE and np.isnan(X).any():  # same rule as run_grid: no imputer needed
                try:
                    bare = Pipeline(pipe.steps[1:])
                    cv_scores(bare, X, y, folds[:1])
                    pipe = bare
                except Exception:
                    pass
            use_w = w if ipw_better and sw(pipe, w) else None
            rmse, mae = cv_scores(pipe, X, y, folds, use_w)  # same refit/weights/imputer rule for both columns
            pipe.fit(X, y, **sw(pipe, use_w))
        except Exception as e:  # one unrefittable family must not sink the table
            print(f"WARNING: skipping TPOT {t.family}: {e!r}")
            continue
        rows.append(_row(t.family, "TPOT best", rmse, mae, pipe, X_test, y_test, spec, use_w is not None))
        models[(t.family, "TPOT best")] = pipe
    best = {}
    for jj in sorted(grid_dir.glob("grid_*_best.json")):
        jf = jj.with_suffix(".joblib")
        if not (jf.exists() and jj.exists()):
            continue
        pipe, info = joblib.load(jf), json.loads(jj.read_text())
        # single-estimator only if the real pipeline has exactly one regressor, not merely a regressor as last step
        fam = type(pipe.steps[-1][1]).__name__ if families.is_single_estimator(info["pipeline"]) else "Stacked"
        if fam in best and best[fam][1]["best_cv_rmse"] <= info["best_cv_rmse"]:
            continue
        best[fam] = (pipe, info)
    for fam, (pipe, info) in best.items():
        wt = w if info.get("ipw") else None  # recorded by run_grid; the saved model was fit with these weights
        rmse, mae = cv_scores(pipe, X, y, folds, wt)
        rows.append(_row(fam, "GridSearch best", rmse, mae, pipe, X_test, y_test, spec, wt is not None))
        models[(fam, "GridSearch best")] = pipe
    return pd.DataFrame(rows, columns=COLUMNS), models


def offpolicy(model, df, X_test, y_test, spec):
    """Ties for the model's best score go to utility_choice if it is among them, else to the first tied option in enum order.
    Mean realized label (plain and self-normalized IPW) where the model's pick (argmax over available options) equals the option taken, vs utility_choice."""
    kind, col, options = spec["kind"], spec["option_column"], spec["options"]
    explored = (df.explored == True).to_numpy()  # noqa: E712 (nullable boolean)
    if kind == "actions":
        avail = np.zeros((len(df), len(options)), bool)
        for j, o in enumerate(options):
            if o == "Reload": avail[:, j] = df.avail_reload.fillna(False).to_numpy(bool)
            elif o == "Fire": avail[:, j] = df.avail_fire.fillna(False).to_numpy(bool)
            elif o == "Hold": avail[:, j] = True
            else: avail[:, j] = (df.move_action == o).to_numpy() & df.avail_move.fillna(False).to_numpy(bool)
    else:
        avail = np.stack([df[a].fillna(False).to_numpy(bool) for a in data._AVAIL], axis=1)
    score = np.full(avail.shape, -np.inf)
    for j, o in enumerate(options):
        Xo = X_test.copy()
        for c in options:
            Xo[f"{col}={c}"] = int(c == o)
        score[:, j] = model.predict(Xo.to_numpy(dtype=float))
    score = np.where(avail, score, -np.inf)
    top = score.max(axis=1, keepdims=True)
    tied = avail & (score >= top - 1e-12)
    util = df.utility_choice.astype(object).map({o: j for j, o in enumerate(options)}).fillna(-1).astype(int).to_numpy()
    taken = df[col].astype(object).map({o: j for j, o in enumerate(options)}).to_numpy()
    pick = np.where(tied[np.arange(len(df)), np.clip(util, 0, None)] & (util >= 0), util, tied.argmax(axis=1))
    y, ipw = np.asarray(y_test, float), 1 / df.propensity.to_numpy(float)

    def stat(mask):
        # plain: unweighted mean. ipw_mean_label: self-normalized inverse-propensity estimate, sum(y/p)/sum(1/p) (weights 1/propensity).
        m = mask & explored
        return {"n": int(m.sum()), "mean_realized_label": float(y[m].mean()) if m.any() else None,
                "ipw_mean_label": float((y[m] * ipw[m]).sum() / ipw[m].sum()) if m.any() else None}
    return {"explored_rows": int(explored.sum()), "model_pick_equals_taken": stat(pick == taken),
            "utility_choice_equals_taken": stat(util == taken), "all_explored_mean_label": float(y[explored].mean()) if explored.any() else None}


def pairwise_accuracy(model, X_test, y_test, groups_test, spec):
    """Share of option pairs inside held-out groups (|dy| >= 1, y and prediction averaged per group and option) that the model orders correctly.
    Strict: a tied prediction counts as wrong and is reported as n_ties. Only trials share one state per group; other kinds report not applicable."""
    if spec.get("source") != "trials":
        return {"pairwise_acc": None, "n_pairs": 0, "n_ties": 0, "note": "not applicable: groups of this kind do not share one state"}
    col = spec["option_column"]
    X = pd.DataFrame(X_test).reset_index(drop=True)
    opt = X[[f"{col}={o}" for o in spec["options"]]].to_numpy().argmax(axis=1)
    d = pd.DataFrame({"g": np.asarray(groups_test).astype(str), "o": opt, "y": np.asarray(y_test, float),
                      "p": np.asarray(model.predict(X.to_numpy(dtype=float)), float)}).groupby(["g", "o"]).mean()
    hit = n = ties = 0
    for _, grp in d.groupby(level=0):
        y, p = grp.y.to_numpy(), grp.p.to_numpy()
        dy, dp = y[:, None] - y[None, :], p[:, None] - p[None, :]
        m = np.triu(np.abs(dy) >= 1, 1)
        n += int(m.sum())
        hit += int((m & (dy * dp > 0)).sum())
        ties += int((m & (dp == 0)).sum())
    return {"pairwise_acc": hit / n if n else None, "n_pairs": n, "n_ties": ties}


def report(table, off, smoke, off_model, export_cmd=None, target_mode="raw"):
    def line(r):
        return (f"{r.family} ({r.source}): cv_rmse {r.cv_rmse:.4f}, test_rmse {r.test_rmse:.4f}, test_mae {r.test_mae:.4f}, "
                f"exportable={r.exportable}, ipw_used={r.ipw_used}")
    out = ["# Evaluation report" + (" [SMOKE: tiny synthetic run, numbers are meaningless]" if smoke else ""), "",
           f"Target mode: {target_mode}" + (" (RMSE/MAE columns are on the advantage y - V(s))" if target_mode == "advantage" else ""), ""]
    if table.empty:
        return "\n".join(out + ["No models were evaluated."])
    # Selection is by CV RMSE; the test numbers are reported, never used to choose.
    pick = lambda d: d.loc[d.cv_rmse.idxmin()]  # noqa: E731
    best = pick(table)
    out.append(f"Best overall (lowest CV RMSE): {line(best)}")
    single = table[table.family != "Stacked"]
    if not single.empty:
        out.append(f"Best single-estimator: {line(pick(single))}")
    exp = table[table.exportable]
    if exp.empty:
        out.append("Best exportable tree model: none (no row is a single tree-family estimator with at most a scaler)")
    else:
        e = pick(exp)
        out.append(f"Best exportable tree model: {line(e)}")
        out.append(f"Gap to best overall: cv_rmse {e.cv_rmse - best.cv_rmse:+.4f}, test_rmse {e.test_rmse - best.test_rmse:+.4f}")
        if export_cmd:
            out += ["", "Export the best exportable model (saved fitted on all training rows):", "```", export_cmd, "```"]
    if "pairwise_acc" in off:
        pw = off["pairwise_acc"]
        out += ["", "Pairwise accuracy (held-out groups, |dy| >= 1): " + (f"{pw:.3f} over {off['n_pairs']} pairs ({off['n_ties']} tied, counted wrong)" if pw is not None else "not applicable")]
    out += ["", f"Off-policy check (model: {off_model}):", "```", json.dumps(off, indent=1), "```"]
    return "\n".join(out) + "\n"


def main(argv=None):
    ap = argparse.ArgumentParser()
    ap.add_argument("--prep", required=True)
    ap.add_argument("--tpot", required=True)
    ap.add_argument("--grid", required=True)
    ap.add_argument("--data", default="Artifacts/ml-data")
    ap.add_argument("--out", required=True)
    a = ap.parse_args(argv)
    prep, out = Path(a.prep), Path(a.out)
    out.mkdir(parents=True, exist_ok=True)
    spec = json.loads((prep / "feature_spec.json").read_text())
    folds = [(np.array(tr), np.array(va)) for tr, va in json.loads((prep / "splits.json").read_text())["folds"]]
    rd = lambda n: pd.read_parquet(prep / n)  # noqa: E731
    X, X_test = rd("X_train.parquet").to_numpy(dtype=float), rd("X_test.parquet")
    y, y_test = rd("y_train.parquet").y.to_numpy(), rd("y_test.parquet").y.to_numpy()
    w = rd("w_train.parquet").w.to_numpy()
    smoke = (prep / "SMOKE").exists()
    table, models = results_table(spec, Path(a.tpot), Path(a.grid), folds, X, y, w, X_test.to_numpy(dtype=float), y_test)
    table.to_csv(out / "results.csv", index=False)
    off, off_model, export_cmd = {"note": "no models"}, None, None
    if not table.empty:
        b = table.loc[table.cv_rmse.idxmin()]
        joblib.dump(models[(b.family, b.source)], out / "best_overall.joblib")
        exp = table[table.exportable]
        if not exp.empty:
            e = exp.loc[exp.cv_rmse.idxmin()]
            joblib.dump(models[(e.family, e.source)], out / "best_exportable.joblib")
            export_cmd = f"python ML/export_trees.py --model {out / 'best_exportable.joblib'} --prep {prep} --data {a.data}"
        off_model = f"{b.family} / {b.source}"
        src = spec.get("source", spec["kind"])  # trials specs say kind=actions but load trials.parquet
        df = data.load(src, a.data, spec.get("target_mode", "raw"))
        sp = json.loads((prep / "splits.json").read_text())
        df = df[df[data.GROUP[src]].astype(str).isin(sp["test_rounds"])].reset_index(drop=True)
        if len(df) != len(X_test):
            sys.exit(f"held-out rows in {a.data} ({len(df)}) do not match {prep}/X_test ({len(X_test)}): data changed since prepare.py")
        raw = prep / "y_raw_test.parquet"  # advantage prep: realized labels are the raw ones
        off = offpolicy(_Wrap(models[(b.family, b.source)]), df, X_test, pd.read_parquet(raw)["y"].to_numpy() if raw.exists() else y_test, spec)
        gt = prep / "groups_test.parquet"
        if gt.exists():
            pw = pairwise_accuracy(_Wrap(models[(b.family, b.source)]), X_test, y_test, pd.read_parquet(gt).round_key, spec)
            off.update(pairwise_acc=pw["pairwise_acc"], n_pairs=pw["n_pairs"], n_ties=pw["n_ties"])
    off.update(smoke=smoke, model=off_model)
    (out / "offpolicy.json").write_text(json.dumps(off, indent=1))
    (out / "report.md").write_text(report(table, off, smoke, off_model, export_cmd, spec.get("target_mode", "raw")))
    print(table.to_string(index=False))
    if export_cmd:
        print(export_cmd)
    return 0


class _Wrap:
    def __init__(self, m):
        self.predict = m.predict


if __name__ == "__main__":
    sys.exit(main())
