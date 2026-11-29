"""Bootstrap realistic trial starting situations from the v1 action data.

Output is read by C# JsonUtility, so missing floats are written as -1 (never null).
"""
import argparse
import json
from pathlib import Path

import numpy as np
import pandas as pd

FIELDS = ["health01", "ammo", "reserve", "contact_distance", "sees_player", "has_contact",
          "alive_teammates", "bot_skill", "bot_goal", "current_play", "role"]
INT_FIELDS = {"ammo", "reserve", "alive_teammates"}
RARE = ["takecover", "fallback", "support"]
QUOTA = 0.10


def _stratum(df):
    s = pd.Series("base", index=df.index)
    s[df.avail_reload.fillna(False).astype(bool)] = "reload"
    choice = df.utility_choice.astype(str).str.lower()
    for r in RARE:
        s[choice == r] = r  # rare choice wins over reload so strata stay exclusive
    return s


def fit(df, n, seed):
    """Return (situations, missing_strata). Strata with no source rows are omitted."""
    starts = df[df.commit_age_s.isna() | (df.commit_age_s < 0.2)].copy()
    starts["stratum"] = _stratum(starts)
    share = starts.stratum.value_counts(normalize=True)
    order = ["base", "reload"] + RARE
    missing = [s for s in order if s not in share.index]
    present = [s for s in order if s in share.index]
    quota = {s: QUOTA for s in present if s != "base"}
    quota["base"] = 1 - sum(quota.values())
    if "base" not in share.index:  # no base rows: spread the base quota over the others
        del quota["base"]
        quota = {s: q / sum(quota.values()) for s, q in quota.items()}
    counts = {s: int(round(q * n)) for s, q in quota.items()}
    counts[max(counts, key=counts.get)] += n - sum(counts.values())
    rng = np.random.default_rng(seed)
    out = []
    for s in present:
        rows = starts[starts.stratum == s]
        picks = rows.iloc[rng.integers(0, len(rows), counts[s])]
        w = float(share[s] / quota[s])
        for rec in picks[FIELDS].to_dict("records"):
            for k, v in rec.items():
                if k in INT_FIELDS:
                    rec[k] = -1 if pd.isna(v) else int(v)
                elif k in ("bot_skill", "bot_goal", "current_play", "role"):
                    rec[k] = "" if pd.isna(v) else str(v)
                elif isinstance(v, (bool, np.bool_)):
                    rec[k] = bool(v)
                else:
                    rec[k] = -1.0 if pd.isna(v) else float(v)  # JsonUtility has no null
            rec.update(stratum=s, weight=w)
            out.append(rec)
    out = [out[i] for i in rng.permutation(len(out))]
    return out, missing


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--data", default="Artifacts/ml-data")
    ap.add_argument("--out", default="Artifacts/ml-data/trial_situations.json")
    ap.add_argument("--n", type=int, default=5000)
    ap.add_argument("--seed", type=int, default=20261129)
    a = ap.parse_args()
    src = Path(a.data) / "actions.parquet"
    sits, missing = fit(pd.read_parquet(src), a.n, a.seed)
    Path(a.out).write_text(json.dumps(
        {"version": 1, "source": str(src), "missing_strata": missing, "situations": sits}))
    print(f"wrote {len(sits)} situations to {a.out}; missing strata: {missing}")
    print(pd.Series([s["stratum"] for s in sits]).value_counts().to_string())


if __name__ == "__main__":
    main()
