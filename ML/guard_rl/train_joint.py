"""Fine-tune a player and a guard PPO checkpoint in the same Unity matches."""

import argparse
from dataclasses import dataclass
from datetime import datetime, timezone
import json
from pathlib import Path

from gymnasium import spaces
import numpy as np
from sb3_contrib import MaskablePPO
from sb3_contrib.common.maskable.buffers import MaskableRolloutBuffer
from stable_baselines3.common.logger import configure
import torch

from run import ACTIONS, EVAL_SEED_START, FEATURES, PROTOCOL, ROOT, UnityConnection, append_row


@dataclass(frozen=True)
class Decision:
    observation: np.ndarray
    mask: np.ndarray
    action: int
    value: float
    log_probability: float
    episode_start: bool


def load_policy(role, path, output):
    model = MaskablePPO.load(path, device="cpu")
    observation = spaces.Box(0, 1, shape=(FEATURES[role],), dtype=np.float32)
    action = spaces.Discrete(len(ACTIONS[role]))
    if model.observation_space != observation or model.action_space != action:
        raise ValueError(f"{path} does not match the {role} checkpoint layout.")
    model.set_logger(configure(str(output / role), ["csv"]))
    return model


@torch.no_grad()
def decide(model, message, episode_start):
    observation = np.asarray(message["observation"], dtype=np.float32)
    bits = message["mask"]
    if not model.observation_space.contains(observation) or not 0 < bits < (1 << model.action_space.n):
        raise RuntimeError(f"Invalid {message['agent']} observation or mask.")
    mask = np.array([bool(bits & (1 << i)) for i in range(model.action_space.n)])
    if not np.array_equal(observation[-mask.size:], mask):
        raise RuntimeError(f"{message['agent']} observation and action mask disagree.")
    tensor, _ = model.policy.obs_to_tensor(observation)
    action, value, log_probability = model.policy(tensor, action_masks=mask)
    selected = int(action.item())
    if not mask[selected] or not np.isfinite([value.item(), log_probability.item()]).all():
        raise RuntimeError(f"{message['agent']} policy returned an invalid action or estimate.")
    return Decision(observation, mask, selected, value.item(), log_probability.item(), episode_start)


def play_episode(connection, policies, seed, guard_index, batches):
    pending = {}
    counts = dict.fromkeys(policies, 0)
    returns = dict.fromkeys(policies, 0.0)

    def complete(role, reward):
        if not np.isfinite(reward):
            raise RuntimeError(f"Non-finite reward from Unity for {role}.")
        batches[role].append((pending.pop(role), reward))
        returns[role] += reward

    connection._send("reset", seed=seed, guard=guard_index)
    while True:
        message = connection._receive()
        if message["kind"] == "episode_end":
            if pending.keys() != policies.keys():
                raise RuntimeError("The match ended before both policies acted.")
            complete("player", message["playerReward"])
            complete("guard", message["guardReward"])
            return {
                "seed": seed, "guard": message["guard"], "scenario": message["scenario"],
                "outcome": message["outcome"], "frames": message["frames"], "objectives": message["objectives"],
                "player_hp": message["playerHealth"], "guard_hp": message["guardHealth"],
                "guards_down": message["guardsDown"], "player_shots": message["shotsFired"],
                "return_fire_opportunities": message["returnFireOpportunities"],
                "return_fire_responses": message["returnFireResponses"], "return_fire_hits": message["returnFireHits"],
                "player_decisions": counts["player"], "guard_decisions": counts["guard"],
                "player_return": returns["player"], "guard_return": returns["guard"],
            }
        role = message.get("agent")
        if message["kind"] != "decision" or role not in policies:
            raise RuntimeError(f"Unexpected Unity response {message['kind']} for {role}.")
        first = role not in pending
        if not first:
            complete(role, message["reward"])
        elif message["reward"] != 0:
            raise RuntimeError(f"Unity sent a reward before {role} acted.")
        decision = decide(policies[role], message, first)
        pending[role] = decision
        counts[role] += 1
        connection._send("step", action=decision.action)


def update_policy(model, samples, update, total_updates):
    buffer = MaskableRolloutBuffer(len(samples), model.observation_space, model.action_space,
                                   device=model.device, gae_lambda=model.gae_lambda, gamma=model.gamma)
    for decision, reward in samples:
        buffer.add(
            decision.observation[None, :], np.array([[decision.action]]),
            np.array([reward], dtype=np.float32), np.array([decision.episode_start]),
            torch.tensor([decision.value]), torch.tensor([decision.log_probability]),
            action_masks=decision.mask,
        )
    # Each batch ends at a mission boundary. The configured horizon ends the training episode too.
    buffer.compute_returns_and_advantage(last_values=torch.zeros(1), dones=np.ones(1, dtype=bool))
    model.rollout_buffer = buffer
    model.num_timesteps += len(samples)
    model._update_current_progress_remaining(update - 1, total_updates)
    original_size = model.batch_size
    minibatch = max(2, min(original_size, len(samples)))
    # Advantage normalization needs at least two samples in every minibatch.
    while minibatch > 2 and len(samples) % minibatch == 1:
        minibatch -= 1
    model.batch_size = len(samples) if len(samples) % minibatch == 1 else minibatch
    try:
        model.train()
    finally:
        model.batch_size = original_size
    if any(not torch.isfinite(parameter).all() for parameter in model.policy.parameters()):
        raise RuntimeError("PPO update produced non-finite policy parameters.")
    model.logger.dump(model.num_timesteps)
    model.policy.set_training_mode(False)


def save_pair(output, policies, update, report):
    target = output / f"update-{update:03d}"
    staging = output / f".{target.name}"
    staging.mkdir()
    for role, model in policies.items():
        model.save(staging / f"{role}_ppo.zip")
    (staging / "summary.json").write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
    staging.rename(target)
    return target


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--unity", type=Path, required=True, help="Path to the Unity Editor executable")
    parser.add_argument("--player-model", type=Path, required=True)
    parser.add_argument("--guard-model", type=Path, required=True)
    parser.add_argument("--steps-per-update", type=int, default=1024,
                        help="Minimum new decisions for each role before both policies update")
    parser.add_argument("--updates", type=int, default=4)
    parser.add_argument("--max-matches-per-update", type=int, default=256)
    parser.add_argument("--seed", type=int, default=45)
    parser.add_argument("--horizon", type=int, default=90, help="Match time limit in simulated seconds")
    parser.add_argument("--player-style", choices=("standard", "combat"), default="combat")
    parser.add_argument("--scenario", choices=("standard", "mixed", "pressure"), default="mixed")
    args = parser.parse_args()
    for path in (args.unity, args.player_model, args.guard_model):
        if not path.is_file():
            parser.error(f"File does not exist: {path}")
    if args.steps_per_update < 2 or args.updates < 1 or args.max_matches_per_update < 1:
        parser.error("Require at least two steps per update, one update, and one match per update.")
    if not 0 <= args.seed < EVAL_SEED_START or not 1 <= args.horizon <= 360:
        parser.error("Require a training seed below 1000000 and a horizon between 1 and 360 seconds.")

    args.agent, args.opponent, args.map = "joint", "utility", "Substation"
    stamp = datetime.now(timezone.utc).strftime("%Y%m%dT%H%M%S%fZ")
    output = ROOT / "Artifacts" / "guard-rl" / f"joint-{stamp}"
    output.mkdir(parents=True)
    print(f"Joint run output {output}", flush=True)
    torch.set_num_threads(2)
    policies = {
        "player": load_policy("player", args.player_model, output),
        "guard": load_policy("guard", args.guard_model, output),
    }
    initial = {role: model.num_timesteps for role, model in policies.items()}
    manifest = {key: str(value.resolve()) if isinstance(value, Path) else value for key, value in vars(args).items()}
    manifest.update(protocol=PROTOCOL, initial_training_steps=initial)
    (output / "manifest.json").write_text(json.dumps(manifest, indent=2) + "\n", encoding="utf-8")
    for model in policies.values():
        model.policy.set_training_mode(False)

    rng = np.random.default_rng(args.seed)
    np.random.seed(args.seed)
    torch.manual_seed(args.seed)
    matches = 0
    connection = UnityConnection(args, output)
    try:
        for update in range(1, args.updates + 1):
            batches = {role: [] for role in policies}
            batch_matches = 0
            while min(map(len, batches.values())) < args.steps_per_update:
                if batch_matches == args.max_matches_per_update:
                    counts = {role: len(rows) for role, rows in batches.items()}
                    raise RuntimeError(f"Decision target unmet after {batch_matches} matches. Collected {counts}.")
                seed = int(rng.integers(0, EVAL_SEED_START))
                result = play_episode(connection, policies, seed, matches, batches)
                matches += 1
                batch_matches += 1
                append_row(output / "matches.csv", {"update": update, "match": matches, **result})

            for role, model in policies.items():
                update_policy(model, batches[role], update, args.updates)
            report = {
                "update": update, "matches_in_update": batch_matches, "total_matches": matches,
                "new_decisions": {role: len(rows) for role, rows in batches.items()},
                "total_training_steps": {role: model.num_timesteps for role, model in policies.items()},
            }
            saved = save_pair(output, policies, update, report)
            print(f"Update {update}/{args.updates} saved both checkpoints to {saved}", flush=True)
            print(report, flush=True)
    finally:
        connection.close()


if __name__ == "__main__":
    main()
