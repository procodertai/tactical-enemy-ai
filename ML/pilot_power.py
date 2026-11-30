"""Pilot power check: can the group-centred trials detect a delta of 5-8 reward points within the time budget?"""
import argparse
import math
import sys
from pathlib import Path

import pandas as pd

Z = 1.96 + 0.84  # two-sided alpha 0.05, power 0.8
MAX_DELTA = 10.0


def groups_needed(sd, delta):
    return math.ceil((Z * sd / delta) ** 2)


def paired_rewards(df):
    d = df[df.group_valid.fillna(False).astype(bool)]
    return d.groupby(["group_id", "chosen_action"], observed=True).reward.mean().unstack()


def pair_stats(rewards):
    """Return the SD and sample size of each pair observed in at least two groups."""
    out = {}
    for i, a in enumerate(rewards.columns):
        for b in rewards.columns[i + 1:]:
            x = (rewards[a] - rewards[b]).dropna()
            if len(x) > 1:
                out[(a, b)] = (float(x.std(ddof=1)), len(x))
    return out


def sd_diff(df):
    """Pooled paired noise over all pairs, each centred on its own mean."""
    st = pair_stats(paired_rewards(df))
    if not st:
        raise ValueError("need at least two groups sharing an option pair to estimate sd_diff")
    return (sum(sd * sd * (n - 1) for sd, n in st.values()) / sum(n - 1 for _, n in st.values())) ** 0.5


def main(argv=None):
    ap = argparse.ArgumentParser()
    ap.add_argument("--data", required=True)
    ap.add_argument("--seconds-per-group", type=float, required=True)
    ap.add_argument("--budget-hours", type=float, default=2.0)
    ap.add_argument("--out", default="Artifacts/ml-checks/pilot.txt")
    a = ap.parse_args(argv)
    if not all(math.isfinite(x) and x > 0 for x in (a.seconds_per_group, a.budget_hours)):
        ap.error("seconds per group and budget hours must be finite and positive")
    df = pd.read_parquet(a.data)
    n_groups = df.group_id.nunique()
    rewards = paired_rewards(df)
    st = pair_stats(rewards)
    multi = int((rewards.notna().sum(axis=1) >= 2).sum())
    lines = [f"collected groups {n_groups}; valid groups {len(rewards)}; valid groups with two or more options "
             f"{multi} ({multi / max(n_groups, 1):.0%} of collected groups)"]
    budget_n = int(a.budget_hours * 3600 / a.seconds_per_group)
    verdict = "STOP"
    if not st:
        lines.append("need at least two groups sharing an option pair to estimate sd_diff")
    else:
        lines.append("groups with both options, per pair:")
        for (x, y), (sd, n) in sorted(st.items()):
            share = n / n_groups
            n_pair = budget_n * share
            detectable = Z * sd / math.sqrt(n_pair) if n_pair >= 2 else math.inf
            lines.append(f"  {x}-{y}: n={n} ({share:.0%} of groups) sd_diff {sd:.2f} min detectable delta at budget {detectable:.2f}")
        x, y = max(sorted(st), key=lambda pair: st[pair][1])
        sd, n = st[x, y]
        share = n / n_groups
        n_pair = budget_n * share
        detectable = Z * sd / math.sqrt(n_pair) if n_pair >= 2 else math.inf
        lines.append(f"verdict basis: most frequent pair {x}-{y} (n={n}, share {share:.0%})")
        n5, n8 = (math.ceil(max(2, groups_needed(sd, delta)) / share) for delta in (5, 8))
        hours_for_five = n5 * a.seconds_per_group / 3600
        lines.append(f"groups for delta 5: {n5} ({hours_for_five:.2f} h)")
        lines.append(f"groups for delta 8: {n8} ({n8 * a.seconds_per_group / 3600:.2f} h)")
        lines.append(f"budget {a.budget_hours} h = {budget_n} groups; minimal detectable delta {detectable:.2f}")
        signal = any((rewards[a] - rewards[b]).dropna().ne(0).any() for a, b in st)
        if not signal:
            lines.append("no reward differences observed across the repeatedly sampled pairs")
        if signal and detectable <= MAX_DELTA and hours_for_five <= 24:
            verdict = "PASS"
    lines.append(f"verdict {verdict}")
    Path(a.out).parent.mkdir(parents=True, exist_ok=True)
    Path(a.out).write_text("\n".join(lines) + "\n")
    print("\n".join(lines))
    return 0


if __name__ == "__main__":
    sys.exit(main())
