# ML tools

`convert_logs.py` validates the game's ML CSV logs and writes Parquet. From the repo root:

    uv run --python 3.12 --with-requirements ML/requirements.txt python ML/convert_logs.py

Defaults: reads `Artifacts/ml-logs/*/{actions,strategy}.csv`, writes `Artifacts/ml-data/*.parquet`. Exit code 1 means validation failed and nothing was written.
Tests: `uv run --python 3.12 --with-requirements ML/requirements.txt pytest ML/tests -q`.

## Training and search

Pinned deps: `requirements-train.txt`. Tests: `uv run --python 3.12 --with-requirements ML/requirements-train.txt pytest ML/tests -q`.

- `prepare.py` filter, encode, split; `run_tpot.py` TPOT search; `run_grid.py` chunked GridSearchCV; `evaluate.py` held-out `results.csv`, `offpolicy.json`, `report.md`; `export_trees.py` tree model to game JSON. `run_grid.py --target family --family XGBRegressor` forces a default-start grid for one named family (files `grid_xgbregressor_*`). Library code: `mlsearch/`.
- Colab: `notebooks/cpu_search.ipynb`, `notebooks/gpu_search.ipynb`, operator runbook `COLAB.md`, CU ledger helper `mlsearch/ledger.py`.
- Details and the order of the steps: `Docs/ML_AI.md`, section "Training and search".

`prepare.py --target-mode advantage` (default `raw`) trains the models on y - V(s) instead of y, where V is a HistGradientBoostingRegressor on the state features only (no option one-hots), out-of-fold on train rows with the splits.json folds and fit on all train rows for test. It writes to `<out>/<kind>_adv` with extra `y_raw_train/test.parquet` and `v_test.parquet`; RMSE is then on the advantage, `evaluate.py` reads the raw labels for the off-policy check, and `export_trees.py` takes the switch margin from the raw label std. `run_grid.py --target family` runs without `--tpot`.

## Trials kind and strategy v2

- `prepare.py --kind trials` reads `trials.parquet` (option replays grouped by `group_id`). It drops invalid groups and forced rows, uses `sample_weight` and rejects mixed schemas or simulation steps. The spec says `kind: actions`, `source: trials`, so `export_trees.py` writes `action_model.json`.
- `--target-mode group` writes to `<out>/trials_group`. It drops groups with fewer than two options, averages replicates per option, and subtracts the group mean reward. `raw` keeps the original rewards and single-option groups in `<out>/trials`.
- Every prepare writes `groups_test.parquet`. `evaluate.py` uses it for `pairwise_acc` and `n_pairs` in `offpolicy.json` and `report.md` (trials only, |dy| >= 1, ties count as wrong; other kinds report "not applicable").
- The action model leaves out `prev_action, held_s, commit_age_s, explored, propensity, contact_age_s, heard_noise` (`data.EXCLUDE_ACTION_FEATURES`). Trial setup influences those values. The C# `MLFeatureEncoder` follows the exported feature list.
- Strategy target is now `target_v2 = (dmg_dealt - 0.5*dmg_taken - 50*deaths)/duration_s + outcome_bonus/round_duration_s` (bonus +100 Lost, -100 Won, 0 Timeout). It needs `round_outcome` and `round_duration_s`: convert with `--rounds Artifacts/bot-rounds/rounds.csv`.
- `shift_check.py --trials ... --v1 ...` lists state features with KS D > 0.2 or |share diff| > 0.15 in `Artifacts/ml-checks/shift.txt` and prints `WARN`; prepare runs it for trials when `actions.parquet` is next to `trials.parquet`.
- `pilot_power.py --data trials.parquet --seconds-per-group S --budget-hours 2` reports pair coverage and detectable differences in `Artifacts/ml-checks/pilot.txt`. Its verdict uses the most frequent pair. PASS requires an observed reward difference, a detectable difference of at most 10 points in budget, and a 5-point projection within 24 hours.
