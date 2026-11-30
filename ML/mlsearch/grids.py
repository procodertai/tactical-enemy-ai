"""Very wide GridSearchCV grids per final-estimator family, sized to the CU budget by priority-ordered thinning.
Keys are final-estimator parameter names (no step prefix)."""
import math
import random

from sklearn.model_selection import ParameterGrid

_LOG = [1e-4, 1e-3, 1e-2, 1e-1, 1, 10, 100, 1000]
_TREE = {
    "max_depth": [2, 3, 4, 5, 6, 8, 10, 14, None], "min_samples_leaf": [1, 2, 3, 5, 8, 12, 20, 40],
    "min_samples_split": [2, 4, 8, 12, 20, 40], "max_features": [0.2, 0.35, 0.5, 0.7, 0.85, 1.0],
    "ccp_alpha": [0.0, 1e-4, 1e-3, 1e-2, 1e-1],
}
_FOREST = {**_TREE, "n_estimators": [50, 100, 200, 400, 700, 1000]}


def _forest():
    # sklearn rejects max_samples with bootstrap=False, so the grid is two sub-grids
    return [{**_FOREST, "bootstrap": [True], "max_samples": [None, 0.5, 0.7, 0.9]}, {**_FOREST, "bootstrap": [False], "max_samples": [None]}]

GRIDS = {
    "DecisionTreeRegressor": {**_TREE, "criterion": ["squared_error", "friedman_mse"], "max_leaf_nodes": [None, 8, 16, 32, 64, 128]},
    "RandomForestRegressor": _forest(),
    "ExtraTreesRegressor": _forest(),
    "XGBRegressor": {
        "learning_rate": [0.005, 0.01, 0.02, 0.03, 0.05, 0.07, 0.1, 0.15, 0.2, 0.3, 0.5], "n_estimators": [100, 200, 300, 500, 800, 1200, 2000],
        "max_depth": [2, 3, 4, 5, 6, 7, 8, 10, 12, 14], "min_child_weight": [1, 2, 3, 5, 8, 12, 20],
        "subsample": [0.5, 0.6, 0.7, 0.8, 0.9, 1.0], "colsample_bytree": [0.4, 0.5, 0.6, 0.7, 0.8, 0.9, 1.0],
        "reg_lambda": [0, 0.1, 0.5, 1, 2, 5, 10, 30], "reg_alpha": [0, 0.01, 0.1, 0.5, 1, 5, 10],
        "gamma": [0, 0.05, 0.1, 0.3, 0.5, 1, 2, 5], "colsample_bylevel": [0.5, 0.7, 0.85, 1.0], "max_delta_step": [0, 1, 3, 10]},
    "LGBMRegressor": {
        "learning_rate": [0.005, 0.01, 0.02, 0.03, 0.05, 0.07, 0.1, 0.15, 0.2, 0.3, 0.5], "n_estimators": [100, 200, 300, 500, 800, 1200, 2000],
        "num_leaves": [7, 15, 23, 31, 47, 63, 95, 127, 255], "max_depth": [-1, 3, 4, 5, 6, 8, 10, 12],
        "min_child_samples": [3, 5, 10, 20, 35, 50, 100], "subsample": [0.5, 0.6, 0.7, 0.8, 0.9, 1.0], "subsample_freq": [1],
        "colsample_bytree": [0.4, 0.5, 0.6, 0.7, 0.8, 0.9, 1.0], "reg_lambda": [0, 0.1, 0.5, 1, 2, 5, 10, 30],
        "reg_alpha": [0, 0.01, 0.1, 0.5, 1, 5, 10], "min_split_gain": [0, 0.01, 0.1, 0.5, 1]},
    "GradientBoostingRegressor": {
        "learning_rate": [0.005, 0.01, 0.02, 0.03, 0.05, 0.07, 0.1, 0.2, 0.3], "n_estimators": [100, 200, 300, 500, 800, 1200],
        "max_depth": [2, 3, 4, 5, 6, 8, 10], "subsample": [0.5, 0.6, 0.7, 0.8, 0.9, 1.0], "min_samples_leaf": [1, 2, 3, 5, 10, 20, 40],
        "min_samples_split": [2, 5, 10, 20], "max_features": [0.3, 0.5, 0.7, 1.0], "ccp_alpha": [0.0, 1e-4, 1e-3, 1e-2],
        "loss": ["squared_error", "huber", "absolute_error"]},
    "KNeighborsRegressor": {"n_neighbors": [1, 2, 3, 4, 5, 6, 8, 10, 12, 16, 20, 30, 50, 80], "weights": ["uniform", "distance"],
                            "p": [1, 1.5, 2, 3], "algorithm": ["auto"]},
    "Ridge": {"alpha": [1e-5, 1e-4, 1e-3, 1e-2, 0.03, 0.1, 0.3, 1, 3, 10, 30, 100, 300, 1000, 1e4]},
    "ElasticNet": {"alpha": [1e-5, 1e-4, 1e-3, 1e-2, 0.03, 0.1, 0.3, 1, 3, 10], "l1_ratio": [0.01, 0.05, 0.1, 0.2, 0.35, 0.5, 0.65, 0.8, 0.9, 0.95, 0.99]},
}
# Most impactful first; fit_to_budget thins from the end of this list.
PRIORITY = {
    "DecisionTreeRegressor": ["max_depth", "min_samples_leaf", "max_leaf_nodes", "max_features", "min_samples_split", "ccp_alpha", "criterion"],
    "RandomForestRegressor": ["max_features", "min_samples_leaf", "max_depth", "n_estimators", "min_samples_split", "max_samples", "bootstrap", "ccp_alpha"],
    "ExtraTreesRegressor": ["max_features", "min_samples_leaf", "max_depth", "n_estimators", "min_samples_split", "max_samples", "bootstrap", "ccp_alpha"],
    "XGBRegressor": ["learning_rate", "n_estimators", "max_depth", "min_child_weight", "subsample", "colsample_bytree", "reg_lambda",
                     "reg_alpha", "gamma", "colsample_bylevel", "max_delta_step"],
    "LGBMRegressor": ["learning_rate", "n_estimators", "num_leaves", "max_depth", "min_child_samples", "subsample", "colsample_bytree",
                      "reg_lambda", "reg_alpha", "min_split_gain", "subsample_freq"],
    "GradientBoostingRegressor": ["learning_rate", "n_estimators", "max_depth", "subsample", "min_samples_leaf", "max_features",
                                  "min_samples_split", "ccp_alpha", "loss"],
    "KNeighborsRegressor": ["n_neighbors", "weights", "p", "algorithm"],
}
_SKIP = {"n_jobs", "random_state", "verbose", "verbosity", "nthread", "seed", "cv"}
_FRACTION = ("subsample", "colsample", "ratio", "max_samples")


def _sorted(vals):
    return vals if any(isinstance(v, str) for v in vals) else sorted(vals, key=lambda v: (v is None, v or 0))


def subgrids(grid):
    return grid if isinstance(grid, list) else [grid]


def anchor(grid, params):
    """Add TPOT's own value as a level on every multi-level axis (single-level axes are fixed by design, e.g. bootstrap in a
    sub-grid), so TPOT's configuration is one of the combinations."""
    def one(g):
        return {k: (_sorted(v + [params[k]]) if len(v) > 1 and k in params and params[k] not in v else list(v)) for k, v in g.items()}
    return [one(g) for g in grid] if isinstance(grid, list) else one(grid)


def wide_grid(family, params=None):
    """params: the final estimator's get_params() (TPOT's values): anchors known grids; the fallback grid for other
    families uses the first 3 positive numeric params in dict order (not ranked by impact) at x{0.1,0.3,1,3,10}."""
    if family in GRIDS:
        return anchor(GRIDS[family], params or {})
    if params is None:
        raise ValueError(f"no grid for {family} and no params given")
    nums = [(k, v) for k, v in params.items()
            if k not in _SKIP and isinstance(v, (int, float)) and not isinstance(v, bool) and v > 0][:3]
    grid = {}
    for k, v in nums:
        vals = [v * m for m in (0.1, 0.3, 1, 3, 10)]
        vals = [min(x, 1.0) for x in vals] if any(f in k for f in _FRACTION) else vals
        grid[k] = sorted({max(1, round(x)) for x in vals}) if isinstance(v, int) else sorted(set(vals))
    return grid


def size(grid):
    return sum(math.prod(len(v) for v in g.values()) for g in subgrids(grid))


def chunks(grid, chunk_size, seed=None):
    combos = list(ParameterGrid(grid))  # deterministic order
    if seed is not None:
        random.Random(seed).shuffle(combos)  # early chunks then represent the whole grid's cost
    return [combos[i:i + chunk_size] for i in range(0, len(combos), chunk_size)]


def _corner(g):
    return {k: _sorted(v)[-1] if not any(isinstance(x, str) for x in v) else v[-1] for k, v in g.items()}


def stratified_sample(grid, n, seed=20261128):
    """The all-maximum (expensive) corner of every sub-grid plus seeded random combinations, n in total (at least one corner each)."""
    pg = ParameterGrid(grid)
    out = [_corner(g) for g in subgrids(grid)]
    for i in random.Random(seed).sample(range(len(pg)), min(len(pg), n)):
        if pg[i] not in out:
            out.append(pg[i])
    return out[:max(n, len(subgrids(grid)))]


def cap_combinations(grid, n, keep, seed=20261128):
    """Sample whole combinations when a Cartesian grid cannot fit the cap."""
    # Start with the closest available configuration to the estimator's current settings.
    anchors = [{k: keep[k] if k in keep and keep[k] in vals else vals[0] for k, vals in g.items()}
               for g in subgrids(grid)]
    sample = []
    for combo in anchors + stratified_sample(grid, n + len(anchors), seed):
        if combo not in sample:
            sample.append(combo)
        if len(sample) == n:
            break
    return [{k: [v] for k, v in combo.items()} for combo in sample]


def fit_to_budget(grid, seconds_per_combo, cu_per_hour, remaining_cu, priority=None, keep=None, max_combos=None):
    """Drop levels from the lowest-priority axes first (evenly: always remove the interior level whose neighbours are
    closest) until the estimated CU fits. Ends and the `keep` (TPOT) values are never dropped.
    Returns (grid, notes). If nothing is left to drop the result may still exceed the budget; the caller checks."""
    if isinstance(grid, list):  # each sub-grid gets its share of the budget
        tot = size(grid)
        res = [fit_to_budget(g, seconds_per_combo, cu_per_hour, remaining_cu * size(g) / tot, priority, keep,
                             None if max_combos is None else max(1, max_combos * size(g) // tot)) for g in grid]
        return [r[0] for r in res], [f"sub-grid {i}: {n}" for i, r in enumerate(res) for n in r[1]]
    keep = keep or {}
    grid = {k: list(v) for k, v in grid.items()}
    order = [k for k in reversed(priority or list(grid)) if k in grid] + [k for k in grid if k not in (priority or [])]
    order = list(dict.fromkeys(order))
    notes = []

    def cost():
        return size(grid) * seconds_per_combo / 3600 * cu_per_hour

    def fits():
        return cost() <= remaining_cu and (max_combos is None or size(grid) <= max_combos)

    for k in order:
        before, pos = len(grid[k]), list(range(len(grid[k])))  # pos: original level positions, to thin evenly
        while not fits():
            vals = grid[k]
            prot = {0, len(vals) - 1} | {i for i, v in enumerate(vals) if k in keep and v == keep[k]}
            cand = [i for i in range(1, len(vals) - 1) if i not in prot]
            if not cand:
                break
            i = min(cand, key=lambda i: (pos[i + 1] - pos[i - 1], abs(i - len(vals) / 2)))
            del vals[i], pos[i]
        if len(grid[k]) < before:
            notes.append(f"{k}: {before} -> {len(grid[k])} levels")
        if fits():
            break
    return grid, notes

