"""Export the MaskablePPO guard actor for the Unity player."""

import argparse
import hashlib
import json
from pathlib import Path

import numpy as np
from sb3_contrib import MaskablePPO
from torch import nn

from run import ACTIONS, FEATURES, ROOT


def export_layer(layer, inputs, outputs):
    if not isinstance(layer, nn.Linear) or (layer.in_features, layer.out_features) != (inputs, outputs):
        raise ValueError(f"Expected a Linear({inputs}, {outputs}) actor layer.")
    return {"weights": layer.weight.detach().flatten().tolist(), "bias": layer.bias.detach().tolist()}


def save(path, value):
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(json.dumps(value, allow_nan=False, separators=(",", ":")) + "\n", encoding="utf-8")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("checkpoint", type=Path)
    parser.add_argument("--output", type=Path, default=ROOT / "Assets/TacticalGame/Resources/GuardPpoUpdate128.json")
    parser.add_argument("--parity", type=Path, help="Write reference actions for Unity's parity check.")
    args = parser.parse_args()

    model = MaskablePPO.load(args.checkpoint, device="cpu")
    policy = model.policy
    features = FEATURES["guard"]
    actions = len(ACTIONS["guard"])
    if model.observation_space.shape != (features,) or getattr(model.action_space, "n", None) != actions:
        raise ValueError("Expected the guard observation and action spaces.")
    layers = list(policy.mlp_extractor.policy_net)
    if len(layers) != 4 or not isinstance(layers[1], nn.Tanh) or not isinstance(layers[3], nn.Tanh):
        raise ValueError("Expected two tanh layers in the guard actor.")
    actor = {
        "schema": 1,
        "checkpoint_sha256": hashlib.sha256(args.checkpoint.read_bytes()).hexdigest(),
        "first": export_layer(layers[0], features, 64),
        "second": export_layer(layers[2], 64, 64),
        "actions": export_layer(policy.action_net, 64, actions),
    }
    save(args.output, actor)

    if args.parity:
        rng = np.random.default_rng(128)
        cases = []
        for bits in range(1, 1 << actions):
            mask = np.array([bool(bits & (1 << i)) for i in range(actions)])
            for _ in range(4):
                observation = rng.random(features, dtype=np.float32)
                observation[3:5] = rng.integers(0, 2, 2)
                observation[6:8] = rng.integers(0, 2, 2)
                observation[9:16] = rng.integers(0, 2, 7)
                observation[16:20] = 0
                observation[16 + rng.integers(4)] = 1
                observation[-actions:] = mask
                action = model.predict(observation, deterministic=True, action_masks=mask)[0]
                cases.append({"observation": observation.tolist(), "mask": bits, "action": int(action.item())})
        save(args.parity, {"cases": cases})


if __name__ == "__main__":
    main()
