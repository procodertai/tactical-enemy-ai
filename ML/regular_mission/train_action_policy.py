"""Train a conservative action ranker for the regular mission controller.

The saved Substation split chooses the model and gate. Rail Depot is read only
for final scoring after selection. The raw table provides a free-running
Utility rollout for each comparison and the squad outcome components.
"""
import argparse
import hashlib
import json
import sys
from pathlib import Path

import numpy as np
import pandas as pd
from sklearn.ensemble import RandomForestRegressor
from sklearn.tree import DecisionTreeRegressor

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from export_trees import export_model, predict_json  # noqa: E402

SEED = 812500
ROLES = ("Unassigned", "Attacker", "Flanker", "Support")
ACTIONS = ("Reload", "Fire", "Hold", "Investigate", "TakeCover", "Flank", "FallBack", "Support")
MARGINS = (4, 6, 8, 12, 16, 20, 24, 30)
MAX_OVERRIDE_SHARE = 0.50
MIN_OVERRIDES = 12
MIN_PER_OVERRIDE_ACTION = 6
CONTACT_AGE_LIMIT = 3.25
COMMIT_SECONDS = 3.0


def read_data(data_dir):
    dataset = data_dir / "mission-action-trials.parquet"
    raw = data_dir / "mission-action-raw.parquet"
    spec_file = data_dir / "feature-spec.json"
    trials = pd.read_parquet(dataset)
    baseline = pd.read_parquet(raw)
    baseline = baseline.loc[baseline.rollout_mode.eq("utility")].set_index("group_id", verify_integrity=True)
    spec = json.loads(spec_file.read_text(encoding="utf-8"))
    if tuple(spec["availability_by_action"]) != ACTIONS or spec["categorical_inputs"] != ["role", "chosen_action"]:
        raise ValueError("The input schema does not match the mission controller.")
    if not trials.split.isin(["train", "validation", "transfer"]).all():
        raise ValueError("Unexpected split.")
    if (trials["map"].eq("RailDepot") != trials.split.eq("transfer")).any():
        raise ValueError("Rail Depot must remain a separate transfer test.")
    if trials.groupby("encounter_id").split.nunique().gt(1).any():
        raise ValueError("Replicates of an encounter cross the train/test boundary.")
    if trials.duplicated(["group_id", "chosen_action"]).any():
        raise ValueError("Repeated group/action pair.")
    if not trials.group_id.isin(baseline.index).all():
        raise ValueError("A matched Utility baseline is missing.")
    if not (trials.groupby("group_id").chosen_action.nunique() >= 2).all():
        raise ValueError("A group lacks a meaningful action choice.")

    trials["squad_reward"] = squad_reward(trials)
    baseline["squad_reward"] = squad_reward(baseline)
    trials["squad_reward_centred"] = trials.squad_reward - trials.groupby("group_id").squad_reward.transform("mean")
    tables = {"trials": dataset, "raw_utility_replays": raw, "feature_spec": spec_file}
    return trials, baseline, spec, {k: hashlib.sha256(path.read_bytes()).hexdigest() for k, path in tables.items()}


def squad_reward(frame):
    return (frame.player_damage_taken - 0.5 * frame.squad_damage_taken - 50 * frame.guards_died
            - 15 * frame.terminals_completed + 100 * frame.end_reason.eq("player_died")
            - 100 * frame.end_reason.eq("player_extracted"))


def feature_schema(spec):
    features = [{"name": c, "source": c, "type": "numeric"} for c in spec["numeric_inputs"]]
    for source, categories in (("role", ROLES), ("chosen_action", ACTIONS)):
        features.extend({"name": f"{source}={c}", "source": source, "type": "onehot", "category": c} for c in categories)
    return features


def encode(frame, features):
    columns = []
    for name, categories in (("role", ROLES), ("chosen_action", ACTIONS)):
        if not frame[name].isin(categories).all():
            raise ValueError(f"Unsupported {name} value.")
    for f in features:
        values = frame[f["source"]]
        if f["type"] == "onehot":
            values = values.eq(f["category"])
        elif f["source"] in ("visible_distance", "contact_age_s"):
            values = values.fillna(-1)
        columns.append(values.to_numpy(dtype=np.float32))
    values = np.column_stack(columns)
    if not np.isfinite(values).all():
        raise ValueError("The feature matrix contains unsupported values.")
    return values


def masks(frame):
    return sum(frame["avail_" + action.lower()] * (1 << i) for i, action in enumerate(ACTIONS))


def supported(frame, train_masks):
    return (frame.has_known_target.eq(1) & frame.alive_teammates.eq(2) &
            frame.can_move.eq(1) & frame.weapon_range.eq(19) &
            frame.capacity.eq(6) & frame.ammo.ge(1) & frame.reserve.eq(24) &
            frame.cover_ready.eq(1) & frame.flank_ready.eq(1) &
            frame.retreat_ready.eq(1) & frame.support_ready.eq(1) &
            frame.at_tactical_position.eq(0) & frame.forced.eq(0) &
            frame.settling_after_defense.eq(0) & frame.shot_blocked.eq(0) &
            frame.role.ne("Unassigned") & frame.health01.ge(.38) & frame.ammo.le(6) &
            frame.contact_age_s.between(0, CONTACT_AGE_LIMIT) & masks(frame).isin(train_masks))


def replay_table(part, baseline, predictions, train_masks):
    frame = part.assign(score=np.asarray(predictions, dtype=np.float32),
                        utility=part.chosen_action.eq(part.utility_choice),
                        order=part.chosen_action.map(dict(zip(ACTIONS, range(len(ACTIONS))))))
    reference = frame.loc[frame.utility].set_index("group_id", verify_integrity=True)
    if len(reference) != frame.group_id.nunique():
        raise ValueError("Missing committed Utility action.")
    chosen = (
        frame.sort_values(["score", "utility", "order"], ascending=[False, False, True], kind="stable")
        .drop_duplicates("group_id").set_index("group_id").reindex(reference.index)
    )
    natural = baseline.reindex(chosen.index)
    columns = {"eligible": supported(reference, train_masks), "disagrees": ~chosen.utility,
               "gain": chosen.score - reference.score}
    for name in ("squad_reward", "action_reward", "guards_died", "terminals_completed",
                 "squad_damage_taken", "player_damage_taken"):
        columns[name] = chosen[name] - natural[name]
    columns["encounter_id"] = chosen.encounter_id
    columns["chosen_action"] = chosen.chosen_action
    return pd.DataFrame(columns, index=chosen.index)


def replay_summary(replay, margin):
    applied = replay.eligible & replay.disagrees & replay.gain.gt(margin)
    deltas = replay.squad_reward.where(applied, 0)
    per_layout = deltas.groupby(replay.encounter_id).mean().to_numpy()
    draw = np.random.default_rng(SEED).choice(per_layout, size=(3000, len(per_layout)), replace=True).mean(axis=1)
    return {
        "matched_starts": int(len(applied)),
        "eligible_starts": int(replay.eligible.sum()),
        "overrides": int(applied.sum()),
        "override_share": float(applied.mean()),
        "team_reward_delta": float(deltas.mean()),
        "team_reward_ci_low": float(np.quantile(draw, .025)),
        "team_reward_ci_high": float(np.quantile(draw, .975)),
        "focal_reward_delta": float(replay.action_reward.where(applied, 0).mean()),
        "guard_deaths_delta": int(replay.guards_died.where(applied, 0).sum()),
        "additional_terminals_delta": int(replay.terminals_completed.where(applied, 0).sum()),
        "squad_damage_taken_delta": float(replay.squad_damage_taken.where(applied, 0).mean()),
        "player_damage_taken_delta": float(replay.player_damage_taken.where(applied, 0).mean()),
        "wins": int(deltas.gt(0).sum()),
        "losses": int(deltas.lt(0).sum()),
        "ties": int(deltas.eq(0).sum()),
        "override_actions": {str(k): int(v) for k, v in replay.loc[applied, "chosen_action"].value_counts().items()},
    }


def fit_and_calibrate(train, validation, baseline, features, train_masks):
    x_train, x_validation = encode(train, features), encode(validation, features)
    weights = 1 / train.groupby("group_id").chosen_action.transform("size")
    least_risk = []
    table = []
    for target in ("squad_reward_centred", "reward_centred"):
        for name, estimator in (
            ("shallow_tree", DecisionTreeRegressor(max_depth=5, min_samples_leaf=12, random_state=SEED)),
            ("random_forest", RandomForestRegressor(n_estimators=112, max_depth=6, min_samples_leaf=9, random_state=SEED, n_jobs=1)),
        ):
            estimator.fit(x_train, train[target], sample_weight=weights)
            replay = replay_table(validation, baseline, estimator.predict(x_validation), train_masks)
            for margin in MARGINS:
                row = replay_summary(replay, margin)
                breadth = sum(count >= MIN_PER_OVERRIDE_ACTION for count in row["override_actions"].values())
                row.update(model=name, target=target, minimumGain=margin, supported_override_choices=breadth)
                table.append(row)
                if (row["guard_deaths_delta"] <= 0 and row["additional_terminals_delta"] <= 0 and
                        row["team_reward_ci_low"] > 0 and row["overrides"] >= MIN_OVERRIDES and
                        row["override_share"] <= MAX_OVERRIDE_SHARE):
                    least_risk.append((row, estimator))
    # A team-centered policy has to demonstrate more than one kind of learned
    # choice in the validation encounters to be eligible for deployment.
    broad = [p for p in least_risk if p[0]["target"] == "squad_reward_centred"
             and p[0]["supported_override_choices"] >= 2]
    if not broad:
        raise ValueError("No team-centered model with multiple supported choices passed Substation validation.")
    objective = lambda p: (p[0]["team_reward_ci_low"], -p[0]["override_share"])
    selected, model = max(broad, key=objective)
    family_comparison = {
        name: max([p for p in least_risk if p[0]["model"] == name], key=objective)
        for name in ("shallow_tree", "random_forest") if any(p[0]["model"] == name for p in least_risk)
    }
    return selected, model, table, family_comparison


def model_document(model, features, selection, hashes, train_masks):
    spec = {"features": features, "kind": "actions", "option_column": "chosen_action",
            "options": ACTIONS, "target": selection["target"]}
    return export_model(model, spec) | {
        "kind": "mission_action",
        "minimumGain": selection["minimumGain"],
        "commitSeconds": COMMIT_SECONDS,
        "contactAgeLimit": CONTACT_AGE_LIMIT,
        "supportedMasks": train_masks,
        "sourceHashes": hashes,
    }


def parity_document(document, model, features, test):
    # Cover all rows in the Python parity audit, but keep the Unity fixture small.
    matrix = encode(test, features)
    prediction = model.predict(matrix)
    max_error = float(np.abs(prediction - predict_json(document, matrix)).max())
    if max_error > 1e-4:
        raise ValueError(f"Python/export parity failed ({max_error}).")
    fixture = (test.assign(missing_contact=test.contact_age_s.isna())
               .groupby(["chosen_action", "missing_contact", "role"], group_keys=False).head(2))
    columns = list(dict.fromkeys(f["source"] for f in features))
    entries = fixture[columns].fillna("").astype(str).to_numpy()
    matrix = encode(fixture, features)
    scores = model.predict(matrix)
    rows = [
        {"id": f"{g}:{a}", "cells": row.tolist(), "encoded": x.tolist(), "prediction": float(p)}
        for g, a, row, x, p in zip(fixture.group_id, fixture.chosen_action, entries, matrix, scores)
    ]
    return {"featureNames": document["featureName"], "columns": columns, "rows": rows}, max_error


def write_json(path, obj, indent=None, newline="\n"):
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(json.dumps(obj, allow_nan=False, indent=indent, separators=None if indent else (",", ":")) + "\n",
                    encoding="utf-8", newline=newline)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--data", type=Path, required=True, help="Folder containing both Parquet files and feature-spec.json")
    parser.add_argument("--output", type=Path, required=True, help="Unity Resources/ML output folder")
    parser.add_argument("--report", type=Path, required=True, help="Training/validation/transfer report JSON path")
    args = parser.parse_args()

    data, baseline, spec, hashes = read_data(args.data)
    features = feature_schema(spec)
    train = data.loc[data.split.eq("train")]
    validation = data.loc[data.split.eq("validation")]
    train_masks = sorted(int(m) for m in masks(train).unique())
    selection, model, candidates, family_comparison = fit_and_calibrate(train, validation, baseline, features, train_masks)
    # Evaluate the transfer map only once the estimator and margin are frozen.
    test = data.loc[data.split.eq("transfer")]
    x_test = encode(test, features)
    transfer = replay_summary(replay_table(test, baseline, model.predict(x_test), train_masks), selection["minimumGain"])
    families = {name: {"validation": row,
                       "transfer": replay_summary(replay_table(test, baseline, est.predict(x_test), train_masks),
                                                  row["minimumGain"])}
                for name, (row, est) in family_comparison.items()}
    document = model_document(model, features, selection, hashes, train_masks)
    parity, export_error = parity_document(document, model, features, pd.concat([train, validation, test]))
    # Preserve the validated Resource bytes and their hashes across operating systems.
    write_json(args.output / "mission_action_model.json", document, newline="\r\n")
    write_json(args.output / "mission_action_parity.json", parity, newline="\r\n")
    write_json(args.report, {
        "dataset_hashes": hashes,
        "train_groups": train.group_id.nunique(),
        "validation": selection,
        "transfer": transfer,
        "parity_rows": len(parity["rows"]),
        "python_export_max_error": export_error,
        "tested_validation_candidates": candidates,
        "family_comparison": families,
    }, indent=2)
    print(json.dumps({"validation": selection, "transfer": transfer, "export_max_error": export_error}, indent=2))


if __name__ == "__main__":
    main()
