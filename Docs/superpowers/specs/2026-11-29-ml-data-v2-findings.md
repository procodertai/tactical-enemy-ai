# ML data v2: audit of the first 300-round dataset (2026-11-29)

Input for re-planning data collection. Data: `Artifacts/ml-logs/20261128T170437Z-61b3f114/` → `Artifacts/ml-data/*.parquet` (actions 83,873 rows, strategy 4,355 segments, 300 rounds, bot Pro 98 / Amateur 102 / Casual 100).

## Modelling result that triggered this
- **Actions:** the best RandomForest scores test RMSE 60.4 against a mean baseline of 65.6 (R² 0.15).
  - The option one-hots carry 2.2% of feature importance.
  - Swapping the option on the same state moves the prediction by a median 4 hp (p90 12 hp), against ~60 hp of label noise.
  - An advantage target (y − V(s), out-of-fold) did not change this: 2.16%, median 3.2 hp.
  - Conclusion: the option signal is too weak in this data.
- **Strategy:** TPOT CV RMSE 66.5 against a label std of 88.6 (R² ≈ 0.44). It is usable, but the data is small.

## Data-quality findings
1. **The label counts guard death twice.**
   - `MLExplore.Swing = dealt − taken − (died ? maxHealth : 0)`. A kill gives taken = 100 plus a death penalty of 100, which is −200.
   - Guard damage to the player is ≤ 10 per 3 s (mean 0.79, variance 4). So the label is in practice "did this guard get hurt or killed": died-part variance 1111, taken variance 873.
   - 70.8% of rows have label 0, and ≥ 5% sit at −200.
2. **Exploration coverage is skewed.**
   - Among explored rows: Hold 69%, Investigate 18%, Fire 10%, Flank 3%.
   - Reload, TakeCover, FallBack and Support are never explored. Support never appears at all.
   - Availability: fire 25%, reload 1%, move 52%.
3. **Overlapping samples.** There are about 5 rows per guard-second (0.2 s tick) and a 3 s outcome window, so about 15 consecutive rows share one outcome. The effective sample size is roughly 5–6k independent decisions, not 84k.
4. **The commit doesn't match the window.** An explored action is held 1 s (`CommitSeconds`), but its outcome is measured over 3 s (`WindowSeconds`), which mixes in the next decisions.
5. **No difficulty coverage.** All 300 rounds are Easy.
6. **Unverified collection conditions.**
   - All data was collected at time-scale 4×. The time-scale check (4× vs 1× equivalence) has never been run.
   - The bot tier sanity check (Pro/Amateur/Casual really differ) has never been run.
7. **Strategy shares the issues** of the double-counted death penalty and Easy-only coverage. Its segment lengths vary (`label_swing_per_s` normalises by duration).

## Open decision (blocks the plan)
What makes a guard decision "good", which sets the new label and window. Claude's proposal, not yet approved:
- **Action:** 1·damage to player − 0.5·damage taken − 50 if the guard dies, with death counted once.
- **Strategy:** the squad sum per segment plus a round-outcome term.
