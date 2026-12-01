"""Export the fixed-opponent benchmark as four slide-ready charts."""

import argparse
import json
from pathlib import Path

import matplotlib
matplotlib.use("Agg")
import matplotlib.pyplot as plt
from matplotlib.ticker import PercentFormatter, FuncFormatter
import numpy as np


NAVY = "#17273d"
BLUE = "#2563a6"
GRAY = "#637489"
RED = "#a4432d"
BACKGROUND = "#f8fafc"


def layout(title, subtitle):
    fig, ax = plt.subplots(figsize=(16, 9), layout=None)
    fig.patch.set_facecolor(BACKGROUND)
    ax.set_facecolor(BACKGROUND)
    fig.subplots_adjust(left=.12, right=.92, top=.73, bottom=.20)
    fig.text(.08, .90, title, fontsize=32, fontweight="bold", color=NAVY)
    fig.text(.08, .84, subtitle, fontsize=16, color=GRAY)
    ax.spines[:].set_visible(False)
    ax.tick_params(length=0, labelsize=14, pad=10, colors=NAVY)
    ax.set_axisbelow(True)
    return fig, ax


def percentage(count, n):
    return 100 * count / n


def interval(count, n):
    rate = count / n
    z = 1.96
    center = (rate + z * z / (2 * n)) / (1 + z * z / n)
    margin = z * np.sqrt(rate * (1 - rate) / n + z * z / (4 * n * n)) / (1 + z * z / n)
    return 100 * np.array([center - margin, center + margin])


def footer(fig, text):
    fig.text(.08, .075, text, fontsize=14, color=GRAY)


def final_player(report):
    update = report["selected_player_update"]
    return f"Frozen PPO player (update {update})" if update else "Frozen starting PPO player"


def learning_curve(report, role):
    guard = role == "guard"
    title = "Did the guards get better?" if guard else "Did the player get better?"
    if guard:
        squad = "Three PPO guards" if report["learned_guard_slots"] == 3 else "PPO guard + Utility teammates"
        opponent = final_player(report) if report.get("selection_method") else "the same frozen PPO player"
        subtitle = f"{squad} vs. {opponent} · Lower escape rate favors guards"
    else:
        subtitle = "The same Utility squad faced each player checkpoint · Higher escape rate favors player"
    baseline = "guard-utility" if guard else "player-bot"
    baseline_label = "Utility guards" if guard else "Rule-based player"
    fig, ax = layout(title, subtitle)
    checkpoints = report["checkpoints"][role]
    results = report["selection"]
    xs = [v["steps"] for v in checkpoints.values()]
    rows = [results[f"{role}-{u}"]["Overall"] for u in checkpoints]
    rates = np.array([percentage(r["escaped"], r["matches"]) for r in rows])
    bounds = np.array([interval(r["escaped"], r["matches"]) for r in rows])
    baseline_row = results[baseline]["Overall"]
    baseline_rate = percentage(baseline_row["escaped"], baseline_row["matches"])
    ax.axhline(baseline_rate, color=GRAY, linewidth=2, linestyle="--",
               label=f"{baseline_label}  ·  {baseline_row['escaped']}/{baseline_row['matches']}")
    ax.errorbar(xs, rates, yerr=np.maximum(0, np.array([rates - bounds[:, 0], bounds[:, 1] - rates])),
                fmt="o-", markersize=9, linewidth=2.7, color=BLUE, capsize=5, label="PPO checkpoints")
    ax.set(ylim=(-2, 104), xticks=xs, ylabel="Player escape rate", xlabel="Training decisions")
    ax.yaxis.set_major_formatter(PercentFormatter())
    ax.xaxis.set_major_formatter(FuncFormatter(lambda value, _: f"{value / 1000:.0f}k"))
    ax.xaxis.label.set_fontsize(15)
    ax.yaxis.label.set_fontsize(15)
    ax.grid(axis="y", color="#dce3ec")
    ax.legend(loc="upper center", bbox_to_anchor=(.5, 1.12), frameon=False, ncol=2, fontsize=14)
    footer(fig, f"{rows[0]['matches']} matches per point across Substation and Rail Depot.  Bars show 95% Wilson intervals.")
    return fig


def outcomes(report):
    final = report["final"]
    fig, ax = layout("How did the final matches end?",
                     f"{final_player(report)} · {final['utility']['Overall']['matches']} matched scenarios across both maps")
    names = ("Utility squad", ppo_label(report))
    data = [final[config]["Overall"] for config in ("utility", "ppo")]
    left = np.zeros(len(data))
    for key, label, color in (("escaped", "Escaped", BLUE), ("defeated", "Defeated", RED),
                              ("timed_out", "Timed out", GRAY)):
        sizes = np.array([percentage(r[key], r["matches"]) for r in data])
        ax.barh(names, sizes, left=left, color=color, height=.38, label=label)
        for i, (start, size, row) in enumerate(zip(left, sizes, data)):
            if size >= 3:
                ax.text(start + size / 2, i, str(row[key]), ha="center", va="center",
                        color="white", fontsize=19, fontweight="bold")
        left += sizes
    for i, row in enumerate(data):
        ax.text(0, i + .29, f"{row['escaped']} escaped  ·  {row['defeated']} defeated  ·  {row['timed_out']} timed out",
                va="top", fontsize=13, color=NAVY)
    fig.subplots_adjust(left=.26, top=.69)
    ax.set_xlim(0, 100)
    ax.set_ylim(1.62, -.48)
    ax.xaxis.set_major_formatter(PercentFormatter())
    ax.grid(axis="x", color="#dce3ec")
    ax.legend(loc="upper center", bbox_to_anchor=(.5, 1.16), frameon=False, ncol=3, fontsize=14)
    paired = report["paired"]
    lo, hi = paired["paired_95_ci_pp"]
    footer(fig, f"Escape rate difference (PPO minus Utility)  {paired['ppo_minus_utility_extraction_pp']:+.1f} pp"
                f"     95% paired interval  {lo:+.2f} to {hi:+.2f} pp")
    return fig


def progress(report):
    final = report["final"]
    fig, ax = layout("Where did the player get stopped?",
                     f"{final_player(report)} · {final['utility']['Overall']['matches']} matched scenarios across both maps")
    x = np.arange(3)
    for config, offset, label, color in (("utility", -.18, "Utility squad", GRAY),
                                        ("ppo", .18, ppo_label(report), BLUE)):
        row = final[config]["Overall"]
        counts = [row[key] for key in ("one_terminal", "both_terminals", "escaped")]
        bars = ax.bar(x + offset, [percentage(c, row["matches"]) for c in counts], width=.32,
                      color=color, label=label)
        ax.bar_label(bars, labels=[str(c) for c in counts], padding=6, fontsize=16, color=NAVY)
    ax.set(xticks=x, xticklabels=["At least one terminal", "Both terminals", "Extraction"], ylim=(0, 108))
    ax.yaxis.set_major_formatter(PercentFormatter())
    ax.grid(axis="y", color="#dce3ec")
    ax.legend(loc="upper center", bbox_to_anchor=(.5, 1.12), frameon=False, ncol=2, fontsize=14)
    footer(fig, "Labels show match counts. A match is counted at each milestone it reached.")
    return fig


def ppo_label(report):
    return "PPO squad (3 guards)" if report["learned_guard_slots"] == 3 else "PPO guard + Utility teammates"


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("benchmark", type=Path)
    args = parser.parse_args()
    report = json.loads((args.benchmark / "summary.json").read_text(encoding="utf-8"))
    output = args.benchmark / "slides"
    output.mkdir(exist_ok=True)
    slides = (("01-final-outcomes", outcomes(report)), ("02-guard-learning", learning_curve(report, "guard")),
              ("03-player-learning", learning_curve(report, "player")), ("04-terminal-progress", progress(report)))
    for name, fig in slides:
        for extension in ("png", "svg"):
            fig.savefig(output / f"{name}.{extension}", dpi=120)
        plt.close(fig)
    print(output.resolve())


if __name__ == "__main__":
    main()
