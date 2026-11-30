"""Distribution-shift check between trial states and the v1 play states: KS per numeric feature, share difference per binary one."""
import argparse
import sys
from pathlib import Path

import pandas as pd
from scipy.stats import ks_2samp

sys.path.insert(0, str(Path(__file__).resolve().parent))
from mlsearch import data  # noqa: E402

KS_MAX, SHARE_MAX = 0.2, 0.15


def shift(trials, v1):
    """Rows (feature, kind, stat) for every shared state feature over the threshold; trial-artefact features are skipped."""
    flagged = []
    for name, typ, _ in data.FEATURES["actions"]:
        if typ not in ("numeric", "binary") or name in data.EXCLUDE_ACTION_FEATURES or name not in trials or name not in v1:
            continue
        a, b = trials[name].astype(float).dropna(), v1[name].astype(float).dropna()
        if a.empty or b.empty:
            continue
        if typ == "binary":
            d = float(a.mean() - b.mean())
            if abs(d) > SHARE_MAX:
                flagged.append((name, "share", d))
        else:
            d = float(ks_2samp(a, b).statistic)
            if d > KS_MAX:
                flagged.append((name, "KS D", d))
    return flagged


def main(argv=None):
    ap = argparse.ArgumentParser()
    ap.add_argument("--trials", required=True)
    ap.add_argument("--v1", required=True)
    ap.add_argument("--out", default="Artifacts/ml-checks/shift.txt")
    a = ap.parse_args(argv)
    trials, v1 = pd.read_parquet(a.trials), pd.read_parquet(a.v1)
    v1 = v1[(v1.player_control == "bot") & (v1.ai_mode == "Explore")]  # same rows prepare keeps for actions
    flagged = shift(trials, v1)
    lines = [f"shift check: {len(trials)} trial rows vs {len(v1)} v1 action rows (KS D > {KS_MAX} or |share diff| > {SHARE_MAX})"]
    lines += [f"{n}: {k} = {d:+.3f}" for n, k, d in flagged] or ["no feature over the thresholds"]
    Path(a.out).parent.mkdir(parents=True, exist_ok=True)
    Path(a.out).write_text("\n".join(lines) + "\n")
    print("\n".join(lines))
    if flagged:
        print(f"WARN: {len(flagged)} state feature(s) shifted between trials and v1 play; trials may not represent play states")
    return 0


if __name__ == "__main__":
    sys.exit(main())
