# Reinforcement learning in Last Light

Last Light’s reinforcement learning (RL) experiments test whether the guards and the player bot can make better decisions after playing many simulated missions. The **guard policy** learns how to help stop extraction. The **player policy** learns how to restore two terminals and extract alive. Each policy makes high-level decisions for its own character. Unity handles the movement, aiming, shooting, interactions, and squad coordination that carry out those decisions.

## What the agents learn

The experiments use two rule-based baselines. **Utility AI** scores the guard actions available in the current situation and selects one according to its rules. The **rule-based player bot** uses programmed decisions about advancing, fighting, and taking cover. Both also serve as fixed opponents for training.

An RL policy learns from the results of its own decisions. The training input comes from playing missions in Unity. Each decision produces a record of what the agent observed, what it chose, and what happened afterward. A numeric **reward** tells the learner which outcomes the project values. A **checkpoint** saves the policy at a particular point in training so we can test it, share it, or continue training from it.

| | Guard policy | Player policy |
| --- | --- | --- |
| **What it observes** | Its health, ammunition, direct visibility, accepted squad sightings, squad role, and available tactical options | Its health, ammunition, visible or recently remembered guards, nearby cover, terminal progress, and time remaining |
| **What it chooses** | Fire, reload, hold, investigate, take cover, flank, fall back, or support | Advance, engage, reload, take cover, or search |
| **What its reward encourages** | Dealing damage to the player, preserving the selected guard’s health, and stopping the player before extraction | Completing objectives and extracting alive, with smaller incentives for defeating guards and avoiding unnecessary delay |

The guard policy sees information available through its own perception and accepted squad reports. A last known position can make investigation available. Firing still depends on direct visibility, a clear shot, range, and ammunition. One guard uses the learned policy per mission. The selected guard rotates between missions, Utility AI drives its teammates, and the existing squad coordinator remains active.

## How one training decision works

1. **Unity reports an observation** and the legal actions for that moment. That list is called an **action mask**.
2. **The policy chooses one allowed action.** A guard with a recent teammate sighting might choose to investigate. Unity moves it using the existing navigation and checks the normal rules.
3. **Unity advances the mission** and reports the resulting reward. The trainer collects many decisions and uses them to update the policy.

A **training step** is one decision, even when the rules allow only one action. An **episode** is one mission attempt. We track decisions with multiple legal actions alongside total steps because a run dominated by forced actions gives the policy fewer chances to learn which choice works best.

## How Maskable PPO updates a policy

**Maskable PPO** is a version of Proximal Policy Optimization that uses Unity’s action mask. It alternates between gathering gameplay experience and updating the policy. [Original PPO paper](https://arxiv.org/abs/1707.06347) · [Maskable PPO documentation](https://sb3-contrib.readthedocs.io/en/v2.7.1/modules/ppo_mask.html)

### The actor and the critic

The **actor** assigns probabilities to actions. The **critic** estimates how much future reward the agent can expect from the current observation.

Suppose a guard’s actor assigns Fire, Investigate, and Take Cover probabilities of 50%, 30%, and 20%. The guard has a teammate’s last known position but no direct view, so Unity masks Fire. The remaining probabilities become **60% Investigate and 40% Take Cover**. During training, the actor samples from those choices. During evaluation, it picks the highest-probability legal action. [Maskable PPO documentation](https://sb3-contrib.readthedocs.io/en/v2.7.1/modules/ppo_mask.html)

### Advantage and delayed rewards

Suppose the guard chooses Investigate and earns little reward immediately. A few decisions later, the squad intercepts the player. **Generalized Advantage Estimation (GAE)** uses rewards and the critic’s estimates across several steps to judge the earlier choice. The *advantage* estimates how much better or worse the observed play turned out than the critic expected. A positive advantage pushes the actor toward choosing Investigate more often in similar situations. A negative advantage pushes it away. The critic also updates its estimate of future reward. [PPO paper](https://arxiv.org/pdf/1707.06347)

### Clipping and the training batch

PPO compares the new probability of the sampled action with the probability it had when the agent chose it. If Investigate goes from **60% to 90%**, the ratio is **1.5**. With the clip setting of **0.2**, this positive-advantage example stops giving extra incentive once the ratio reaches **1.2**. Other decisions in the batch still contribute to the update. [PPO clipping objective](https://arxiv.org/pdf/1707.06347) · [SB3-Contrib implementation](https://github.com/Stable-Baselines-Team/stable-baselines3-contrib/blob/v2.7.1/sb3_contrib/ppo_mask/ppo_mask.py)

Our independent trainer collects **1,024 decisions per update** and makes **five passes** through them in groups of **64**. An 8,192-step run therefore goes through eight rounds of collecting experience and updating the actor and critic. [Trainer settings](../../ML/guard_rl/run.py)

## Independent training and joint fine-tuning

**Independent training** gives each side a stable opponent. The guard learns against a combat-capable rule-based player that can shoot, reload, and retry blocked routes. In this setup the bot usually tries to extract, and some scenarios have it hunt guards. The player learns against all three original Utility guards. The two runs can be trained separately, and both starting checkpoints can be kept for later comparisons.

**Joint fine-tuning** starts from the two independently trained checkpoints. The learned player faces one learned guard and two Utility teammates. Both policies play a batch of complete matches with their weights fixed. Each records its own decisions and rewards. The trainer then updates both and saves a pair of checkpoints. The player and guard can make different numbers of decisions in the same match. Joint training tests whether adapting to a learned opponent helps either side against a wider set of opponents. The joint match result alone tells us how the two policies performed against each other.

## Why scenario design and rewards matter

The player’s extraction reward makes rushing the terminals a reasonable strategy. Early player PPO sometimes finished without firing. To test whether the player can also fight when pressured, the experiment added a **combat style** and **contested objectives**. A contested scenario places a guard on the approach to a terminal or the exit. Combat training gives a small bonus for a verified hit on the guard who recently damaged the player. Extraction and survival still account for more of the reward. The benchmark records how often a player had a chance to return fire, responded, and landed a hit.

The guard’s reward includes damage dealt by the whole squad. That encourages a shared goal, but a high reward can come from damage dealt by Utility teammates. When evaluating the learned guard, look at role, actions, and survival alongside overall mission results.

## How we judge a checkpoint

**Compare policies on matched missions.** Use the same map, scenario, seed, opponent settings, guard slot where relevant, and time limit. Those settings match the starting conditions. Different actions can lead to different routes and fights, which is part of the result. Keep some Substation scenarios for validation and reserve Rail Depot for a final test of transfer to a different map.

| Question | Comparison | Main result to check |
| --- | --- | --- |
| Does the learned guard help? | PPO, original Utility, and masked random against the same player bot | Fewer player extractions on objective missions. Also check player damage and guard survival. |
| Does the learned player improve? | PPO, the rule-based player bot, and masked random against the same Utility squad | More extractions. If the counts tie, compare health and extraction time on cases both policies finished. |
| Did joint fine-tuning help? | Each post-joint checkpoint versus its independent predecessor, against the same fixed opponents | An improvement for that role on held-out cases. Check both roles independently. |
| Did combat training help the player fight under pressure? | Rush and combat checkpoints on the same contested scenarios | More confirmed return-fire hits while maintaining extraction performance. |

**Masked random** chooses randomly among the same available actions. It helps show how much performance comes from the learned choices when the game already filters the illegal ones. `ep_rew_mean` tracks average training reward. Use the held-out results in `comparison.csv` to judge gameplay. Report hunt scenarios, player defeats, blocked routes, and time limits separately so an opponent that never attempts the exit cannot inflate the guard’s extraction result.

## What the runs show so far

- **Guard baseline.** In one 12-case Substation baseline, the player extracted in all nine objective cases against both Utility and masked random. Each policy defeated the player in two of the three hunt cases. This set established a reference for testing PPO and showed why objective and hunt results should be reported separately.
- **Player pilot.** In a 12-case comparison, the combat PPO extracted 11 times, matching the rule-based player. The original PPO extracted nine times. On the six contested cases, both PPO checkpoints extracted five times, and the combat checkpoint landed zero timely hits on its attacker there. The overall extraction result is encouraging, and reliable return fire under pressure is still open.
- **Joint training.** One completed run played 13 matches across two updates and saved both policies after each update. That establishes that the two policies can train and save together. The team still needs matched results against their independent checkpoints to measure the effect of joint training.

The current checkpoints run through the Unity Editor training and evaluation tools. The path to a playable demo is to choose a checkpoint on held-out results, bring its decision logic into the game, and check guard behavior and performance in the Windows build.

For commands and checkpoint sharing, see the [training guide](TRAINING.md). For the exact observations and rewards, see the [technical handoff](HANDOFF.md). For pilot tables and the experiment plan, see the [work log](WORK_LOG.md) and [project plan](PLAN.md).
