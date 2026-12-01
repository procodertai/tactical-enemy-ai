"""Render two slide-ready summaries of the player and guard benchmarks."""

import argparse
import json
from pathlib import Path

import matplotlib

matplotlib.use("Agg")
import matplotlib.pyplot as plt
from matplotlib.ticker import PercentFormatter
import numpy as np


TEXT = "#1E293B"
MUTED = "#475569"
BLUE = "#2563A3"
BASELINE = "#55657A"
START = "#ABB6C5"

plt.rcParams.update({
    "font.family": "DejaVu Sans", "font.size": 12, "text.color": TEXT,
    "axes.labelcolor": MUTED, "xtick.color": TEXT, "ytick.color": MUTED,
    "savefig.facecolor": "white", "axes.unicode_minus": False,
})


def draw_chart(title, subtitle, groups, series):
    fig = plt.figure(figsize=(12, 6.75), facecolor="white")
    fig.text(.07, .895, title, size=25, weight="bold")
    fig.text(.071, .837, subtitle, size=12, color=MUTED)
    ax = fig.add_axes([.115, .192, .785, .513])
    for spine in ax.spines.values():
        spine.set_visible(False)
    ax.spines["bottom"].set_visible(True)
    ax.spines["bottom"].set_color("#CBD5E1")

    centers = np.arange(len(groups))
    width = .22
    for i, (label, color, counts) in enumerate(series):
        positions = centers + (i - (len(series) - 1) / 2) * width
        rates = [count / total for count, total in counts]
        bars = ax.bar(positions, rates, width * .83, color=color, label=label, zorder=3)
        ax.bar_label(bars, [f"{count}/{total}" for count, total in counts], padding=6, fontsize=12)
    ax.set_ylim(0, 1.06)
    ax.set_yticks([0, .25, .5, .75, 1])
    ax.yaxis.set_major_formatter(PercentFormatter(1, decimals=0))
    ax.set_xticks(centers, groups)
    ax.tick_params(length=0, pad=9)
    ax.set_axisbelow(True)
    ax.grid(axis="y", color="#E2E8F0", linewidth=.8)
    ax.legend(ncols=len(series), loc="lower center", bbox_to_anchor=(.5, 1.04), frameon=False, fontsize=11)
    return fig


def stage_pair(report, role):
    return [report["evaluations"][f"{arena}-{role}"]["stats"] for arena in ("Substation", "RailDepot")]


def count_pair(stages, policy, split, metric):
    return [(stage[policy][split][metric], stage[policy][split]["cases"]) for stage in stages]


def player_chart(report):
    stages = stage_pair(report, "player")
    selected = report["picks"]["player"]
    label = selected.replace("update-", "Update ") + " PPO"
    series = [("Rule-based player", BASELINE, count_pair(stages, "player_bot", "all", "extracted")),
              ("Starting PPO", START, count_pair(stages, "start", "all", "extracted"))]
    if selected != "start":
        series.append((label, BLUE, count_pair(stages, selected, "all", "extracted")))
    groups = [f"{name}\n{stage['start']['all']['cases']} matches per player"
              for name, stage in zip(("Substation", "Rail Depot"), stages, strict=True)]
    return draw_chart("How often did the player escape?",
                      "Mission extractions against the same Utility guards · Higher is better", groups, series)


def guard_chart(report):
    stages = stage_pair(report, "guard")
    selected = report["picks"]["guard"]
    groups = [f"{name}\n{stage['utility']['objective']['cases']} matches per guard policy"
              for name, stage in zip(("Substation", "Rail Depot"), stages, strict=True)]
    return draw_chart("How often did the guards defeat the player?",
                      "Objective matches against the same player bot · Higher is better",
                      groups, [
                          ("Utility AI", BASELINE, count_pair(stages, "utility", "objective", "defeated")),
                          ("Selected PPO guard", BLUE, count_pair(stages, selected, "objective", "defeated")),
                      ])


def export(fig, path):
    for suffix in (".png", ".svg"):
        target = path.with_suffix(suffix)
        fig.savefig(target, dpi=160)
        print(target)
    plt.close(fig)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--benchmark", type=Path, required=True, help="Benchmark folder containing summary.json")
    parser.add_argument("--output", type=Path, help="Defaults to a presentation folder inside the benchmark")
    args = parser.parse_args()
    report = json.loads((args.benchmark / "summary.json").read_text(encoding="utf-8-sig"))
    output = args.output or args.benchmark / "presentation"
    output.mkdir(parents=True, exist_ok=True)
    export(player_chart(report), output / "01-player-extractions")
    export(guard_chart(report), output / "02-guard-defeats")


if __name__ == "__main__":
    main()
