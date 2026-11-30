# Guard RL work log

## Branch and first implementation

- Fetched `origin/main`, switched to `main` at `57fc9a5`, and created `codex/guard-rl`. Existing untracked workspace files stayed in place.
- Reused the original squad benchmark's scripted objective route in the headless Unity environment. The same route helper now drives both benchmarks.
- Added an Editor-only action selector for one guard, a versioned observation and mask, and episode reward and reset handling.
- Added a CPU MaskablePPO trainer, CSV and JSON run records, and matched Utility, masked random, and checkpoint evaluation.
- Compiled the game and Editor C# scripts against Unity 6000.6.0f1.

## First connection smoke test

A headless Substation run completed four episodes across Utility and masked random. The bridge processed 251 decisions in 5.92 seconds after Editor startup. Of those, 67 offered more than one action. One route extracted in both arms. The other stalled after the first terminal in both arms. The result verifies communication, reset, and masking and exposes a limitation of the scripted opponent.
