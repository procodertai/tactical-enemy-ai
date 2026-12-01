"""Select a combat player checkpoint using matched Substation validation cases."""

import argparse
from datetime import datetime, timezone
import hashlib
import json
from pathlib import Path
import shutil
from statistics import mean

import torch
from sb3_contrib import MaskablePPO

from run import EVAL_SEED_START, ROOT, UnityMission, append_row, play_episode


def summarize(rows, training_steps):
    pressure = [row for row in rows if row["scenario"].startswith("pressure_")]
    return {
        "training_steps": training_steps,
        "cases": len(rows),
        "extractions": sum(row["outcome"] == "Extracted" for row in rows),
        "pressure_cases": len(pressure),
        "pressure_cases_with_return_hit": sum(row["return_fire_hits"] > 0 for row in pressure),
        "pressure_return_fire_hits": sum(row["return_fire_hits"] for row in pressure),
        "mean_final_hp": mean(row["player_hp"] for row in rows),
    }


def best_eligible(metrics, minimum_extractions):
    eligible = [label for label in metrics if label != "rush_reference"
                and metrics[label]["extractions"] >= minimum_extractions]
    return max(
        eligible,
        key=lambda label: (
            metrics[label]["pressure_cases_with_return_hit"],
            metrics[label]["mean_final_hp"],
            metrics[label]["extractions"],
            label == "final",
        ),
        default=None,
    )


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--run", required=True, type=Path, help="Completed combat player training folder")
    parser.add_argument("--reference", required=True, type=Path, help="Original rush-style player ppo.zip")
    parser.add_argument("--unity", required=True, type=Path, help="Unity Editor executable")
    parser.add_argument("--pairs", type=int, default=24, help="Even number of validation cases per policy")
    parser.add_argument("--seed", type=int, default=1_000_400)
    parser.add_argument("--max-extraction-gap", type=int, default=1, help="Allowed shortfall versus the reference")
    args = parser.parse_args()
    if args.pairs < 6 or args.pairs % 2 or not EVAL_SEED_START <= args.seed <= 1_000_000_000 - args.pairs:
        parser.error("Use an even case count of at least six and evaluation seeds starting at 1000000.")
    if not 0 <= args.max_extraction_gap < args.pairs:
        parser.error("--max-extraction-gap must be nonnegative and smaller than --pairs.")
    if not args.unity.is_file() or not args.reference.is_file():
        parser.error("--unity and --reference must point to existing files.")

    run = args.run.resolve()
    files = {"rush_reference": args.reference.resolve(), "final": run / "ppo.zip"}
    if not files["final"].is_file() or not (run / "summary.json").is_file() or not (run / "manifest.json").is_file():
        parser.error("--run must contain ppo.zip, manifest.json, and summary.json from a completed run.")
    manifest = json.loads((run / "manifest.json").read_text(encoding="utf-8"))
    if (manifest.get("mode"), manifest.get("agent"), manifest.get("player_style")) != ("train", "player", "combat"):
        parser.error("--run must be a combat player training run.")

    for path in sorted(run.glob("ppo_*_steps.zip")):
        files[path.stem] = path
    if manifest.get("resume"):
        warm_start = (ROOT / manifest["resume"]).resolve()
        if not warm_start.is_file():
            print(f"Saved warm-start checkpoint unavailable at {warm_start}.", flush=True)
        elif warm_start not in files.values():
            files["warm_start"] = warm_start
    if any(path == files["rush_reference"] for label, path in files.items() if label != "rush_reference"):
        parser.error("The rush reference must be separate from the checkpoints being selected.")

    stamp = datetime.now(timezone.utc).strftime("%Y%m%dT%H%M%S%fZ")
    output = run / f"best-player-{stamp}"
    output.mkdir()
    print(f"Selection output {output}", flush=True)
    options = argparse.Namespace(agent="player", opponent="utility", player_style="combat",
                                 scenario="mixed", map="Substation", unity=args.unity,
                                 horizon=manifest.get("horizon", 90))
    torch.set_num_threads(2)
    models = {label: MaskablePPO.load(path, device="cpu") for label, path in files.items()}
    rows = {label: [] for label in files}
    labels = tuple(files)
    env = UnityMission(options, output)
    try:
        for label, model in models.items():
            if model.observation_space != env.observation_space or model.action_space != env.action_space:
                raise ValueError(f"{files[label]} does not match the player checkpoint layout.")
        for case in range(args.pairs):
            offset = case % len(labels)
            for label in labels[offset:] + labels[:offset]:
                row = play_episode(env, label, args.seed + case, case, models[label])
                rows[label].append(row)
                append_row(output / "comparison.csv", row)
            scenarios = {rows[label][-1]["scenario"] for label in labels}
            if len(scenarios) != 1 or scenarios.pop().startswith("pressure_") != ((args.seed + case) % 2 == 0):
                raise RuntimeError(f"Case {args.seed + case} did not match across the compared policies.")
            print(f"Completed case {case + 1}/{args.pairs}", flush=True)
    finally:
        env.close()

    metrics = {label: summarize(rows[label], models[label].num_timesteps) for label in labels}
    minimum = max(0, metrics["rush_reference"]["extractions"] - args.max_extraction_gap)
    winner = best_eligible(metrics, minimum)
    result = {
        "role": "player",
        "map": options.map,
        "scenario": options.scenario,
        "player_style": options.player_style,
        "seed": args.seed,
        "cases_per_checkpoint": args.pairs,
        "horizon": options.horizon,
        "max_extraction_gap": args.max_extraction_gap,
        "minimum_extractions": minimum,
        "candidates": {label: {"path": str(files[label]), **scores} for label, scores in metrics.items()},
        "winner": winner,
    }
    if winner is not None:
        best_path = output / "best_ppo.zip"
        shutil.copy2(files[winner], best_path)
        with best_path.open("rb") as checkpoint:
            result["best_sha256"] = hashlib.file_digest(checkpoint, "sha256").hexdigest()
        print(f"Selected {winner}. Saved {best_path}", flush=True)
    (output / "selection.json").write_text(json.dumps(result, indent=2) + "\n", encoding="utf-8")
    if winner is None:
        raise SystemExit(f"No checkpoint met the minimum of {minimum} extractions. See {output / 'selection.json'}.")


if __name__ == "__main__":
    main()
