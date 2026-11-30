import sys
from pathlib import Path

import numpy as np
import pandas as pd

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from fit_situations import fit  # noqa: E402


def frame(with_support=True):
    rng = np.random.default_rng(1)
    n = 200
    choice = rng.choice(["fire", "move", "takecover", "fallback", "support"], n, p=[.5, .3, .08, .06, .06])
    if not with_support:
        choice[choice == "support"] = "fire"
    return pd.DataFrame({
        "health01": rng.random(n), "ammo": rng.integers(0, 30, n), "reserve": rng.integers(0, 90, n),
        "contact_distance": np.where(rng.random(n) < .2, np.nan, rng.random(n) * 30),
        "sees_player": rng.random(n) < .5, "has_contact": rng.random(n) < .6,
        "alive_teammates": rng.integers(0, 4, n), "bot_skill": rng.choice(["Pro", "Casual"], n),
        "bot_goal": rng.choice(["a", "b"], n), "current_play": rng.choice(["Freestyle", "PinAndFlank"], n),
        "role": rng.choice(["Scout", "Pinner"], n), "avail_reload": rng.random(n) < .05,
        "utility_choice": choice, "commit_age_s": np.where(rng.random(n) < .3, np.nan, 0.0)})


def strata(sits):
    return pd.Series([s["stratum"] for s in sits])


def test_quota_shares():
    sits, missing = fit(frame(), 1000, 1)
    sh = strata(sits).value_counts(normalize=True)
    assert len(sits) == 1000 and not missing
    for s in ["reload", "takecover", "fallback", "support"]:
        assert sh[s] >= 0.10 - 1e-9


def test_weights_reconstruct_empirical():
    df = frame()
    sits, _ = fit(df, 2000, 1)
    w = pd.DataFrame(sits).groupby("stratum").weight.sum()
    w = w / w.sum()
    from fit_situations import _stratum
    emp = _stratum(df[df.commit_age_s.isna() | (df.commit_age_s < 0.2)]).value_counts(normalize=True)
    assert (w - emp).abs().max() < 0.02


def test_missing_stratum_reported():
    sits, missing = fit(frame(with_support=False), 500, 1)
    assert "support" in missing and "support" not in set(strata(sits))


def test_deterministic_and_no_nan():
    a, _ = fit(frame(), 300, 7)
    b, _ = fit(frame(), 300, 7)
    assert a == b
    assert all(s["contact_distance"] == s["contact_distance"] for s in a)


def test_int_fields_are_int():
    df = frame()
    df["ammo"] = df.ammo.astype(float)
    df.loc[:20, "ammo"] = np.nan
    sits, _ = fit(df, 500, 3)
    assert any(s["ammo"] == -1 for s in sits)
    for s in sits:
        for k in ("ammo", "reserve", "alive_teammates"):
            assert type(s[k]) is int
        assert type(s["sees_player"]) is bool and type(s["health01"]) is float


def test_play_and_role_from_same_row():
    df = frame()
    # make play determine role so a mismatched pairing would be visible
    df["role"] = np.where(df.current_play == "Freestyle", "Scout", "Pinner")
    sits, _ = fit(df, 400, 5)
    for s in sits:
        assert type(s["current_play"]) is str and type(s["role"]) is str
        assert s["role"] == ("Scout" if s["current_play"] == "Freestyle" else "Pinner")
