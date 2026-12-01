"""Record the two evaluated guard setups from the same God View scenario."""

import argparse
import csv
import json
from pathlib import Path
import subprocess
from types import SimpleNamespace

from PIL import Image, ImageDraw, ImageFont
from sb3_contrib import MaskablePPO
import torch

from eval_joint import episode, read_json
from run import UnityConnection


FPS = 15


def choose_match(rows, delta):
    pairs = {}
    for row in rows:
        if row["phase"] == "final":
            pairs.setdefault((row["map"], int(row["seed"])), {})[row["matchup"]] = row

    def rank(pair):
        utility, ppo = pair["utility"], pair["ppo"]
        escape_delta = int(ppo["outcome"] == "escaped") - int(utility["outcome"] == "escaped")
        return (escape_delta != 0 and escape_delta * delta >= 0,
                utility["outcome"] != ppo["outcome"], utility["map"] == "Substation",
                min(int(utility["terminals"]), int(ppo["terminals"])),
                -max(int(utility["frames"]), int(ppo["frames"])))

    return max(pairs.values(), key=rank)


def overlay(path, label, detail):
    image = Image.new("RGBA", (960, 612), (0, 0, 0, 0))
    draw = ImageDraw.Draw(image)
    draw.rectangle((0, 540, 960, 612), fill="#101b2c")
    draw.rectangle((0, 540, 960, 542), fill="#6dbaf0")
    font = Path("C:/Windows/Fonts")
    draw.text((22, 548), label, font=ImageFont.truetype(str(font / "arialbd.ttf"), 25), fill="white")
    draw.text((22, 582), detail, font=ImageFont.truetype(str(font / "arial.ttf"), 17), fill="#c5d9ee")
    image.save(path)


def draw_markers(frames, output, count):
    markers = {}
    with (frames / "markers.csv").open(newline="", encoding="utf-8") as file:
        for row in csv.DictReader(file):
            markers.setdefault(int(row["frame"]), []).append(row)
    if len(markers) != count:
        raise ValueError("God View frames and marker positions do not match.")
    output.mkdir()
    font = ImageFont.truetype("C:/Windows/Fonts/arialbd.ttf", 15)
    colors = {"player": "#8ee5ff", "ppo": "#9cf4ba", "utility": "#ffcf87", "objective": "#e1d9ff"}
    for frame, rows in markers.items():
        image = Image.new("RGBA", (960, 540))
        draw = ImageDraw.Draw(image)
        labels = []
        for row in rows:
            x, y = float(row["x"]), float(row["y"])
            if not (0 <= x <= 960 and 0 <= y <= 540):
                continue
            color = colors[row["role"]] if row["alive"] == "1" else "#a5aab4"
            label = row["label"] if row["alive"] == "1" else f"{row['label']} down"
            width = int(draw.textlength(label, font=font)) + 12
            left = max(1, min(958 - width, x - width / 2))
            top = max(1, y - 31)
            while any(left < box[2] and left + width > box[0] and top < box[3] and top + 21 > box[1]
                      for box in labels):
                top += 22
            box = (left, top, left + width, top + 21)
            labels.append(box)
            draw.line((x, y, left + width / 2, top + 10), fill=color, width=2)
            draw.ellipse((x - 3, y - 3, x + 3, y + 3), fill=color, outline="#17293d", width=1)
            draw.rounded_rectangle(box, radius=4, fill="#101b2c", outline=color)
            draw.text((left + 6, top + 1), label, font=font, fill=color)
        image.save(output / f"marker-{frame:05d}.png", compress_level=1)


def ffmpeg(executable, *arguments):
    subprocess.run([str(executable), "-nostdin", "-hide_banner", "-loglevel", "error", "-y", *arguments],
                   check=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("benchmark", type=Path)
    parser.add_argument("--unity", type=Path, required=True)
    parser.add_argument("--ffmpeg", type=Path, required=True)
    parser.add_argument("--output", type=Path)
    args = parser.parse_args()
    torch.set_num_threads(2)
    benchmark = args.benchmark.resolve()
    report = read_json(benchmark / "summary.json")
    ppo_guards = report["learned_guard_slots"]
    labels = {"utility": "Utility squad",
              "ppo": "PPO squad (3 guards)" if ppo_guards == 3 else "PPO guard + Utility teammates"}
    with (benchmark / "matches.csv").open(newline="", encoding="utf-8") as file:
        example = choose_match(csv.DictReader(file), report["paired"]["ppo_minus_utility_extraction_pp"])
    chosen = example["utility"]
    seed, slot = int(chosen["seed"]), int(chosen["slot"])
    models = [MaskablePPO.load(report["checkpoints"][role][str(report[f"selected_{role}_update"])]["path"],
                              device="cpu") for role in ("player", "guard")]
    output = args.output.resolve() if args.output else benchmark / "demo"
    output.mkdir(exist_ok=True)
    captures = {}
    for matchup, label in labels.items():
        print(f"Recording {label} on {chosen['map']}, seed {seed}", flush=True)
        folder = output / matchup
        frames = folder / "frames"
        frames.mkdir(parents=True, exist_ok=True)
        if any(frames.glob("frame-*.jpg")):
            raise FileExistsError(f"Use a fresh capture folder. Existing frames are in {frames}.")
        config = SimpleNamespace(unity=args.unity, map=chosen["map"], agent="joint", opponent="utility",
                                 player_style="combat", scenario="mixed", horizon=90, capture=frames)
        connection = UnityConnection(config, folder)
        try:
            result = episode(connection, {"player": models[0], "guard": models[1] if matchup == "ppo" else None},
                             seed, slot, ppo_guards=ppo_guards)
        finally:
            connection.close()
        if result["scenario"] != chosen["scenario"]:
            raise RuntimeError("The recording used a different scenario from the benchmark.")
        count = len(list(frames.glob("frame-*.jpg")))
        if not count:
            raise RuntimeError(f"No God View frames were recorded for {matchup}.")
        markers = folder / "markers"
        draw_markers(frames, markers, count)
        overlay_path = folder / "label.png"
        mission = "Rail Depot" if chosen["map"] == "RailDepot" else chosen["map"]
        outcome = result["outcome"].replace("_", " ")
        overlay(overlay_path, label, f"{mission}  |  Seed {seed}  |  Same frozen PPO player  |  Result: {outcome}")
        clip = output / f"{matchup}-god-view.mp4"
        ffmpeg(args.ffmpeg, "-framerate", str(FPS), "-i", str(frames / "frame-%05d.jpg"),
               "-framerate", str(FPS), "-i", str(markers / "marker-%05d.png"), "-i", str(overlay_path),
               "-filter_complex", "[0:v][1:v]overlay,pad=960:612[scene];[scene][2:v]overlay,format=yuv420p", "-an",
               "-c:v", "libx264", "-crf", "19", "-movflags", "+faststart", str(clip))
        captures[matchup] = {"frames": count, "video": clip.name, "benchmark": example[matchup], "capture": result}
    duration = max(r["frames"] for r in captures.values()) / FPS
    filters = []
    inputs = []
    for index, record in enumerate(captures.values()):
        inputs.extend(["-i", str(output / record["video"])])
        padding = duration - record["frames"] / FPS
        filters.append(f"[{index}:v]tpad=stop_mode=clone:stop_duration={padding:.6f}[v{index}]")
    filters.append("[v0][v1]hstack=inputs=2,format=yuv420p")
    ffmpeg(args.ffmpeg, *inputs, "-filter_complex", ";".join(filters), "-an", "-c:v", "libx264",
           "-crf", "20", "-movflags", "+faststart", str(output / "side-by-side.mp4"))
    (output / "clips.json").write_text(json.dumps(captures, indent=2) + "\n", encoding="utf-8")
    print(output)


if __name__ == "__main__":
    main()
