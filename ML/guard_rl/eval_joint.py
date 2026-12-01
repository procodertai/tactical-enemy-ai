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
MATCHUP_SEEDS = {"player-screen": 1_510_000, "guard-selection": 1_610_000, "final": 1_710_000}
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


def evaluate(args, output, phase, matchups, policies, cases, completed, *, seed_start):
    rows = []
    for map_index, mission in enumerate(MAPS):
        tasks = []
        for label, (player, guard) in matchups.items():
            for case in range(cases):
                seed = seed_start + 1_000 * map_index + case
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


def rank_player(results, update):
    result = results[f"player-{update}"]["Overall"]
    return -result["escaped"], result["defeated"], update


def rank_guard(results, update):
    result = results[f"guard-{update}"]["Overall"]
    return result["escaped"], -result["defeated"], update


def select_matchup(args, output, policies, completed):
    screen = {"player-bot": (None, None),
              **{f"player-{u}": (f"player-{u}", None) for u in UPDATES}}
    screen_results = grouped(evaluate(args, output, "player-screen", screen, policies, 24, completed,
                                      seed_start=MATCHUP_SEEDS["player-screen"]))
    ranked = sorted(UPDATES, key=lambda u: rank_player(screen_results, u))
    top_escapes = screen_results[f"player-{ranked[0]}"]["Overall"]["escaped"]
    bot_escapes = screen_results["player-bot"]["Overall"]["escaped"]
    threshold = max(top_escapes - 2, bot_escapes)
    shortlist = [u for u in ranked if screen_results[f"player-{u}"]["Overall"]["escaped"] >= threshold][:2]
    if not shortlist:
        shortlist = ranked[:1]
    print(f"Utility screen shortlist {shortlist}; scripted baseline {bot_escapes}/48 escapes", flush=True)

    matchups = {}
    for player in shortlist:
        matchups[f"p{player}-guard-utility"] = (f"player-{player}", None)
        for guard in UPDATES:
            matchups[f"p{player}-guard-{guard}"] = (f"player-{player}", f"guard-{guard}")
    guard_results = grouped(evaluate(args, output, "guard-selection", matchups, policies, 24, completed,
                                     seed_start=MATCHUP_SEEDS["guard-selection"]))
    curves = {player: {label.removeprefix(f"p{player}-"): result for label, result in guard_results.items()
                       if label.startswith(f"p{player}-")} for player in shortlist}
    best_guards = {player: min(UPDATES, key=lambda guard: rank_guard(curves[player], guard))
                   for player in shortlist}
    edges = {}
    for player, guard in best_guards.items():
        utility_escapes = curves[player]["guard-utility"]["Overall"]["escaped"]
        ppo_escapes = curves[player][f"guard-{guard}"]["Overall"]["escaped"]
        edges[player] = utility_escapes - ppo_escapes
    best_player = min(shortlist, key=lambda u: (-edges[u], *rank_player(screen_results, u)))
    best_guard = best_guards[best_player]
    details = {"shortlist": shortlist, "best_guard_by_player": best_guards,
               "escape_reduction_by_player": edges, "candidate_guard_results": guard_results}
    return best_player, best_guard, {**screen_results, **curves[best_player]}, details


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--unity", type=Path, required=True)
    parser.add_argument("--run", type=Path, required=True)
    parser.add_argument("--reference-player", type=Path)
    parser.add_argument("--select-matchup", action="store_true",
                        help="Screen players against Utility, then select a pairing on separate cases.")
    parser.add_argument("--ppo-guards", type=int, choices=(1, 3), default=3)
    parser.add_argument("--output", type=Path)
    args = parser.parse_args()
    if not args.select_matchup and not args.reference_player:
        parser.error("--reference-player is required unless --select-matchup is enabled.")
    if args.select_matchup and args.reference_player:
        parser.error("--select-matchup chooses the frozen reference player from the training run.")
    torch.set_num_threads(2)
    run = args.run.resolve()
    reference = args.reference_player.resolve() if args.reference_player else None
    manifest = read_json(run / "manifest.json")
    models = checkpoints(run, manifest)
    output = (args.output or ROOT / "Artifacts" / "guard-rl" /
              datetime.now(timezone.utc).strftime(f"ppo-{args.ppo_guards}-guard-benchmark-%Y%m%dT%H%M%SZ")).resolve()
    output.mkdir(parents=True, exist_ok=True)
    print(f"Evaluation output {output}", flush=True)
    policies = {None: None}
    if reference is not None:
        policies["reference"] = MaskablePPO.load(reference, device="cpu")
    for role, candidates in models.items():
        for update, entry in candidates.items():
            policies[f"{role}-{update}"] = MaskablePPO.load(entry["path"], device="cpu")
    for policy in policies.values():
        if policy is not None:
            policy.policy.set_training_mode(False)

    settings = {"training_run": str(run), "reference_player": str(reference) if reference else None, "checkpoints": models,
                "maps": MAPS, "selection_cases_per_map": 24, "final_cases_per_map": 48,
                "scenario": "mixed", "horizon_seconds": 90, "policy_inference": "deterministic",
                "learned_guard_slots": args.ppo_guards, "guard_decision_audit": True}
    if args.select_matchup:
        settings.update(selection_method="utility-screen-then-matchup", phase_seed_start=MATCHUP_SEEDS)
    settings_path = output / "settings.json"
    serialized = json.dumps(settings, indent=2) + "\n"
    if settings_path.exists() and settings_path.read_text(encoding="utf-8") != serialized:
        raise ValueError("The output directory belongs to a different evaluation.")
    settings_path.write_text(serialized, encoding="utf-8")
    completed = {}
    if (output / "matches.csv").exists():
        with (output / "matches.csv").open(newline="", encoding="utf-8") as file:
            completed = {(r["phase"], r["map"], r["matchup"], int(r["seed"])): r for r in csv.DictReader(file)}

    details = {}
    if args.select_matchup:
        best_player, best_guard, learning, details = select_matchup(args, output, policies, completed)
    else:
        selection = {"guard-utility": ("reference", None), "player-bot": (None, None)}
        selection.update({f"guard-{u}": ("reference", f"guard-{u}") for u in UPDATES})
        selection.update({f"player-{u}": (f"player-{u}", None) for u in UPDATES})
        learning = grouped(evaluate(args, output, "selection", selection, policies, 24, completed,
                                     seed_start=1_210_000))
        best_guard = min(UPDATES, key=lambda u: rank_guard(learning, u))
        best_player = min(UPDATES, key=lambda u: rank_player(learning, u))
    print(f"Selected guard update {best_guard}, player update {best_player}", flush=True)
    finals = {"utility": (f"player-{best_player}", None),
              "ppo": (f"player-{best_player}", f"guard-{best_guard}")}
    final_rows = evaluate(args, output, "final", finals, policies, 48, completed,
                          seed_start=MATCHUP_SEEDS["final"] if args.select_matchup else 1_310_000)
    report = {**settings, "selected_guard_update": best_guard, "selected_player_update": best_player,
              "selection": learning, "final": grouped(final_rows), "paired": paired_difference(final_rows),
              **details}
    (output / "summary.json").write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
    print(json.dumps({"final": report["final"], "paired": report["paired"]}, indent=2), flush=True)


if __name__ == "__main__":
    main()
