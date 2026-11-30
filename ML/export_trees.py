"""Export a fitted tree model to the flat JSON the C# evaluator reads, plus a parity file.

Traversal rule (C#): NaN -> missingLeft ? left : right, else x <= threshold ? left : right (float32).
left/right are absolute indices into the concatenated node arrays (-1 at leaves); treeStart[t] is tree t's root.
"""
import argparse
import json
import sys
import warnings
from pathlib import Path

import numpy as np
import pandas as pd
from sklearn.ensemble import ExtraTreesRegressor, RandomForestRegressor
from sklearn.pipeline import Pipeline
from sklearn.preprocessing import MaxAbsScaler, MinMaxScaler, RobustScaler, StandardScaler
from sklearn.tree import DecisionTreeRegressor

sys.path.insert(0, str(Path(__file__).resolve().parent))
import convert_logs as cl  # noqa: E402
from mlsearch import data  # noqa: E402

SCALERS = (StandardScaler, MinMaxScaler, RobustScaler, MaxAbsScaler)
F32 = np.float32
FMAX = float(np.finfo(F32).max)
STEM = {"actions": "action", "strategy": "strategy"}
MAX_PARITY_ROWS, PARITY_TOL = 1000, 1e-4


def f32_le(t):
    """Largest float32 <= t, so that for float32 x: x <= result  <=>  x <= t."""
    f = F32(t)
    return float(np.nextafter(f, F32(-np.inf)) if float(f) > t else f)


def f32_lt(t):
    """Largest float32 < t, so that for float32 x: x <= result  <=>  x < t."""
    f = F32(t)
    return float(np.nextafter(f, F32(-np.inf)) if float(f) >= t else f)


class Trees:
    """Accumulates trees (local node lists) into the concatenated flat arrays."""

    def __init__(self):
        self.a = {k: [] for k in "feature threshold left right missingLeft value".split()}
        self.treeStart = []

    def add(self, feature, threshold, left, right, missing_left, value):
        o = len(self.a["feature"])
        self.treeStart.append(o)
        leaf = [f < 0 for f in feature]
        self.a["feature"] += [int(f) for f in feature]
        self.a["threshold"] += [0.0 if l else float(np.clip(t, -FMAX, FMAX)) for l, t in zip(leaf, threshold)]  # clamp +-inf: not valid JSON
        self.a["left"] += [-1 if l else int(c) + o for l, c in zip(leaf, left)]
        self.a["right"] += [-1 if l else int(c) + o for l, c in zip(leaf, right)]
        self.a["missingLeft"] += [bool(m) for m in missing_left]
        self.a["value"] += [float(v) if l else 0.0 for l, v in zip(leaf, value)]


def _affine(pre, n):
    """Per-feature (a, b) with scaled = a*raw + b, probed from the fitted scaler chain; refuses anything but scalers."""
    for name, step in pre:
        if not isinstance(step, SCALERS):
            raise ValueError(f"cannot export: preprocessing step '{name}' ({type(step).__name__}) is not a supported scaler "
                             "(StandardScaler, MinMaxScaler, RobustScaler, MaxAbsScaler)")
    if not pre:
        return np.ones(n), np.zeros(n)
    chain = Pipeline(pre)
    with warnings.catch_warnings():
        warnings.simplefilter("ignore")
        b = chain.transform(np.zeros((1, n)))[0]
        a = chain.transform(np.ones((1, n)))[0] - b
    if not (a > 0).all():
        raise ValueError("cannot export: scaler with non-positive scale")
    return a, b


def _sk_tree(t, feat_map):
    leaf = t.children_left == -1
    return (np.where(leaf, -1, t.feature), t.threshold, t.children_left, t.children_right,
            t.missing_go_to_left.astype(bool), t.value[:, 0, 0])


def _xgb_trees(est, out, a, b, objective="reg:squarederror"):
    booster = est.get_booster()
    cfg = json.loads(booster.save_config())["learner"]
    obj = cfg["objective"]["name"]
    if obj != objective:
        raise ValueError(f"cannot export: XGBoost objective '{obj}' (expected {objective})")
    if cfg["gradient_booster"]["name"] != "gbtree":
        raise ValueError(f"cannot export: XGBoost booster '{cfg['gradient_booster']['name']}' (only gbtree)")
    if int(cfg["learner_model_param"].get("num_target", 1)) != 1:
        raise ValueError("cannot export: XGBoost multi-target model")
    if est.enable_categorical or "c" in (booster.feature_types or []):
        raise ValueError("cannot export: XGBoost categorical splits")
    names = booster.feature_names or [f"f{i}" for i in range(est.n_features_in_)]
    index = {n: i for i, n in enumerate(names)}
    for dump in booster.get_dump(dump_format="json"):
        nodes = {}

        def walk(n):
            nodes[n["nodeid"]] = n
            for c in n.get("children", []):
                walk(c)
        walk(json.loads(dump))
        ids = sorted(nodes)
        pos = {i: k for k, i in enumerate(ids)}
        F, T, L, R, M, V = [], [], [], [], [], []
        for i in ids:
            n = nodes[i]
            if "leaf" in n:
                F.append(-1); T.append(0); L.append(0); R.append(0); M.append(False); V.append(n["leaf"])
            else:
                f = index[n["split"]]
                F.append(f); L.append(pos[n["yes"]]); R.append(pos[n["no"]]); M.append(n["missing"] == n["yes"]); V.append(0)
                # shortcut: hist cuts are data values, so scaler-mapped ties can flip by 1 ulp; main() refuses on parity > 1e-4
                T.append(f32_lt((float(F32(n["split_condition"])) - b[f]) / a[f]))  # xgboost: x < t
        out.add(F, T, L, R, M, V)
    return "sum", float(cfg["learner_model_param"]["base_score"])


def _lgbm_trees(est, out, a, b):
    dump = est.booster_.dump_model()
    obj = dump.get("objective", "").split()[0] if dump.get("objective") else ""
    if obj != "regression":
        raise ValueError(f"cannot export: LightGBM objective '{dump.get('objective')}' (only regression)")
    if dump.get("average_output"):
        raise ValueError("cannot export: LightGBM boosting_type rf (average_output)")
    if dump.get("num_tree_per_iteration", 1) != 1:
        raise ValueError("cannot export: LightGBM multi-output model")
    for info in dump["tree_info"]:
        F, T, L, R, M, V = [], [], [], [], [], []

        def walk(n):
            k = len(F)
            if "leaf_value" in n:
                F.append(-1); T.append(0); L.append(0); R.append(0); M.append(False); V.append(n["leaf_value"])
                return k
            if n["decision_type"] != "<=":
                raise ValueError(f"cannot export: LightGBM decision_type '{n['decision_type']}' (categorical splits)")
            f, t = n["split_feature"], (n["threshold"] - b[n["split_feature"]]) / a[n["split_feature"]]
            mt = n["missing_type"]
            if mt == "Zero":
                raise ValueError("cannot export: LightGBM missing_type 'Zero' (zero_as_missing)")
            # missing_type None converts NaN to 0.0 before comparing
            ml = bool(n["default_left"]) if mt == "NaN" else (0.0 <= n["threshold"])
            F.append(f); T.append(f32_le(t)); L.append(0); R.append(0); M.append(ml); V.append(0)
            L[k] = walk(n["left_child"])
            R[k] = walk(n["right_child"])
            return k
        walk(info["tree_structure"])
        out.add(F, T, L, R, M, V)
    return "sum", 0.0  # LightGBM folds the init score into the first tree


def export_model(model, spec, use_in_game=True, y_train=None):
    steps = list(model.steps) if isinstance(model, Pipeline) else [("model", model)]
    est, pre = steps[-1][1], steps[:-1]
    n = len(spec["features"])
    a, b = _affine(pre, n)
    out = Trees()
    if isinstance(est, (DecisionTreeRegressor, RandomForestRegressor, ExtraTreesRegressor)):
        if est.n_outputs_ != 1:
            raise ValueError("cannot export: multi-output model")
        trees = [est] if isinstance(est, DecisionTreeRegressor) else est.estimators_
        for e in trees:
            F, T, L, R, M, V = _sk_tree(e.tree_, None)
            T = [f32_le((t - b[f]) / a[f]) if f >= 0 else 0.0 for f, t in zip(F, T)]
            out.add(F, T, L, R, M, V)
        model_type, base = ("sum" if isinstance(est, DecisionTreeRegressor) else "mean"), 0.0
    elif type(est).__name__ == "XGBRegressor":
        model_type, base = _xgb_trees(est, out, a, b)
    elif type(est).__name__ == "XGBRanker" and spec["kind"] == "actions":
        model_type, base = _xgb_trees(est, out, a, b, objective="rank:pairwise")
    elif type(est).__name__ == "LGBMRegressor":
        model_type, base = _lgbm_trees(est, out, a, b)
    else:
        raise ValueError(f"cannot export: estimator {type(est).__name__} is not a supported tree model")
    if out.a["feature"] and max(out.a["feature"]) >= n:
        raise ValueError("cannot export: model uses more features than feature_spec lists")
    feats = spec["features"]
    ordinal = next((f["categories"] for f in feats if f["type"] == "ordinal"), [])
    kind = STEM[spec["kind"]]
    # Play-switch hysteresis in prediction units (strategy only; the C# default 0 means no margin).
    margin = 0.07 * float(np.std(np.asarray(y_train, dtype=np.float64))) if kind == "strategy" and y_train is not None and len(y_train) else 0.0
    return {
        "kind": kind, "target": spec["target"], "useInGame": bool(use_in_game), "modelType": model_type, "baseScore": base, "switchMargin": margin,
        "featureName": [f["name"] for f in feats], "featureSource": [f["source"] for f in feats],
        "featureType": [f["type"] for f in feats], "featureCategory": [f.get("category", "") for f in feats],
        "ordinalCategories": "|".join(ordinal),
        "options": list(spec["options"]), "optionColumn": spec["option_column"],
        "treeStart": out.treeStart, **out.a,
    }


def predict_json(model_json, X):
    """Reference evaluator mirroring the C# traversal (float32 compare, NaN routed by missingLeft)."""
    X = np.asarray(X, dtype=F32)
    feat = np.asarray(model_json["feature"])
    thr = np.asarray(model_json["threshold"], dtype=F32)
    left, right = np.asarray(model_json["left"]), np.asarray(model_json["right"])
    ml = np.asarray(model_json["missingLeft"], dtype=bool)
    val = np.asarray(model_json["value"], dtype=np.float64)
    starts = model_json["treeStart"]
    total = np.zeros(len(X))
    rows = np.arange(len(X))
    for s in starts:
        idx = np.full(len(X), s)
        while True:
            f = feat[idx]
            live = f >= 0
            if not live.any():
                break
            x = X[rows, np.where(live, f, 0)]
            go_left = np.where(np.isnan(x), ml[idx], x <= thr[idx])
            idx = np.where(live, np.where(go_left, left[idx], right[idx]), idx)
        total += val[idx]
    if model_json["modelType"] == "mean":
        total /= len(starts)
    return total + model_json["baseScore"]


def _cell(v):
    if v is None or v is pd.NA or (isinstance(v, float) and np.isnan(v)):
        return ""
    if isinstance(v, (bool, np.bool_)):
        return "1" if v else "0"
    if isinstance(v, (float, np.floating)):
        return str(int(v)) if float(v).is_integer() and abs(v) < 1e15 else repr(float(v))
    return str(v)


def build_parity(model, model_json, spec, prep_dir, data_dir):
    prep = Path(prep_dir)
    X = pd.read_parquet(prep / "X_test.parquet")
    splits = json.loads((prep / "splits.json").read_text())
    src = spec.get("source", spec["kind"])  # trials specs say kind=actions but load trials.parquet
    df = data.load(src, data_dir, spec.get("target_mode", "raw"))
    df = df[df[data.GROUP[src]].astype(str).isin(splits["test_rounds"])].reset_index(drop=True)
    if len(df) != len(X):
        raise ValueError(f"raw test rows ({len(df)}) do not match X_test ({len(X)}); re-run prepare.py on the same data")
    with warnings.catch_warnings():
        warnings.simplefilter("ignore")
        pred = np.asarray(model.predict(X), dtype=float)
    # guard on every held-out row; only the written file is subsampled
    err = float(np.max(np.abs(predict_json(model_json, X.to_numpy()) - pred))) if len(X) else 0.0
    if not err <= PARITY_TOL:
        raise ValueError(f"exported trees differ from the model by {err:.3g} (> {PARITY_TOL}) on the held-out rows")
    if len(X) > MAX_PARITY_ROWS:
        pick = np.sort(np.random.default_rng(data.SEED).choice(len(X), MAX_PARITY_ROWS, replace=False))
        X, df, pred = X.iloc[pick].reset_index(drop=True), df.iloc[pick].reset_index(drop=True), pred[pick]
    cols = cl.COLUMNS[src]
    cells = [_cell(v) for row in df[cols].astype(object).itertuples(index=False) for v in row]
    enc = X.to_numpy(dtype=F32)
    return {"columns": cols, "rows": cells, "rowCount": len(X), "encodedText": ["NaN" if np.isnan(v) else str(v) for v in enc.ravel()],
            "prediction": pred.tolist()}


def main(argv=None):
    ap = argparse.ArgumentParser()
    ap.add_argument("--model", required=True)
    ap.add_argument("--prep", required=True)
    ap.add_argument("--data", default="Artifacts/ml-data")
    ap.add_argument("--out", default="Assets/TacticalGame/Resources/ML")
    ap.add_argument("--use-in-game", default="true", choices=["true", "false"])
    a = ap.parse_args(argv)
    import joblib
    spec = json.loads((Path(a.prep) / "feature_spec.json").read_text())
    model = joblib.load(a.model)
    try:
        ytr = pd.read_parquet(Path(a.prep) / "y_train.parquet")["y"].to_numpy()
        raw = Path(a.prep) / "y_raw_train.parquet"  # advantage prep: margin keeps raw-label units
        if raw.exists():
            ytr = pd.read_parquet(raw)["y"].to_numpy()
        mj = export_model(model, spec, a.use_in_game == "true", ytr)
        pj = build_parity(model, mj, spec, a.prep, a.data)
    except ValueError as e:
        sys.exit(str(e))
    out = Path(a.out)
    out.mkdir(parents=True, exist_ok=True)
    (out / f"{mj['kind']}_model.json").write_text(json.dumps(mj, allow_nan=False))
    (out / f"{mj['kind']}_parity.json").write_text(json.dumps(pj, allow_nan=False))
    print(f"{mj['kind']}: {len(mj['treeStart'])} trees, {len(mj['feature'])} nodes, {pj['rowCount']} parity rows, useInGame={mj['useInGame']}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
