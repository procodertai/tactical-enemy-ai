"""Evaluate saved Last Light policies on fixed, paired Unity scenarios."""

import argparse
from collections import Counter
import csv
from datetime import datetime, timezone
import json
from pathlib import Path
from types import SimpleNamespace

import numpy as np
from sb3_contrib import MaskablePPO
import torch

from run import ACTIONS, MAPS, ROOT, UnityConnection, append_row


UPDATES = (0, 32, 64, 96, 128)
OUTCOMES = {"Extracted": "escaped", "PlayerDefeated": "defeated",
            "Horizon": "timed_out", "MissionTimeout": "timed_out"}


def read_json(path):
    return json.loads(path.read_text(encoding="utf-8"))


def checkpoints(run, manifest):
    return {
        role: {
            update: {
                "path": str(Path(manifest[f"{role}_model"]) if update == 0 else
                            run / f"update-{update:03d}" / f"{role}_ppo.zip"),
                "steps": (manifest["initial_training_steps"][role] if update == 0 else
                          read_json(run / f"update-{update:03d}" / "summary.json")["total_training_steps"][role]),
            }
            for update in UPDATES
        }
        for role in ACTIONS
    }


def episode(connection, policies, seed, slot, *, ppo_guards):
    expected_guards = ppo_guards if policies["guard"] is not None else 0
    guard_decisions = Counter()
    connection._send("reset", seed=seed, guard=slot, ruleBasedPlayer=policies["player"] is None,
                     utilityGuard=expected_guards == 0, squadPpo=expected_guards == 3)
    while True:
        message = connection._receive()
        if message["kind"] == "episode_end":
            attached = set(message.get("ppoGuards") or [])
            if len(attached) != expected_guards or not set(guard_decisions) <= attached:
                raise RuntimeError(f"Expected {expected_guards} PPO guards, saw {sorted(attached)} and {guard_decisions}.")
            return {
                "outcome": OUTCOMES[message["outcome"]], "scenario": message["scenario"],
                "guard": message["guard"], "frames": message["frames"],
                "terminals": message["objectives"], "player_hp": message["playerHealth"],
                "ppo_guards": len(attached),
                "guard_decisions": "|".join(f"{guard}:{guard_decisions[guard]}" for guard in sorted(attached)),
            }
        role = message.get("agent")
        if message["kind"] != "decision" or role not in policies:
            raise RuntimeError(f"Unexpected Unity message: {message['kind']} ({role})")
        policy = policies[role]
        if policy is None:
            raise RuntimeError(f"The {role} baseline unexpectedly requested a policy action.")
        if role == "guard":
            guard_decisions[message["guard"]] += 1
        observation = np.asarray(message["observation"], dtype=np.float32)
        mask = np.array([bool(message["mask"] & (1 << i)) for i in range(len(ACTIONS[role]))])
        if not mask.any() or not np.array_equal(observation[-len(mask):], mask):
            raise RuntimeError(f"Invalid Unity action mask for {role}.")
        action = int(policy.predict(observation, deterministic=True, action_masks=mask)[0].item())
        connection._send("step", action=action)


def evaluate(args, output, phase, matchups, policies, cases, completed):
    rows = []
    for map_index, mission in enumerate(MAPS):
        tasks = []
        for label, (player, guard) in matchups.items():
            for case in range(cases):
                seed = (1_210_000 if phase == "selection" else 1_310_000) + 1_000 * map_index + case
                key = (phase, mission, label, seed)
                if key in completed:
                    rows.append(completed[key])
                else:
                    tasks.append((label, player, guard, case, seed))
        if not tasks:
            continue
        log = output / f"{phase}-{mission}"
        log.mkdir(exist_ok=True)
        config = SimpleNamespace(unity=args.unity, map=mission, agent="joint", opponent="utility",
                                 player_style="combat", scenario="mixed", horizon=90)
        print(f"{phase} {mission}: running {len(tasks)} matches", flush=True)
        connection = UnityConnection(config, log)
        try:
            for index, (label, player, guard, case, seed) in enumerate(tasks, 1):
                result = episode(connection, {"player": policies[player], "guard": policies[guard]},
                                 seed, case % 3, ppo_guards=args.ppo_guards)
                row = {"phase": phase, "map": mission, "matchup": label, "seed": seed,
                       "slot": case % 3, **result}
                append_row(output / "matches.csv", row)
                rows.append(row)
                if index % cases == 0:
                    print(f"  {index}/{len(tasks)} matches complete", flush=True)
        finally:
            connection.close()
    return rows


def counts(rows):
    return {
        "matches": len(rows), **{outcome: sum(r["outcome"] == outcome for r in rows)
                                 for outcome in OUTCOMES.values()},
        "one_terminal": sum(int(r["terminals"]) >= 1 for r in rows),
        "both_terminals": sum(int(r["terminals"]) >= 2 for r in rows),
    }


def grouped(rows):
    return {label: {scope: counts([r for r in rows if r["matchup"] == label and
                                   (scope == "Overall" or r["map"] == scope)])
                    for scope in ("Overall", *MAPS)}
            for label in sorted({r["matchup"] for r in rows})}


def paired_difference(rows):
    utility = {(r["map"], r["seed"]): r for r in rows if r["matchup"] == "utility"}
    ppo = {(r["map"], r["seed"]): r for r in rows if r["matchup"] == "ppo"}
    if utility.keys() != ppo.keys() or any((utility[k]["scenario"], int(utility[k]["slot"])) !=
                                          (ppo[k]["scenario"], int(ppo[k]["slot"])) for k in utility):
        raise RuntimeError("The final scenarios are not paired.")
    deltas = np.array([int(ppo[k]["outcome"] == "escaped") - int(utility[k]["outcome"] == "escaped")
                       for k in sorted(utility)])
    rng = np.random.default_rng(17)
    bootstrap = rng.choice(deltas, size=(10000, len(deltas))).mean(axis=1)
    return {"ppo_minus_utility_extraction_pp": round(100 * float(deltas.mean()), 2),
            "paired_95_ci_pp": [round(float(x), 2) for x in np.quantile(100 * bootstrap, (.025, .975))],
            "only_utility_allowed_escape": int((deltas == -1).sum()),
            "only_ppo_allowed_escape": int((deltas == 1).sum())}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--unity", type=Path, required=True)
    parser.add_argument("--run", type=Path, required=True)
    parser.add_argument("--reference-player", type=Path, required=True)
    parser.add_argument("--ppo-guards", type=int, choices=(1, 3), default=3)
    parser.add_argument("--output", type=Path)
    args = parser.parse_args()
    torch.set_num_threads(2)
    run = args.run.resolve()
    reference = args.reference_player.resolve()
    manifest = read_json(run / "manifest.json")
    models = checkpoints(run, manifest)
    output = (args.output or ROOT / "Artifacts" / "guard-rl" /
              datetime.now(timezone.utc).strftime(f"ppo-{args.ppo_guards}-guard-benchmark-%Y%m%dT%H%M%SZ")).resolve()
    output.mkdir(parents=True, exist_ok=True)
    print(f"Evaluation output {output}", flush=True)
    policies = {None: None, "reference": MaskablePPO.load(reference, device="cpu")}
    for role, candidates in models.items():
        for update, entry in candidates.items():
            policies[f"{role}-{update}"] = MaskablePPO.load(entry["path"], device="cpu")
    for policy in policies.values():
        if policy is not None:
            policy.policy.set_training_mode(False)

    settings = {"training_run": str(run), "reference_player": str(reference), "checkpoints": models,
                "maps": MAPS, "selection_cases_per_map": 24, "final_cases_per_map": 48,
                "scenario": "mixed", "horizon_seconds": 90, "policy_inference": "deterministic",
                "learned_guard_slots": args.ppo_guards, "guard_decision_audit": True}
    settings_path = output / "settings.json"
    serialized = json.dumps(settings, indent=2) + "\n"
    if settings_path.exists() and settings_path.read_text(encoding="utf-8") != serialized:
        raise ValueError("The output directory belongs to a different evaluation.")
    settings_path.write_text(serialized, encoding="utf-8")
    completed = {}
    if (output / "matches.csv").exists():
        with (output / "matches.csv").open(newline="", encoding="utf-8") as file:
            completed = {(r["phase"], r["map"], r["matchup"], int(r["seed"])): r for r in csv.DictReader(file)}

    selection = {"guard-utility": ("reference", None), "player-bot": (None, None)}
    selection.update({f"guard-{u}": ("reference", f"guard-{u}") for u in UPDATES})
    selection.update({f"player-{u}": (f"player-{u}", None) for u in UPDATES})
    learning = grouped(evaluate(args, output, "selection", selection, policies, 24, completed))
    best_guard = min(UPDATES, key=lambda u: (learning[f"guard-{u}"]["Overall"]["escaped"],
                                           -learning[f"guard-{u}"]["Overall"]["defeated"], u))
    best_player = min(UPDATES, key=lambda u: (-learning[f"player-{u}"]["Overall"]["escaped"],
                                            learning[f"player-{u}"]["Overall"]["defeated"], u))
    print(f"Selected guard update {best_guard}, player update {best_player}", flush=True)
    finals = {"utility": (f"player-{best_player}", None),
              "ppo": (f"player-{best_player}", f"guard-{best_guard}")}
    final_rows = evaluate(args, output, "final", finals, policies, 48, completed)
    report = {**settings, "selected_guard_update": best_guard, "selected_player_update": best_player,
              "selection": learning, "final": grouped(final_rows), "paired": paired_difference(final_rows)}
    (output / "summary.json").write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
    print(json.dumps({"final": report["final"], "paired": report["paired"]}, indent=2), flush=True)


if __name__ == "__main__":
    main()
