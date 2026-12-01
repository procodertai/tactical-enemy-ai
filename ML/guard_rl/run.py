"""Headless Last Light environment, MaskablePPO training, and paired evaluation."""

import argparse
import csv
from importlib.metadata import version
import json
import os
from pathlib import Path
import socket
import subprocess
import time
from datetime import datetime, timezone

import gymnasium as gym
import numpy as np
import torch
from sb3_contrib import MaskablePPO
from stable_baselines3.common.callbacks import CheckpointCallback


ROOT = Path(__file__).resolve().parents[2]
ACTIONS = {
    "guard": ("Reload", "Fire", "Hold", "Investigate", "TakeCover", "Flank", "FallBack", "Support"),
    "player": ("Advance", "Engage", "Reload", "TakeCover", "Search"),
}
FEATURES = {"guard": 28, "player": 17}
PROTOCOL = 3
MAPS = ("Substation", "RailDepot")
EVAL_SEED_START = 1_000_000


class UnityConnection:
    def __init__(self, args, output):
        self.log = output / "unity.log"
        self.conn = self.reader = self.process = None
        capture = getattr(args, "capture", None)
        graphics = ["-nographics"] if capture is None else ["-guardRlCapture", str(capture.resolve())]
        try:
            with socket.socket(socket.AF_INET, socket.SOCK_STREAM) as server:
                server.bind(("127.0.0.1", 0))
                server.listen(1)
                server.settimeout(1)
                self.process = subprocess.Popen(
                    [
                        str(args.unity.resolve()), "-batchmode", *graphics,
                        "-projectPath", str(ROOT),
                        "-executeMethod", "TacticalGame.Editor.GuardRlRunner.RunBatch",
                        "-guardRlPort", str(server.getsockname()[1]), "-guardRlMap", args.map,
                        "-guardRlAgent", args.agent, "-guardRlOpponent", args.opponent,
                        "-guardRlPlayerStyle", args.player_style, "-guardRlScenario", args.scenario,
                        "-guardRlSeconds", str(args.horizon), "-logFile", str(self.log),
                    ],
                    cwd=ROOT,
                    creationflags=subprocess.CREATE_NO_WINDOW if os.name == "nt" else 0,
                )
                deadline = time.monotonic() + 300
                while self.conn is None:
                    if self.process.poll() is not None or time.monotonic() >= deadline:
                        raise RuntimeError(f"Unity failed to start or connect. See {self.log}")
                    try:
                        self.conn, _ = server.accept()
                    except TimeoutError:
                        continue
            self.conn.setsockopt(socket.IPPROTO_TCP, socket.TCP_NODELAY, 1)
            self.conn.settimeout(120)
            self.reader = self.conn.makefile("r", encoding="utf-8")
            self._receive("hello")
        except BaseException:
            self.close()
            raise

    def _send(self, command, **data):
        self.conn.sendall((json.dumps({"command": command, **data}) + "\n").encode("utf-8"))

    def _receive(self, kind=None):
        try:
            line = self.reader.readline()
        except OSError as error:
            raise RuntimeError(f"Unity connection stalled or closed. See {self.log}") from error
        if not line:
            raise RuntimeError(f"Unity disconnected. See {self.log}")
        message = json.loads(line)
        if message["protocol"] != PROTOCOL or (kind is not None and message["kind"] != kind):
            raise RuntimeError(f"Unexpected response {message['kind']} or protocol version. See {self.log}")
        return message

    def close(self):
        try:
            if self.conn is not None:
                try:
                    self._send("close")
                except OSError:
                    pass
                if self.reader is not None:
                    self.reader.close()
                self.conn.close()
                self.conn = None
        finally:
            if self.process is not None and self.process.poll() is None:
                try:
                    self.process.wait(timeout=12)
                except subprocess.TimeoutExpired:
                    self.process.kill()
                    self.process.wait()


class UnityMission(UnityConnection, gym.Env):
    def __init__(self, args, output):
        feature_count = FEATURES[args.agent]
        self.action_count = len(ACTIONS[args.agent])
        self.observation_space = gym.spaces.Box(0, 1, shape=(feature_count,), dtype=np.float32)
        self.action_space = gym.spaces.Discrete(self.action_count)
        self.output = output
        self.episode_index = self.steps = self.choice_steps = 0
        self.actions = np.zeros(self.action_count, dtype=np.int64)
        self.active = False
        super().__init__(args, output)

    def _observation(self, message, *, terminal=False):
        obs = np.asarray(message["observation"], dtype=np.float32)
        if not self.observation_space.contains(obs):
            raise RuntimeError("Unity returned an observation outside the agreed schema.")
        bits = message["mask"]
        if not terminal and not 0 < bits < 1 << self.action_count:
            raise RuntimeError(f"Unity returned an invalid action mask {bits}.")
        self.mask = np.array([bool(bits & (1 << i)) for i in range(self.action_count)])
        if not terminal and not np.array_equal(obs[-self.action_count:], self.mask):
            raise RuntimeError("Observation action availability differs from the mask.")
        return obs

    def action_masks(self):
        return self.mask.copy()

    def reset(self, *, seed=None, options=None):
        if self.active:
            raise RuntimeError("Reset is allowed between episodes.")
        super().reset(seed=seed)
        options = options or {}
        episode_seed = options.get("episode_seed")
        if episode_seed is None:
            episode_seed = int(self.np_random.integers(0, EVAL_SEED_START))
        guard = options.get("guard", self.episode_index)
        self._send("reset", seed=episode_seed, guard=guard)
        data = self._receive("reset")
        self.episode_index += 1
        self.episode_seed = episode_seed
        self.episode_steps = self.episode_choices = 0
        self.episode_reward = 0.0
        self.active = True
        return self._observation(data), {"guard": data["guard"]}

    def step(self, action):
        action = int(action)
        if not self.active:
            raise RuntimeError("Call reset before stepping.")
        if action < 0 or action >= self.action_count or not self.mask[action]:
            raise ValueError(f"Action {action} is masked in the current state.")
        self.actions[action] += 1
        return self._step(action)

    def step_baseline(self):
        if not self.active:
            raise RuntimeError("Call reset before stepping.")
        return self._step(-1)

    def _step(self, action):
        choices = int(self.mask.sum() > 1)
        self._send("step", action=action)
        data = self._receive("step")
        if not np.isfinite(data["reward"]):
            raise RuntimeError("Unity returned a non-finite reward.")
        self.steps += 1
        self.choice_steps += choices
        self.episode_steps += 1
        self.episode_choices += choices
        self.episode_reward += data["reward"]
        done = bool(data["outcome"])
        self.active = not done
        if done:
            row = {
                "seed": self.episode_seed, "guard": data["guard"], "outcome": data["outcome"],
                "frames": data["frames"], "player_hp": data["playerHealth"], "guard_hp": data["guardHealth"],
                "objectives": data["objectives"], "guards_down": data["guardsDown"], "shots_fired": data["shotsFired"],
                "scenario": data["scenario"],
                "return_fire_opportunities": data["returnFireOpportunities"],
                "return_fire_responses": data["returnFireResponses"], "return_fire_hits": data["returnFireHits"],
                "return_fire_bonus": data["returnFireBonus"],
                "reward": self.episode_reward,
                "decisions": self.episode_steps, "choice_decisions": self.episode_choices,
            }
            data["episode_result"] = row
            append_row(self.output / "episodes.csv", row)
        truncated = data["outcome"] in ("Horizon", "RouteBlocked")
        return self._observation(data, terminal=done), data["reward"], done and not truncated, truncated, data

def append_row(path, row):
    exists = path.exists()
    with path.open("a", newline="", encoding="utf-8") as file:
        writer = csv.DictWriter(file, fieldnames=list(row))
        if not exists:
            writer.writeheader()
        writer.writerow(row)


def play_episode(env, mode, episode_seed, guard, model=None):
    rng = np.random.default_rng(episode_seed)
    obs, _ = env.reset(options={"episode_seed": episode_seed, "guard": guard})
    while True:
        if mode in ("utility", "player_bot"):
            obs, _, terminated, truncated, info = env.step_baseline()
        else:
            mask = env.action_masks()
            if model is not None:
                action, _ = model.predict(obs, deterministic=True, action_masks=mask)
            else:
                action = rng.choice(np.flatnonzero(mask))
            obs, _, terminated, truncated, info = env.step(action)
        if terminated or truncated:
            return {"mode": mode, **info["episode_result"]}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("mode", choices=("smoke", "train", "eval"))
    parser.add_argument("--unity", type=Path, required=True, help="Path to the Unity Editor executable")
    parser.add_argument("--agent", choices=tuple(ACTIONS), default="guard")
    parser.add_argument("--opponent", choices=("scripted", "bot", "utility"),
                        help="Use bot or scripted against the guard policy, utility against the player policy")
    parser.add_argument("--map", choices=MAPS, default="Substation")
    parser.add_argument("--player-style", choices=("standard", "combat"), default="standard",
                        help="Combat lets an engagement finish and rewards damage to a recent attacker")
    parser.add_argument("--scenario", choices=("standard", "mixed", "pressure"), default="standard",
                        help="For player runs, include contested objectives in some or all episodes")
    parser.add_argument("--steps", type=int, default=4096, help="Training decisions to add in this run")
    parser.add_argument("--seed", type=int)
    parser.add_argument("--pairs", type=int, default=6)
    parser.add_argument("--horizon", type=int, default=90, help="Episode limit in simulated seconds")
    parser.add_argument("--model", type=Path, help="Local MaskablePPO checkpoint for matched evaluation")
    parser.add_argument("--reference-model", type=Path, help="Optional second checkpoint evaluated on the same cases")
    parser.add_argument("--resume", type=Path, help="Local MaskablePPO checkpoint to continue training from")
    args = parser.parse_args()
    if args.opponent is None:
        args.opponent = "utility" if args.agent == "player" else "scripted"
    if (args.agent == "player") != (args.opponent == "utility"):
        parser.error("Use utility for player training and bot or scripted for guard training.")
    if args.agent != "player" and (args.player_style != "standard" or args.scenario != "standard"):
        parser.error("Player style and pressure scenarios require --agent player.")
    if args.seed is None:
        args.seed = 42 if args.mode == "train" else EVAL_SEED_START + 100
    if not args.unity.is_file():
        parser.error(f"Editor executable not found at {args.unity}")
    if not 0 <= args.seed < 1_000_000_000 or args.steps < 1 or args.pairs < 1 or not 1 <= args.horizon <= 360:
        parser.error("Require 0 <= seed < 1 billion, a positive steps and pairs count, and 1–360 seconds.")
    if args.mode == "train" and args.map != "Substation":
        parser.error("Training is restricted to Substation. Rail Depot is for evaluation.")
    if args.mode == "eval" and (args.seed < EVAL_SEED_START or args.seed + args.pairs > 1_000_000_000):
        parser.error("Use evaluation seeds from 1000000 to 999999999.")
    if args.model is not None and (args.mode != "eval" or not args.model.is_file()):
        parser.error("--model must point to an existing local checkpoint and is only for eval.")
    if args.reference_model is not None and (args.model is None or not args.reference_model.is_file()):
        parser.error("--reference-model requires --model and an existing second checkpoint.")
    if args.resume is not None and (args.mode != "train" or not args.resume.is_file()):
        parser.error("--resume requires train mode and an existing checkpoint.")

    stamp = datetime.now(timezone.utc).strftime("%Y%m%dT%H%M%S%fZ")
    output = ROOT / "Artifacts" / "guard-rl" / f"{args.mode}-{args.agent}-{stamp}"
    output.mkdir(parents=True)
    print(f"Run output {output}", flush=True)
    manifest = {key: str(value) if isinstance(value, Path) else value for key, value in vars(args).items()}
    manifest.update(
        protocol=PROTOCOL, actions=ACTIONS[args.agent], features=FEATURES[args.agent], torch=torch.__version__,
        gymnasium=version("gymnasium"), stable_baselines3=version("stable-baselines3"),
        sb3_contrib=version("sb3-contrib"),
    )
    git_head = subprocess.run(["git", "rev-parse", "HEAD"], cwd=ROOT, capture_output=True, text=True)
    if git_head.returncode == 0:
        manifest["git_head"] = git_head.stdout.strip()
    (output / "manifest.json").write_text(json.dumps(manifest, indent=2) + "\n", encoding="utf-8")

    torch.set_num_threads(2)
    env = UnityMission(args, output)
    start = time.monotonic()
    try:
        if args.mode == "train":
            if args.resume is None:
                model = MaskablePPO("MlpPolicy", env, device="cpu", seed=args.seed, verbose=1,
                                    n_steps=1024, batch_size=64, n_epochs=5, gamma=0.995, ent_coef=0.01)
            else:
                model = MaskablePPO.load(args.resume, env=env, device="cpu", seed=args.seed)
                print(f"Resuming from {model.num_timesteps} decisions and adding {args.steps}.", flush=True)
            initial_training_steps = model.num_timesteps
            checkpoints = CheckpointCallback(save_freq=8192, save_path=str(output), name_prefix="ppo")
            model.learn(total_timesteps=args.steps, callback=checkpoints, reset_num_timesteps=args.resume is None)
            model.save(output / "ppo")
        else:
            baseline = "utility" if args.agent == "guard" else "player_bot"
            policies = {baseline: None, "random": None}
            for mode, path in (("ppo", args.model), ("ppo_reference", args.reference_model)):
                if path is None:
                    continue
                model = MaskablePPO.load(path, device="cpu")
                if model.observation_space != env.observation_space or model.action_space != env.action_space:
                    raise ValueError(f"Checkpoint {path} does not match the {args.agent} observation and action spaces.")
                policies[mode] = model
            modes = tuple(policies)
            for i in range(args.pairs):
                offset = i % len(modes)
                for mode in modes[offset:] + modes[:offset]:
                    row = play_episode(env, mode, args.seed + i, i, policies[mode])
                    append_row(output / "comparison.csv", row)
                    print(row, flush=True)
            if args.mode == "smoke" and not env.choice_steps:
                raise RuntimeError("Smoke run reached no decisions with multiple legal actions.")
        elapsed = time.monotonic() - start
        summary = {
            "decisions": env.steps, "choice_decisions": env.choice_steps,
            "seconds": round(elapsed, 2), "steps_per_second": round(env.steps / elapsed, 2),
            "selected_actions": dict(zip(ACTIONS[args.agent], env.actions.tolist())),
        }
        if args.mode == "train":
            summary.update(initial_training_steps=initial_training_steps, total_training_steps=model.num_timesteps)
        (output / "summary.json").write_text(json.dumps(summary, indent=2) + "\n", encoding="utf-8")
        print(summary, flush=True)
    finally:
        env.close()


if __name__ == "__main__":
    main()
