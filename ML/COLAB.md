# Colab operator runbook

For the worker that drives Colab with Playwright. The user logs in to Google once; the worker never types the user's password, 2FA code or any credential. Budget: 97.05 CU total = about 10 reserve (never spent), 25 TPOT, 55 GridSearchCV, 7 smoke and retries.

## Before launching

1. Check the Drive folder `My Drive/last-light-ml/` has `ML/` (copy of the repo's `ML/` folder, without `tests/`) and `ml-data/actions.parquet` + `ml-data/strategy.parquet` + `ml-data/trials.parquet` (v2 action trials; the notebooks prepare `trials` and `trials_group` when it is present, and `trials_group` is the one to export as the action model). If not, upload them (Drive web UI, `browser_file_upload`). Parquet never goes in git.
2. Create `last-light-ml/cu_ledger.csv` if missing, header `time,notebook,step,kind,target,cu_spent` and no rows. The notebooks write it themselves (step is `tpot`, `grid` or `smoke`) and compute each launch's `--budget-cu` from it: buckets TPOT 25, grid 55, smoke 7, reserve 10 never offered.
3. Open `ML/notebooks/cpu_search.ipynb` from Drive in Colab (right-click, Open with, Google Colaboratory). If Colab shows a login page or a captcha, stop and go to "Fallback".

## CPU notebook (TPOT and sklearn grids)

4. Runtime > Change runtime type: CPU. Connect.
5. Run cells 1 and 2. Cell 1 mounts Drive first, so the consent popup comes up at once, then builds a uv-managed Python 3.12 venv at `/content/py312` with the exact pins. Colab's own Python may be newer (3.13 as of 2026-11-29); every script runs in that venv through `run()`. The venv lives on the runtime, so re-run cell 1 after a reconnect. The USER approves the Google Drive consent popup; the worker never clicks Allow on a Google account consent screen (if it appears, use the Fallback).
6. Read the CU rate: Runtime > View resources (or the connected-runtime tooltip) and note `CU_PER_HOUR`. Read Colab's current CU balance for `REMAINING_CU`.
7. Edit the top of each launch cell: set `CU_PER_HOUR` and `REMAINING_CU` (Colab's balance). The cell takes the 10 CU reserve off and uses the ledger's bucket balance, whichever is smaller.
8. Run the prepare cell (kinds: `actions`, `strategy`, and for trials data `trials` with `--target-mode raw` and `--target-mode group`; strategy needs `round_outcome` from convert `--rounds`). If it prints "Refusing", stop and report: there is not enough data.
9. Run the TPOT cell. The script times a short sample first and aborts if the estimate exceeds the bucket. Each run is capped at `MAX_MIN_PER_RUN` (600 min) per kind; a provisional ledger row is written at launch and corrected afterwards. If the cell ends before TPOT reports final (cap hit or disconnect), re-run cells 1, 2 and the TPOT cell to continue: finished kinds are skipped, an unfinished kind keeps its log and gets a fresh run from what is left of the bucket. Checkpoints are on Drive, so after a disconnect re-run cells 1, 2 and the same cell (it resumes).
10. Run the sklearn grid cell. It prints the total fit count and estimated CU before fitting, and stops on its own if the budget would be exceeded (exit code 2: resume later with more budget).
11. The launch cells append the real spend to `cu_ledger.csv` themselves (grid: `spent_cu` from `grid_<target>_done.json`; TPOT: wall hours x `CU_PER_HOUR`). Check the new rows exist; if a cell died before writing, append the row by hand.
12. Run the evaluate cell and save the printed report. Disconnect and delete the runtime when done.

## GPU notebook (XGBoost and LightGBM grids)

13. Open `ML/notebooks/gpu_search.ipynb`. Runtime > Change runtime type, GPU priority: pick G4. If no G4 can be assigned within 20 minutes, switch to A100; if that fails too, L4. Record the GPU name that cell 1 prints in the ledger.
14. Repeat steps 5 to 7, then run the grid cell. Only targets whose family is XGBRegressor or LGBMRegressor run here; the others print "belongs to the CPU notebook". If LightGBM reports its GPU build failed, it retries on CPU and says so: stop that GPU runtime and run the LGBM grid in the CPU notebook instead.
    After those targets, the cell also runs a forced XGBoost grid per kind (`--target family --family XGBRegressor`, files `grid_xgbregressor_*`), whatever TPOT picked.
15. Check the ledger rows, disconnect the runtime. Do not run evaluate here: it refits every family with CV and runs in the CPU notebook (step 12) after the GPU grids are done.

## Rules

- Never spend the last 10 CU. Never start a launch whose estimate exceeds the bucket's remaining CU. If a run aborts on budget, report and stop; do not raise the budget yourself.
- Never edit the ledger except to add a missing row. Read the GPU's CU/hour from Colab each time; it differs by GPU.
- Results to hand back from Drive: `out/eval/<kind>/results.csv`, `offpolicy.json`, `report.md`, `out/tpot/<kind>/tpot_summary.json`, `out/grid/<kind>/grid_*_best.json`, the best model files, and `cu_ledger.csv`. Everything is on Drive; nothing is committed by the worker.

## Fallback

If login, a captcha or any permission prompt blocks automation, stop. Tell the user the exact notebook and cell to run; the user opens it in their own browser and clicks Run all (Runtime > Run all is fine after the two numbers are set at the top of the launch cells). The user types their own password. The worker then reads results from Drive.

## Kaggle (CPU stages: TPOT and sklearn grids)

Since 2026-11-29 the CPU stages run on Kaggle instead of the Colab CPU notebook. Colab stops when the user's machine sleeps; a Kaggle commit ("Save & Run All") keeps running for up to 12 h. Kaggle CPU is free, so budgets are wall hours (`--cu-per-hour 1`), not Colab CU. The GPU grids stay on Colab (steps 13-15).

1. The user signs in to Kaggle and verifies a phone number (Settings), which is needed for Internet in notebooks.
2. Dataset `last-light-ml`: upload `Artifacts/kaggle/last-light-ml.zip` (folders `ML/` without tests and `ml-data/*.parquet`). To rebuild it: copy `ML/` without `tests/`, `__pycache__/` and `notebooks/`, plus `Artifacts/ml-data/*.parquet`, then zip. Keep the dataset private.
3. Import `ML/notebooks/kaggle_actions.ipynb` and `kaggle_strategy.ipynb` as two notebooks. The action notebook defaults to `trials_group` and requires `ml-data/trials.parquet` in the dataset. In each notebook, add the dataset as input, set Internet ON and Accelerator None, then Save Version → Save & Run All. Each runs prepare followed by TPOT for `TPOT_MINUTES` (120).
4. After reviewing the TPOT result, add that notebook's own output as an input (Add Input → Your Work → the notebook's output) and commit again. The notebook sees the earlier `out/tpot/<kind>` and runs the sklearn grids with `GRID_HOURS` per target. XGBoost/LightGBM targets are skipped there; they run on Colab GPU. Copy that kind's `out/prep` and `out/tpot` to Drive `last-light-ml/out/` first.
5. The results are in each version's Output tab (`out/`): download them to `Artifacts/ml-kaggle/<kind>/`.
