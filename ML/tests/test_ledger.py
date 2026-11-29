import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from mlsearch import ledger  # noqa: E402


def test_remaining_holds_across_launches(tmp_path):
    p = tmp_path / "cu_ledger.csv"
    assert ledger.remaining("grid", p) == 55.0
    ledger.append(p, "cpu", "grid", "actions", "winner", 20)
    ledger.append(p, "gpu", "grid", "strategy", "tree", 10.5)
    ledger.append(p, "cpu", "tpot", "actions", "", 3)
    assert ledger.remaining("grid", p) == 24.5 and ledger.remaining("tpot", p) == 22.0 and ledger.remaining("smoke", p) == 7.0
    assert ledger.remaining("grid", p, "actions", "winner") == 44.5  # a resume may re-spend its own earlier share
    ledger.append(p, "cpu", "grid", "x", "winner", 100)
    assert ledger.remaining("grid", p) == 0.0


def test_record_total_appends_only_the_new_part(tmp_path):
    p = tmp_path / "l.csv"
    assert ledger.record_total(p, "cpu", "grid", "actions", "winner", 4.0) == 4.0
    assert ledger.record_total(p, "cpu", "grid", "actions", "winner", 6.5) == 2.5  # cumulative done.json value after a resume
    assert ledger.spent("grid", p) == 6.5
