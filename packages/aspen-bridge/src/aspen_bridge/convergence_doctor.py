"""Autonomous convergence rescue and column hydraulic pressure-drop sync for Aspen Plus.

Uses isolated `.bkp` checkpointing, `Reinit`, `RadFrac` algorithm/damping
escalation, tear-stream method switching, homotopy continuation, and feed
pressure mismatch cleanup without relaxing tolerances unless requested.
"""
from __future__ import annotations

import re
import time
from pathlib import Path
from typing import Any

from .com_utils import iter_all_blocks, safe_children, safe_unit, safe_value
from .config import DEFAULT_MAX_TOLERANCE, SNAPSHOT_DIR


def save_clean_snapshot(ap: Any, tag: str = "checkpoint") -> Path:
    """Save a rollback `.bkp` checkpoint in isolated `%LOCALAPPDATA%\\aspen-bridge\\snapshots`."""
    safe_tag = re.sub(r"[^A-Za-z0-9_-]+", "", tag)[:18] or "snap"
    ts = f"{time.strftime('%Y%m%d_%H%M%S')}_{int((time.time() % 1) * 1000):03d}"
    snap_path = SNAPSHOT_DIR / f"{safe_tag}_{ts}.bkp"
    ap.SaveAs(str(snap_path), True)
    return snap_path


def enforce_tolerance(ap: Any, max_tolerance: float | None = None) -> None:
    """Clamp global & convergence tolerances to `max_tolerance` when specified."""
    if max_tolerance is None:
        return
    for p in (
        r"\Data\Setup\Sim-Options\Input\TOL",
        r"\Data\Convergence\Conv-Options\Input\TOL",
    ):
        node = ap.Tree.FindNode(p)
        if node is not None:
            val = safe_value(node)
            if isinstance(val, (int, float)) and val > max_tolerance:
                node.Value = float(max_tolerance)


def find_incomplete_nodes(ap: Any) -> list[str]:
    """Scan major Aspen Tree branches for `HAP_COMPSTATUS` bit `0x40` (Input Incomplete)."""
    t = ap.Tree
    incomplete: list[str] = []
    roots = [r"\Data\Components", r"\Data\Properties"]
    for branch in (r"\Data\Streams", r"\Data\Blocks", r"\Data\Reactions\Reactions", r"\Data\Utilities"):
        bnode = t.FindNode(branch)
        for ch in safe_children(bnode):
            roots.append(f"{branch}\\{ch.Name}")
    for path in roots:
        n = t.FindNode(path)
        if n is None:
            continue
        try:
            st = n.AttributeValue(12)
            if isinstance(st, int) and (st & 0x40):
                incomplete.append(path)
        except Exception:
            pass
    return incomplete


def check_run_healthy(ap: Any) -> tuple[bool, int | None, Any]:
    """Return `(is_converged_no_severe_error, uosstat2, per_error_lines)`."""
    uos = safe_value(ap.Tree.FindNode(r"\Data\Results Summary\Run-Status\Output\UOSSTAT2"))
    per_node = ap.Tree.FindNode(r"\Data\Results Summary\Run-Status\Output\PER_ERROR")
    per = safe_value(per_node)
    per_lines = [str(safe_value(c)) for c in safe_children(per_node) if safe_value(c)]
    if uos is None:
        return False, None, per_lines or per
    if uos == 8:
        return True, 8, []
    joined = "\n".join(per_lines).upper()
    has_hard_error = any(
        tok in joined
        for tok in ("SEVERE ERROR", "*** ERROR", "ERRORS WHILE", "NOT CONVERGED", "FAILED TO CONVERGE")
    )
    if uos in (9, 10) and not has_hard_error and per_lines:
        return True, int(uos), per_lines
    return (uos == 9 and not has_hard_error), int(uos), per_lines or per


def run_autonomous_convergence_rescue(
    ap: Any,
    homotopy_target: dict[str, Any] | None = None,
    max_tolerance: float | None = DEFAULT_MAX_TOLERANCE,
) -> dict[str, Any]:
    """Execute staged convergence rescue while honoring optional `max_tolerance`.

    `homotopy_target`: optional `{"node_path": ..., "start_value": ..., "target_value": ..., "steps": 6}`
    """
    enforce_tolerance(ap, max_tolerance=max_tolerance)
    snap_path = save_clean_snapshot(ap, tag="pre_rescue")
    steps_tried: list[dict[str, Any]] = []

    ap.Engine.Run2(False)
    ok, uos, per = check_run_healthy(ap)
    if uos is None:
        inc_nodes = find_incomplete_nodes(ap)
        return {
            "converged": False,
            "zero_warnings": False,
            "uosstat2": None,
            "incomplete_nodes": inc_nodes,
            "snapshot": str(snap_path),
            "needs_rollback": False,
            "steps_tried": [{"step": "check_input_complete", "incomplete_nodes": inc_nodes}],
        }
    if ok and uos == 8 and not homotopy_target:
        return {
            "converged": True,
            "zero_warnings": True,
            "uosstat2": uos,
            "snapshot": str(snap_path),
            "steps_tried": [{"step": "initial_run", "uosstat2": uos}],
        }

    # Step 1: Reinitialize internal state & re-run
    try:
        ap.Reinit()
        ap.Engine.Run2(False)
        ok, uos, per = check_run_healthy(ap)
        steps_tried.append({"step": "reinit_rerun", "converged": ok, "uosstat2": uos})
        if ok and uos == 8 and not homotopy_target:
            return {
                "converged": True,
                "zero_warnings": True,
                "uosstat2": uos,
                "snapshot": str(snap_path),
                "steps_tried": steps_tried,
            }
    except Exception as exc:
        steps_tried.append({"step": "reinit_rerun", "error": str(exc)})

    # Step 2: Escalate RadFrac columns (MAXOL=200, DAMPING=MEDIUM, ALGORITHM escalation)
    blocks_root = ap.Tree.FindNode(r"\Data\Blocks")
    for bnode in safe_children(blocks_root):
        bid = str(bnode.Name)
        bstat = safe_value(ap.Tree.FindNode(rf"\Data\Blocks\{bid}\Output\BLKSTAT"))
        nstage_node = ap.Tree.FindNode(rf"\Data\Blocks\{bid}\Input\NSTAGE")
        if nstage_node is None or bstat in (0, None):
            continue
        maxol_node = ap.Tree.FindNode(rf"\Data\Blocks\{bid}\Input\MAXOL")
        if maxol_node is not None:
            maxol_node.Value = 200
        for algo in ("STANDARD", "NEWTON", "SUM-RATES", "AZEOTROPIC"):
            algo_node = ap.Tree.FindNode(rf"\Data\Blocks\{bid}\Input\ALGORITHM")
            damp_node = ap.Tree.FindNode(rf"\Data\Blocks\{bid}\Input\DAMPING")
            if algo_node is not None:
                try:
                    algo_node.Value = algo
                except Exception:
                    continue
            if damp_node is not None:
                try:
                    damp_node.Value = "MEDIUM"
                except Exception:
                    pass
            ap.Reinit()
            ap.Engine.Run2(False)
            ok, uos, per = check_run_healthy(ap)
            steps_tried.append({"step": f"radfrac_{bid}_{algo}", "converged": ok, "uosstat2": uos})
            if ok:
                break

    # Step 3: Stabilize Tear Loops (WEGSTEIN maxit=150 -> BROYDEN)
    if not ok:
        for method_key, maxit_path in (
            ("WEGSTEIN", r"\Data\Convergence\Conv-Options\Input\WEG_MAXIT"),
            ("BROYDEN", r"\Data\Convergence\Conv-Options\Input\BROY_MAXIT"),
        ):
            tm_node = ap.Tree.FindNode(r"\Data\Convergence\Conv-Options\Input\TEAR_METHOD")
            mi_node = ap.Tree.FindNode(maxit_path)
            if tm_node is not None:
                try:
                    tm_node.Value = method_key
                except Exception:
                    pass
            if mi_node is not None:
                try:
                    mi_node.Value = 150
                except Exception:
                    pass
            enforce_tolerance(ap, max_tolerance=max_tolerance)
            ap.Reinit()
            ap.Engine.Run2(False)
            ok, uos, per = check_run_healthy(ap)
            steps_tried.append({"step": f"tear_{method_key}", "converged": ok, "uosstat2": uos})
            if ok:
                break

    # Step 4: Homotopy Parameter Continuation
    if homotopy_target:
        npath = homotopy_target["node_path"]
        v_start = float(homotopy_target["start_value"])
        v_end = float(homotopy_target["target_value"])
        n_steps = max(int(homotopy_target.get("steps", 6)), 2)
        target_node = ap.Tree.FindNode(npath)
        if target_node is not None:
            grid = [v_start + (v_end - v_start) * i / (n_steps - 1) for i in range(n_steps)]
            for idx, val in enumerate(grid):
                target_node.Value = val
                if idx == 0:
                    ap.Reinit()
                ap.Engine.Run2(False)
                ok, uos, per = check_run_healthy(ap)
                steps_tried.append({"step": f"homotopy_{idx+1}/{n_steps}", "value": round(val, 6), "converged": ok, "uosstat2": uos})
                if not ok:
                    break

    # Step 5: Auto-fix feed-pressure < stage-pressure warnings (UOSSTAT2 == 9)
    if ok and uos == 9:
        fixed_p = auto_fix_feed_pressure_warnings(ap)
        if fixed_p:
            ap.Engine.Run2(False)
            ok, uos, per = check_run_healthy(ap)
            steps_tried.append({"step": "fix_feed_pressure_warnings", "adjusted": fixed_p, "uosstat2": uos})

    enforce_tolerance(ap, max_tolerance=max_tolerance)
    needs_rollback = not ok
    if needs_rollback:
        steps_tried.append({"step": "mark_rollback_to_snapshot", "snapshot": str(snap_path)})

    return {
        "converged": ok,
        "zero_warnings": (uos == 8),
        "uosstat2": uos,
        "snapshot": str(snap_path),
        "needs_rollback": needs_rollback,
        "steps_tried": steps_tried,
    }


def auto_fix_feed_pressure_warnings(ap: Any) -> list[str]:
    """Detect boundary feed streams whose pressure is below target column stage pressure."""
    tree = ap.Tree
    adjusted: list[str] = []
    for bnode in safe_children(tree.FindNode(r"\Data\Blocks")):
        bid = str(bnode.Name)
        feeds_node = tree.FindNode(rf"\Data\Blocks\{bid}\Input\FEED_STAGE")
        if feeds_node is None:
            continue
        for f_ch in safe_children(feeds_node):
            sid = str(f_ch.Name)
            stg = safe_value(f_ch)
            if not isinstance(stg, (int, float)):
                continue
            stg_p = safe_value(tree.FindNode(rf"\Data\Blocks\{bid}\Output\B_PRES\{int(stg)}"))
            str_p = safe_value(tree.FindNode(rf"\Data\Streams\{sid}\Output\PRES_OUT\MIXED"))
            src_blk = str(safe_value(tree.FindNode(rf"\Data\Streams\{sid}\Output\SOURCE")) or "").strip()
            if isinstance(stg_p, (int, float)) and isinstance(str_p, (int, float)) and str_p < stg_p - 1e-4:
                if not src_blk:
                    p_in_node = tree.FindNode(rf"\Data\Streams\{sid}\Input\PRES\MIXED")
                    if p_in_node is not None:
                        in_unit = safe_unit(p_in_node).lower()
                        bp_unit = safe_unit(tree.FindNode(rf"\Data\Blocks\{bid}\Output\B_PRES")).lower()
                        new_p_bar = (stg_p * 0.01 if bp_unit == "kpa" else stg_p) + 0.02
                        new_val = new_p_bar * 100.0 if in_unit == "kpa" else new_p_bar
                        p_in_node.Value = round(new_val, 3)
                        adjusted.append(f"Stream {sid} P -> {new_val:.2f} {in_unit}")
    return adjusted


def _resolve_block_path(tree: Any, block_id: str) -> str:
    direct = rf"\Data\Blocks\{block_id}"
    if tree.FindNode(direct) is not None:
        return direct
    target_u = block_id.strip().upper()
    for disp_id, bpath, _bn, _bt in iter_all_blocks(tree):
        if disp_id.upper() == target_u or disp_id.split(".")[-1].upper() == target_u:
            return bpath
    return direct


def _ensure_section_rating_geometry(tree: Any, bpath: str, int_name: str, cs: str) -> None:
    """Populate RATING inputs from INTER-SIZING outputs without triggering GUI `0x40` incomplete flags."""
    base_inp = rf"{bpath}\Subobjects\Column Internals\{int_name}\Input"
    ci_out = rf"{bpath}\Subobjects\Column Internals\{int_name}\Output"

    diam_n = tree.FindNode(rf"{base_inp}\CA_DIAM\{int_name}\{cs}")
    diam_val = safe_value(diam_n)
    if not isinstance(diam_val, (int, float)) or diam_val <= 0:
        for ok in ("CA_DIAM6", "CA_DIAM1", "TRINP_DIAM", "PRINP_DIAM"):
            ov = safe_value(tree.FindNode(rf"{ci_out}\{ok}\{int_name}\{cs}"))
            if isinstance(ov, (int, float)) and ov > 0:
                diam_val = round(float(ov) * 20.0) / 20.0
                if diam_n is not None:
                    diam_n.Value = diam_val
                break
    diam_f = float(diam_val) if isinstance(diam_val, (int, float)) and diam_val > 0 else 1.2

    internal_type = str(safe_value(tree.FindNode(rf"{base_inp}\CA_INTERNAL\{int_name}\{cs}")) or "TRAY").upper()
    if internal_type == "PACKING":
        ht_n = tree.FindNode(rf"{base_inp}\CA_PACK_HT\{int_name}\{cs}")
        if ht_n is not None and (safe_value(ht_n) is None or float(safe_value(ht_n) or 0) <= 0):
            s1 = int(safe_value(tree.FindNode(rf"{base_inp}\CA_STAGE1\{int_name}\{cs}")) or 2)
            s2 = int(safe_value(tree.FindNode(rf"{base_inp}\CA_STAGE2\{int_name}\{cs}")) or s1)
            hetp = float(safe_value(tree.FindNode(rf"{base_inp}\CA_HETP\{int_name}\{cs}")) or 0.40)
            ht_n.Value = round(max(s2 - s1 + 1, 1) * hetp, 2)
        return

    dc_out_node = tree.FindNode(rf"{ci_out}\CA_DC_WIDTH1\{int_name}\{cs}")
    dc_out_val = safe_value(dc_out_node)
    if isinstance(dc_out_val, (int, float)) and dc_out_val > 0:
        u_dc = safe_unit(dc_out_node).lower()
        dc_mm = round(float(dc_out_val) * (1000.0 if u_dc in {"m", "meter", "meters"} else 1.0), 1)
    else:
        dc_mm = round(diam_f * 180.0, 1)

    for opt_key, default_v in (
        ("CA_NPASS", 1),
        ("CA_TRAY_SPC", 0.45),
        ("CA_WEIR_HT", 45.0),
        ("CA_DC_WTOP_S", dc_mm),
        ("CA_DC_WBOT_S", dc_mm),
        ("CA_DC_CLEAR", 25.0),
        ("CA_HOLE_DIAM", 8.0),
        ("CA_HOLE_AREA", 0.10),
    ):
        nn = tree.FindNode(rf"{base_inp}\{opt_key}\{int_name}\{cs}")
        if nn is not None and safe_value(nn) is None:
            nn.Value = default_v

    weir_opt = str(safe_value(tree.FindNode(rf"{base_inp}\CA_OPT_WEIR\{int_name}\{cs}")) or "STRAIGHT").upper()
    if weir_opt == "STRAIGHT":
        wl_n = tree.FindNode(rf"{base_inp}\CA_WEIRLN_SD\{int_name}\{cs}")
        if wl_n is not None and safe_value(wl_n) is not None:
            try:
                wl_n.Clear()
            except Exception:
                pass


def sync_column_hydraulic_pressure_drop(ap: Any, block_id: str) -> dict[str, Any]:
    """Read Column Internals calculated total delta-P, write to `DP_COL`, and re-run."""
    tree = ap.Tree
    bpath = _resolve_block_path(tree, block_id)
    ci_root = tree.FindNode(rf"{bpath}\Subobjects\Column Internals")
    sub_sections = safe_children(ci_root)
    if not sub_sections:
        raise ValueError(f"Column {block_id} has no Column Internals configured.")

    switched_to_rating = False
    ca_cfg = tree.FindNode(rf"{bpath}\Input\CA_CONFIG")
    if ca_cfg is not None and not safe_value(ca_cfg):
        ca_cfg.Value = str(sub_sections[0].Name)
        switched_to_rating = True
    for int_node in sub_sections:
        int_name = str(int_node.Name)
        secs_node = tree.FindNode(rf"{bpath}\Subobjects\Column Internals\{int_name}\Subobjects\Sections")
        cs_parent = tree.FindNode(rf"{bpath}\Subobjects\Column Internals\{int_name}\Input\CA_STAGE1\{int_name}")
        cs_names = (
            [str(c.Name) for c in safe_children(secs_node)]
            or ([str(c.Name) for c in safe_children(cs_parent)] if cs_parent is not None else ["CS-1"])
        )
        for cs in cs_names:
            sz_n = tree.FindNode(rf"{bpath}\Subobjects\Column Internals\{int_name}\Input\CA_SIZING\{int_name}\{cs}")
            if sz_n is not None and str(safe_value(sz_n) or "").upper() != "RATING":
                _ensure_section_rating_geometry(tree, bpath, int_name, cs)
                sz_n.Value = "RATING"
                switched_to_rating = True
            np_n = tree.FindNode(rf"{bpath}\Subobjects\Column Internals\{int_name}\Input\CA_NPASS\{int_name}\{cs}")
            if np_n is not None and safe_value(np_n) is None:
                np_n.Value = 1
                switched_to_rating = True
    if switched_to_rating:
        ap.Engine.Run2(False)

    total_dp_bar = 0.0
    sec_details = []
    for int_node in sub_sections:
        int_name = str(int_node.Name)
        secs_node = tree.FindNode(rf"{bpath}\Subobjects\Column Internals\{int_name}\Subobjects\Sections")
        cs_parent = tree.FindNode(rf"{bpath}\Subobjects\Column Internals\{int_name}\Input\CA_STAGE1\{int_name}")
        cs_names = (
            [str(c.Name) for c in safe_children(secs_node)]
            or ([str(c.Name) for c in safe_children(cs_parent)] if cs_parent is not None else ["CS-1"])
        )
        ci_out_base = rf"{bpath}\Subobjects\Column Internals\{int_name}\Output"
        blk_out_base = rf"{bpath}\Output"
        for cs in cs_names:
            dp_node = None
            for base in (ci_out_base, blk_out_base):
                for key in ("CA_DPSEC3", "CA_DPSEC4", "CA_DPSEC1", "CA_DPSEC2", "CA_PDROP1"):
                    cand = tree.FindNode(rf"{base}\{key}\{int_name}\{cs}")
                    if cand is not None and isinstance(safe_value(cand), (int, float)) and safe_value(cand) > 0:
                        dp_node = cand
                        break
                if dp_node is not None:
                    break
            val = safe_value(dp_node)
            unit = safe_unit(dp_node).lower()
            if not (isinstance(val, (int, float)) and val > 0):
                pdrop_parent = tree.FindNode(rf"{ci_out_base}\CA_PDROP3\{int_name}\{cs}")
                if pdrop_parent is not None:
                    stg_vals = [float(safe_value(ch)) for ch in safe_children(pdrop_parent) if isinstance(safe_value(ch), (int, float))]
                    if stg_vals:
                        val = sum(stg_vals)
                        unit = safe_unit(pdrop_parent).lower() or "bar"
            if isinstance(val, (int, float)) and val > 0:
                val_bar = val * 0.01 if unit == "kpa" else (val * 10.0 if unit == "mpa" else val)
                total_dp_bar += val_bar
                sec_details.append({"section": f"{int_name}/{cs}", "dp_kpa": round(val_bar * 100.0, 3)})

    if total_dp_bar <= 0:
        raise RuntimeError(f"No valid hydraulic section pressure drop found for {block_id}. Ensure RATING mode converged.")

    opt_pres_node = tree.FindNode(rf"{bpath}\Input\OPT_PRES")
    if opt_pres_node is not None:
        opt_pres_node.Value = "DP-COL"
    dp_col_node = tree.FindNode(rf"{bpath}\Input\DP_COL")
    if dp_col_node is None:
        raise RuntimeError(f"Node not found: {bpath}\\Input\\DP_COL")

    dp_unit = safe_unit(dp_col_node).lower()
    old_val = safe_value(dp_col_node)
    if dp_unit == "kpa":
        new_val = round(total_dp_bar * 100.0, 3)
    elif dp_unit == "mpa":
        new_val = round(total_dp_bar * 0.1, 5)
    else:
        new_val = round(total_dp_bar, 5)

    dp_col_node.Value = new_val
    ap.Engine.Run2(False)
    ok, uos, _ = check_run_healthy(ap)
    return {
        "block_id": block_id,
        "block_path": bpath,
        "old_dp_col": old_val,
        "new_dp_col": new_val,
        "unit": dp_unit or "bar",
        "sections": sec_details,
        "converged": ok,
        "uosstat2": uos,
    }
