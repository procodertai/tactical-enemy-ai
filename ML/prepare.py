"""Filter, encode and split the logged Parquet data for model search."""
import argparse
import json
import sys
from pathlib import Path

import numpy as np
import pandas as pd

from mlsearch import data

MIN_ROUNDS, MIN_STRATEGY_ROWS = 300, 2000
SEED = 20261128


def main(argv=None):
    ap = argparse.ArgumentParser()
    ap.add_argument("--kind", choices=["actions", "strategy", "trials"], required=True)
    ap.add_argument("--data", default="Artifacts/ml-data")
    ap.add_argument("--out", required=True)
    ap.add_argument("--with-bot-skill", action="store_true")
    ap.add_argument("--allow-small", action="store_true")
    ap.add_argument("--target-mode", choices=["raw", "advantage", "group"], default="raw",
                    help="group (trials only): reward minus the group mean after averaging replicates per option; out folder trials_group. advantage: y - V(s), V fit on state features only (no option one-hots); out folder <kind>_adv")
    a = ap.parse_args(argv)
    if a.target_mode == "group" and a.kind != "trials":
        sys.exit("--target-mode group applies to --kind trials only")
    try:
        df = data.load(a.kind, a.data, a.target_mode)
    except ValueError as e:  # mixed schemas, or strategy without round_outcome/round_duration_s
        sys.exit(str(e))
    if a.kind == "trials":
        print("dropped before encoding: " + ", ".join(f"{k} {v}" for k, v in df.attrs["dropped"].items()))
    rounds = df[data.GROUP[a.kind]].nunique()  # groups for trials
    small = rounds < MIN_ROUNDS or (a.kind == "strategy" and len(df) < MIN_STRATEGY_ROWS)
    if small and not a.allow_small:
        sys.exit(f"Refusing: {len(df)} rows, {rounds} rounds is below {MIN_ROUNDS} rounds"
                 + (f" / {MIN_STRATEGY_ROWS} strategy rows" if a.kind == "strategy" else "") + " (use --allow-small for smoke runs)")
    X, y, p, g, spec = data.encode(df, a.kind, a.with_bot_skill, "reward_centred" if a.target_mode == "group" else None)
    sp = data.split(g)
    test = g.isin(sp["test_rounds"]).to_numpy()
    adv = a.target_mode == "advantage"
    out = Path(a.out) / (a.kind + "_adv" if adv else a.kind + "_group" if a.target_mode == "group" else a.kind)
    out.mkdir(parents=True, exist_ok=True)
    Xtr, Xte = X[~test].reset_index(drop=True), X[test].reset_index(drop=True)
    ytr, yte = y[~test].reset_index(drop=True), y[test].reset_index(drop=True)
    Xtr.to_parquet(out / "X_train.parquet")
    Xte.to_parquet(out / "X_test.parquet")
    if adv:
        from sklearn.ensemble import HistGradientBoostingRegressor as HGB
        sc = [c for c in X.columns if not c.startswith(spec["option_column"] + "=")]
        mk = lambda: HGB(random_state=SEED)  # noqa: E731
        v_tr = np.zeros(len(ytr))
        for tr, va in sp["folds"]:  # out-of-fold V on train rows, same folds as splits.json
            v_tr[va] = mk().fit(Xtr.iloc[tr][sc], ytr.iloc[tr]).predict(Xtr.iloc[va][sc])
        v_te = mk().fit(Xtr[sc], ytr).predict(Xte[sc])
        ytr.to_frame("y").to_parquet(out / "y_raw_train.parquet")
        yte.to_frame("y").to_parquet(out / "y_raw_test.parquet")
        pd.DataFrame({"v": v_te}).to_parquet(out / "v_test.parquet")
        ytr, yte = ytr - v_tr, yte - v_te
        spec["target_mode"] = "advantage"
    ytr.to_frame("y").to_parquet(out / "y_train.parquet")
    yte.to_frame("y").to_parquet(out / "y_test.parquet")
    (1 / p[~test]).reset_index(drop=True).to_frame("w").to_parquet(out / "w_train.parquet")
    g[~test].reset_index(drop=True).to_frame("round_key").to_parquet(out / "groups_train.parquet")
    g[test].reset_index(drop=True).to_frame("round_key").to_parquet(out / "groups_test.parquet")
    spec["target_mode"] = spec.get("target_mode", a.target_mode)
    spec["smoke"] = bool(small)
    (out / "feature_spec.json").write_text(json.dumps(spec, indent=1))
    (out / "splits.json").write_text(json.dumps(sp))
    if small:
        (out / "SMOKE").write_text("below minimum data; smoke run only\n")
    explored = df.explored.astype(float).mean()
    if a.kind == "trials" and (Path(a.data) / "actions.parquet").exists():
        import shift_check
        shift_check.main(["--trials", str(Path(a.data) / "trials.parquet"), "--v1", str(Path(a.data) / "actions.parquet"),
                          "--out", str(out / "shift.txt")])
    print(f"{a.kind}: {len(df)} rows, {rounds} rounds/groups, train {int((~test).sum())} / test {int(test.sum())}, "
          f"explored share {explored:.3f}{' [SMOKE]' if small else ''}")
    print(f"option counts:\n{df[spec['option_column']].value_counts().reindex(spec['options'], fill_value=0).to_string()}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
