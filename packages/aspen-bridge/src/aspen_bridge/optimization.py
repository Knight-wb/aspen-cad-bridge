"""Warm-COM Sensitivity Sweep & Constrained NSGA-II Pareto Optimizer.

1. 1D / Multi-dimensional parameter sweeps on a warm Aspen Plus COM session
2. Vectorized NSGA-II (Fast Non-Dominated Sort + Crowding Distance + SBX + Polynomial Mutation)
3. TOPSIS Ideal-Point Knee Solution Selection
"""
from __future__ import annotations

import itertools
from typing import Any

import numpy as np

from .com_utils import safe_unit, safe_value
from .convergence_doctor import check_run_healthy, enforce_tolerance, save_clean_snapshot


def run_sensitivity_sweep(
    ap: Any,
    variables: list[dict[str, Any]],
    responses: list[dict[str, str]],
    reinit_on_fail: bool = True,
    max_tolerance: float | None = None,
) -> dict[str, Any]:
    """Run 1D or multi-dimensional parameter sweep on a warm Aspen Plus session."""
    enforce_tolerance(ap, max_tolerance=max_tolerance)
    save_clean_snapshot(ap, tag="pre_sensitivity")
    tree = ap.Tree

    var_nodes = []
    grids = []
    for v in variables:
        node = tree.FindNode(v["path"])
        if node is None:
            raise KeyError(f"Sensitivity variable path not found: {v['path']}")
        var_nodes.append((v["name"], node, bool(v.get("is_int", False)), safe_value(node)))
        grids.append(list(v["values"]))

    resp_meta = []
    for r in responses:
        rnode = tree.FindNode(r["path"])
        resp_meta.append((r["name"], r["path"], safe_unit(rnode) if rnode is not None else ""))

    results: list[dict[str, Any]] = []
    for combo in itertools.product(*grids):
        row: dict[str, Any] = {}
        for (vname, vnode, is_int, _), raw_val in zip(var_nodes, combo):
            cast_val = int(round(raw_val)) if is_int else float(raw_val)
            vnode.Value = cast_val
            row[vname] = cast_val

        ap.Engine.Run2(False)
        ok, uos, _ = check_run_healthy(ap)
        if not ok and reinit_on_fail:
            ap.Reinit()
            ap.Engine.Run2(False)
            ok, uos, _ = check_run_healthy(ap)

        row["converged"] = ok
        row["uosstat2"] = uos
        for rname, rpath, _ in resp_meta:
            rnode = tree.FindNode(rpath)
            val = safe_value(rnode) if ok else None
            row[rname] = float(val) if isinstance(val, (int, float)) else val
        results.append(row)

    for _, vnode, _, base_val in var_nodes:
        if base_val is not None:
            vnode.Value = base_val
    ap.Engine.Run2(False)

    return {
        "variables": [v["name"] for v in variables],
        "response_units": {rname: runit for rname, _, runit in resp_meta},
        "total_points": len(results),
        "converged_points": sum(1 for r in results if r["converged"]),
        "rows": results,
    }


def run_nsga2_pareto_optimization(
    ap: Any,
    decision_vars: list[dict[str, Any]],
    objectives: list[dict[str, Any]],
    constraints: list[dict[str, Any]] | None = None,
    pop_size: int = 16,
    n_generations: int = 8,
    seed: int = 42,
    max_tolerance: float | None = None,
) -> dict[str, Any]:
    """Run constrained NSGA-II multi-objective optimization coupled live to Aspen Plus COM."""
    enforce_tolerance(ap, max_tolerance=max_tolerance)
    save_clean_snapshot(ap, tag="pre_nsga2")
    rng = np.random.default_rng(seed)
    tree = ap.Tree
    constraints = constraints or []

    n_var = len(decision_vars)
    n_obj = len(objectives)
    lows = np.array([float(v["low"]) for v in decision_vars], dtype=float)
    highs = np.array([float(v["high"]) for v in decision_vars], dtype=float)
    is_ints = [bool(v.get("is_int", False)) for v in decision_vars]

    var_nodes = []
    baseline_vals = []
    for v in decision_vars:
        n = tree.FindNode(v["path"])
        if n is None:
            raise KeyError(f"Optimization decision variable path not found: {v['path']}")
        var_nodes.append(n)
        baseline_vals.append(safe_value(n))

    eval_cache: dict[tuple[float, ...], tuple[np.ndarray, float, dict[str, Any]]] = {}
    history_records: list[dict[str, Any]] = []

    def evaluate_individual(x_vec: np.ndarray) -> tuple[np.ndarray, float, dict[str, Any]]:
        key = tuple(int(round(val)) if is_int else round(float(val), 5) for val, is_int in zip(x_vec, is_ints))
        if key in eval_cache:
            return eval_cache[key]

        rec: dict[str, Any] = {}
        for vdef, node, val in zip(decision_vars, var_nodes, key):
            node.Value = val
            rec[vdef["name"]] = val

        ap.Engine.Run2(False)
        ok, uos, _ = check_run_healthy(ap)
        if not ok:
            ap.Reinit()
            ap.Engine.Run2(False)
            ok, uos, _ = check_run_healthy(ap)

        rec["converged"] = ok
        rec["uosstat2"] = uos
        if not ok:
            f_pen = np.full(n_obj, 1e12, dtype=float)
            res = (f_pen, 1e9, rec)
            eval_cache[key] = res
            return res

        f_vals = np.zeros(n_obj, dtype=float)
        for j, odef in enumerate(objectives):
            raw = safe_value(tree.FindNode(odef["path"]))
            val_f = abs(float(raw)) if odef.get("abs", False) and raw is not None else float(raw or 1e12)
            scale = float(odef.get("scale", 1.0))
            val_scaled = val_f * scale
            rec[odef["name"]] = round(val_scaled, 6)
            sense = str(odef.get("sense", "min")).lower()
            f_vals[j] = val_scaled if sense == "min" else -val_scaled

        cv_total = 0.0
        for cdef in constraints:
            craw = safe_value(tree.FindNode(cdef["path"]))
            cval = float(craw) if isinstance(craw, (int, float)) else -1e9
            rec[cdef["name"]] = round(cval, 6)
            tgt = float(cdef["target"])
            op = cdef.get("op", ">=")
            if op == ">=" and cval < tgt:
                cv_total += (tgt - cval) / max(abs(tgt), 1e-6)
            elif op == "<=" and cval > tgt:
                cv_total += (cval - tgt) / max(abs(tgt), 1e-6)

        rec["constraint_violation"] = round(cv_total, 6)
        history_records.append(rec)
        out = (f_vals, cv_total, rec)
        eval_cache[key] = out
        return out

    pop_x = np.zeros((pop_size, n_var), dtype=float)
    for d in range(n_var):
        perm = rng.permutation(pop_size)
        u = (perm + rng.random(pop_size)) / pop_size
        pop_x[:, d] = lows[d] + u * (highs[d] - lows[d])
        if is_ints[d]:
            pop_x[:, d] = np.round(pop_x[:, d])

    pop_f = np.zeros((pop_size, n_obj), dtype=float)
    pop_cv = np.zeros(pop_size, dtype=float)
    pop_rec: list[dict[str, Any]] = []
    for i in range(pop_size):
        f, cv, rec = evaluate_individual(pop_x[i])
        pop_f[i], pop_cv[i] = f, cv
        pop_rec.append(rec)

    for _gen in range(n_generations):
        ranks = _fast_non_dominated_ranks(pop_f, pop_cv)
        crowd = _crowding_distances(pop_f, ranks)

        off_x = np.zeros_like(pop_x)
        for i in range(0, pop_size, 2):
            p1 = _tournament(rng, ranks, crowd)
            p2 = _tournament(rng, ranks, crowd)
            c1, c2 = _sbx_and_mutate(rng, pop_x[p1], pop_x[p2], lows, highs, is_ints)
            off_x[i] = c1
            if i + 1 < pop_size:
                off_x[i + 1] = c2

        off_f = np.zeros((pop_size, n_obj), dtype=float)
        off_cv = np.zeros(pop_size, dtype=float)
        off_rec: list[dict[str, Any]] = []
        for i in range(pop_size):
            f, cv, rec = evaluate_individual(off_x[i])
            off_f[i], off_cv[i] = f, cv
            off_rec.append(rec)

        comb_x = np.vstack([pop_x, off_x])
        comb_f = np.vstack([pop_f, off_f])
        comb_cv = np.concatenate([pop_cv, off_cv])
        comb_rec = pop_rec + off_rec

        comb_ranks = _fast_non_dominated_ranks(comb_f, comb_cv)
        comb_crowd = _crowding_distances(comb_f, comb_ranks)

        order = sorted(range(len(comb_x)), key=lambda idx: (comb_ranks[idx], -comb_crowd[idx]))[:pop_size]
        pop_x = comb_x[order]
        pop_f = comb_f[order]
        pop_cv = comb_cv[order]
        pop_rec = [comb_rec[idx] for idx in order]

    final_ranks = _fast_non_dominated_ranks(pop_f, pop_cv)
    pareto_indices = [i for i in range(pop_size) if final_ranks[i] == 0 and pop_cv[i] <= 1e-6]
    seen_keys: set[tuple[Any, ...]] = set()
    pareto_front: list[dict[str, Any]] = []
    pareto_f_list: list[np.ndarray] = []
    for idx in pareto_indices:
        r = pop_rec[idx]
        k = tuple(r[v["name"]] for v in decision_vars)
        if k not in seen_keys:
            seen_keys.add(k)
            pareto_front.append(r)
            pareto_f_list.append(pop_f[idx])

    knee_solution = _select_topsis_knee(pareto_front, np.array(pareto_f_list)) if pareto_front else None

    for node, bval in zip(var_nodes, baseline_vals):
        if bval is not None:
            node.Value = bval
    ap.Engine.Run2(False)

    return {
        "algorithm": "NSGA-II",
        "pop_size": pop_size,
        "generations": n_generations,
        "unique_evaluations": len(eval_cache),
        "pareto_count": len(pareto_front),
        "pareto_front": pareto_front,
        "topsis_knee_solution": knee_solution,
        "all_evaluated": history_records,
    }


def _dominates(f_a: np.ndarray, cv_a: float, f_b: np.ndarray, cv_b: float) -> bool:
    """Deb's feasibility-first constrained dominance criterion."""
    if cv_a <= 1e-9 and cv_b > 1e-9:
        return True
    if cv_a > 1e-9 and cv_b <= 1e-9:
        return False
    if cv_a > 1e-9 and cv_b > 1e-9:
        return cv_a < cv_b
    return bool(np.all(f_a <= f_b) and np.any(f_a < f_b))


def _fast_non_dominated_ranks(f_mat: np.ndarray, cv_vec: np.ndarray) -> list[int]:
    n = len(f_mat)
    dom_sets: list[list[int]] = [[] for _ in range(n)]
    dom_counts = [0] * n
    ranks = [0] * n
    front: list[int] = []

    for p in range(n):
        for q in range(n):
            if p == q:
                continue
            if _dominates(f_mat[p], cv_vec[p], f_mat[q], cv_vec[q]):
                dom_sets[p].append(q)
            elif _dominates(f_mat[q], cv_vec[q], f_mat[p], cv_vec[p]):
                dom_counts[p] += 1
        if dom_counts[p] == 0:
            ranks[p] = 0
            front.append(p)

    r_idx = 0
    while front:
        nxt: list[int] = []
        for p in front:
            for q in dom_sets[p]:
                dom_counts[q] -= 1
                if dom_counts[q] == 0:
                    ranks[q] = r_idx + 1
                    nxt.append(q)
        r_idx += 1
        front = nxt
    return ranks


def _crowding_distances(f_mat: np.ndarray, ranks: list[int]) -> np.ndarray:
    n, m = f_mat.shape
    dist = np.zeros(n, dtype=float)
    max_r = max(ranks, default=0)
    for r in range(max_r + 1):
        idxs = [i for i, rk in enumerate(ranks) if rk == r]
        if len(idxs) <= 2:
            for i in idxs:
                dist[i] = 1e9
            continue
        for obj_i in range(m):
            s_idxs = sorted(idxs, key=lambda i: f_mat[i, obj_i])
            dist[s_idxs[0]] = 1e9
            dist[s_idxs[-1]] = 1e9
            span = max(f_mat[s_idxs[-1], obj_i] - f_mat[s_idxs[0], obj_i], 1e-12)
            for k in range(1, len(s_idxs) - 1):
                dist[s_idxs[k]] += (f_mat[s_idxs[k + 1], obj_i] - f_mat[s_idxs[k - 1], obj_i]) / span
    return dist


def _tournament(rng: np.random.Generator, ranks: list[int], crowd: np.ndarray) -> int:
    a, b = int(rng.integers(0, len(ranks))), int(rng.integers(0, len(ranks)))
    if ranks[a] < ranks[b]:
        return a
    if ranks[b] < ranks[a]:
        return b
    return a if crowd[a] >= crowd[b] else b


def _sbx_and_mutate(
    rng: np.random.Generator,
    p1: np.ndarray,
    p2: np.ndarray,
    lows: np.ndarray,
    highs: np.ndarray,
    is_ints: list[bool],
    eta_c: float = 15.0,
    eta_m: float = 20.0,
) -> tuple[np.ndarray, np.ndarray]:
    c1, c2 = p1.copy(), p2.copy()
    if rng.random() < 0.9:
        for i in range(len(p1)):
            u = rng.random()
            beta = (2.0 * u) ** (1.0 / (eta_c + 1.0)) if u <= 0.5 else (1.0 / (2.0 * (1.0 - u))) ** (1.0 / (eta_c + 1.0))
            c1[i] = 0.5 * ((1 + beta) * p1[i] + (1 - beta) * p2[i])
            c2[i] = 0.5 * ((1 - beta) * p1[i] + (1 + beta) * p2[i])

    for child in (c1, c2):
        for i in range(len(child)):
            if rng.random() < (1.0 / max(len(child), 1)):
                u = rng.random()
                delta = (2.0 * u) ** (1.0 / (eta_m + 1.0)) - 1.0 if u < 0.5 else 1.0 - (2.0 * (1.0 - u)) ** (1.0 / (eta_m + 1.0))
                child[i] += delta * (highs[i] - lows[i]) * 0.25
            child[i] = float(np.clip(child[i], lows[i], highs[i]))
            if is_ints[i]:
                child[i] = round(child[i])
    return c1, c2


def _select_topsis_knee(pareto_front: list[dict[str, Any]], f_mat: np.ndarray) -> dict[str, Any]:
    if len(pareto_front) == 1:
        return pareto_front[0]
    f_min = f_mat.min(axis=0)
    f_max = f_mat.max(axis=0)
    span = np.maximum(f_max - f_min, 1e-12)
    norm = (f_mat - f_min) / span
    d_pos = np.linalg.norm(norm - 0.0, axis=1)
    d_neg = np.linalg.norm(norm - 1.0, axis=1)
    score = d_neg / np.maximum(d_pos + d_neg, 1e-12)
    best_idx = int(np.argmax(score))
    best = dict(pareto_front[best_idx])
    best["topsis_score"] = round(float(score[best_idx]), 4)
    return best
