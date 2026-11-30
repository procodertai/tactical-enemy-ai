"""CU ledger on Drive (last-light-ml/cu_ledger.csv): per-bucket remaining CU that holds across launches and notebooks."""
import csv
import time
from pathlib import Path

COLUMNS = "time notebook step kind target cu_spent".split()
BUCKETS = {"tpot": 25.0, "grid": 55.0, "smoke": 7.0}  # the ~10 CU reserve is never in a bucket


def _rows(path):
    p = Path(path)
    return list(csv.DictReader(p.open())) if p.exists() else []


def spent(step, ledger_path, kind=None, target=None):
    return sum(float(r["cu_spent"]) for r in _rows(ledger_path)
               if r["step"] == step and kind in (None, r["kind"]) and target in (None, r["target"]))


def remaining(bucket, ledger_path, kind=None, target=None):
    """Bucket CU left. With kind/target, add back what that same launch already spent (a resume's --budget-cu is cumulative)."""
    left = BUCKETS[bucket] - spent(bucket, ledger_path)
    if kind is not None:
        left += spent(bucket, ledger_path, kind, target or "")
    return max(0.0, left)


def append(ledger_path, notebook, step, kind, target, cu_spent):
    p = Path(ledger_path)
    new = not p.exists()
    with p.open("a", newline="") as f:
        w = csv.writer(f)
        if new:
            w.writerow(COLUMNS)
        w.writerow([time.strftime("%Y-%m-%dT%H:%M:%S"), notebook, step, kind, target, f"{cu_spent:.4f}"])


def record_total(ledger_path, notebook, step, kind, target, total_cu):
    """Append the part of a launch's cumulative spend (e.g. done.json spent_cu) not yet in the ledger; returns it."""
    delta = max(0.0, total_cu - spent(step, ledger_path, kind, target))
    append(ledger_path, notebook, step, kind, target, delta)
    return delta
