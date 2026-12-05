"""Generic Aspen Plus stream, block, port, and column internals data extractor.

Normalizes COM outputs into SI/engineering units (°C, kPa, kg/hr, m³/hr, kg/m³, kW)
and preserves hierarchical flowsheet prefixes (`Hierarchy.BlockID`).
"""
from __future__ import annotations

from typing import Any

from .com_utils import (
    infer_block_type_from_path,
    iter_all_blocks,
    iter_all_streams,
    safe_children,
    safe_unit,
    safe_value,
)


def _extract_block_ports(tree: Any, bpath: str) -> tuple[dict[str, list[str]], dict[str, list[str]]]:
    """Read exact Aspen block Ports tree into `(in_ports, out_ports)`."""
    in_ports: dict[str, list[str]] = {}
    out_ports: dict[str, list[str]] = {}
    ports_node = tree.FindNode(rf"{bpath}\Ports")
    if ports_node is None:
        return in_ports, out_ports
    for pnode in safe_children(ports_node):
        pname = str(pnode.Name)
        connected = [str(ch.Name) for ch in safe_children(pnode) if str(ch.Name).strip()]
        if not connected:
            v = safe_value(pnode)
            if v:
                connected = [str(v)]
        if not connected:
            continue
        up = pname.upper()
        if "(OUT)" in up or up.startswith("OUT") or up in {"LD", "VD", "B", "SP", "V", "L", "L1", "L2", "D"}:
            out_ports[pname] = connected
        else:
            in_ports[pname] = connected
    return in_ports, out_ports


def _extract_radfrac_internals(tree: Any, bpath: str) -> list[dict[str, Any]]:
    """Extract Column Internals `INT-*/CS-*` sections from a RadFrac block."""
    sections_out: list[dict[str, Any]] = []
    ci_root = tree.FindNode(rf"{bpath}\Subobjects\Column Internals")
    if ci_root is None:
        return sections_out
    for int_n in safe_children(ci_root):
        int_name = str(int_n.Name)
        int_path = rf"{bpath}\Subobjects\Column Internals\{int_name}"
        secs_n = tree.FindNode(rf"{int_path}\Subobjects\Sections")
        for cs_n in safe_children(secs_n):
            cs = str(cs_n.Name)
            kind = str(
                safe_value(tree.FindNode(rf"{int_path}\Input\CA_INTERNAL\{int_name}\{cs}"))
                or safe_value(tree.FindNode(rf"{int_path}\Input\CA_TRAYTYPE\{int_name}\{cs}"))
                or "SIEVE"
            ).upper()
            s1 = safe_value(tree.FindNode(rf"{int_path}\Input\CA_STAGE1\{int_name}\{cs}"))
            s2 = safe_value(tree.FindNode(rf"{int_path}\Input\CA_STAGE2\{int_name}\{cs}"))
            diam = safe_value(tree.FindNode(rf"{int_path}\Input\CA_DIAM\{int_name}\{cs}"))
            tspace = safe_value(tree.FindNode(rf"{int_path}\Input\CA_TSPACE\{int_name}\{cs}"))
            dp_n = tree.FindNode(rf"{int_path}\Output\CA_DPSEC3\{int_name}\{cs}") or tree.FindNode(rf"{int_path}\Output\CA_DPSEC\{int_name}\{cs}")
            dp_v = safe_value(dp_n)
            dp_kpa = _to_kpa(dp_v, safe_unit(dp_n)) if isinstance(dp_v, (int, float)) else None
            fld_parent = tree.FindNode(rf"{int_path}\Output\CA_FLD_FAC6\{int_name}\{cs}") or tree.FindNode(rf"{int_path}\Output\CA_FLD_FAC\{int_name}\{cs}")
            max_fld: float | None = None
            if fld_parent is not None:
                vals = []
                for ch in safe_children(fld_parent):
                    fv = safe_value(ch)
                    if isinstance(fv, (int, float)):
                        fv_f = float(fv)
                        vals.append(fv_f / 100.0 if fv_f > 2.0 else fv_f)
                if vals:
                    max_fld = round(max(vals), 4)
            sections_out.append({
                "internal_id": int_name,
                "section": cs,
                "kind": kind,
                "stage1": int(s1) if isinstance(s1, (int, float)) else None,
                "stage2": int(s2) if isinstance(s2, (int, float)) else None,
                "diam_m": round(float(diam), 3) if isinstance(diam, (int, float)) else None,
                "tray_space_m": round(float(tspace), 3) if isinstance(tspace, (int, float)) else None,
                "max_flooding": max_fld,
                "dp_kpa": round(dp_kpa, 3) if dp_kpa is not None else None,
            })
    return sections_out


def extract_full_stream_and_block_data(ap: Any) -> dict[str, Any]:
    """Extract complete stream material/energy balance & block equipment summary from Aspen."""
    tree = ap.Tree
    if safe_value(tree.FindNode(r"\Data\Results Summary\Run-Status\Output\UOSSTAT2")) is None:
        try:
            ap.Engine.Run2(False)
        except Exception:
            pass
    comps_node = tree.FindNode(r"\Data\Components\Specifications\Input\ANAME")
    comp_ids = [str(c.Name) for c in safe_children(comps_node)]

    raw_blocks = list(iter_all_blocks(tree))
    stream_src_by_key: dict[tuple[str, str], tuple[str, str]] = {}
    stream_dst_by_key: dict[tuple[str, str], tuple[str, str]] = {}
    block_ports_cache: dict[str, tuple[dict[str, list[str]], dict[str, list[str]]]] = {}

    for bid, bpath, _bnode, _btype in raw_blocks:
        hier = bid.rsplit(".", 1)[0] if "." in bid else ""
        in_p, out_p = _extract_block_ports(tree, bpath)
        block_ports_cache[bid] = (in_p, out_p)
        for pname, sids in out_p.items():
            for raw_sid in sids:
                stream_src_by_key[(hier, raw_sid.upper())] = (bid, pname)
                if ("", raw_sid.upper()) not in stream_src_by_key:
                    stream_src_by_key[("", raw_sid.upper())] = (bid, pname)
        for pname, sids in in_p.items():
            for raw_sid in sids:
                stream_dst_by_key[(hier, raw_sid.upper())] = (bid, pname)
                if ("", raw_sid.upper()) not in stream_dst_by_key:
                    stream_dst_by_key[("", raw_sid.upper())] = (bid, pname)

    streams_data: list[dict[str, Any]] = []
    for sid, spath, _snode in iter_all_streams(tree):
        hier = sid.rsplit(".", 1)[0] if "." in sid else ""
        leaf_sid = sid.split(".")[-1].upper()
        t_c = _to_celsius(
            safe_value(tree.FindNode(rf"{spath}\Output\TEMP_OUT\MIXED")),
            safe_unit(tree.FindNode(rf"{spath}\Output\TEMP_OUT")),
        )
        p_kpa = _to_kpa(
            safe_value(tree.FindNode(rf"{spath}\Output\PRES_OUT\MIXED")),
            safe_unit(tree.FindNode(rf"{spath}\Output\PRES_OUT")),
        )
        vf = safe_value(tree.FindNode(rf"{spath}\Output\VFRAC_OUT\MIXED"))
        molf = safe_value(tree.FindNode(rf"{spath}\Output\MOLEFLMX\MIXED"))
        masf = safe_value(tree.FindNode(rf"{spath}\Output\MASSFLMX\MIXED"))
        vol_node = tree.FindNode(rf"{spath}\Output\VOLFLMX\MIXED")
        vol_unit = safe_unit(vol_node) or safe_unit(tree.FindNode(rf"{spath}\Output\VOLFLMX"))
        vol_m3_hr = _to_m3_hr(safe_value(vol_node), vol_unit)

        rho_node = tree.FindNode(rf"{spath}\Output\RHOMX_MASS\MIXED")
        rho_unit = safe_unit(rho_node) or safe_unit(tree.FindNode(rf"{spath}\Output\RHOMX_MASS"))
        rho_kg_m3 = _to_kg_m3(safe_value(rho_node), rho_unit)

        h_mass_cal_g = safe_value(tree.FindNode(rf"{spath}\Output\HMX_MASS\MIXED"))
        mw = safe_value(tree.FindNode(rf"{spath}\Output\MWMX\MIXED"))

        raw_src = str(safe_value(tree.FindNode(rf"{spath}\Output\SOURCE")) or "").strip()
        raw_dst = str(safe_value(tree.FindNode(rf"{spath}\Output\DESTINATION")) or "").strip()
        src_block, src_port = stream_src_by_key.get((hier, leaf_sid)) or stream_src_by_key.get(("", leaf_sid)) or (raw_src, "")
        dst_block, dst_port = stream_dst_by_key.get((hier, leaf_sid)) or stream_dst_by_key.get(("", leaf_sid)) or (raw_dst, "")
        if not src_block and raw_src:
            src_block = f"{hier}.{raw_src}" if (hier and "." not in raw_src) else raw_src
        if not dst_block and raw_dst:
            dst_block = f"{hier}.{raw_dst}" if (hier and "." not in raw_dst) else raw_dst

        vf_num = round(float(vf), 4) if isinstance(vf, (int, float)) else None
        if vf_num is None:
            phase = "L"
        elif vf_num >= 0.999:
            phase = "V"
        elif vf_num <= 0.001:
            phase = "L"
        else:
            phase = "VL"

        mu_raw = safe_value(tree.FindNode(rf"{spath}\Output\STRM_UPP\MUMX\MIXED")) or safe_value(tree.FindNode(rf"{spath}\Output\STRM_UPP\MU\MIXED"))
        k_raw = safe_value(tree.FindNode(rf"{spath}\Output\STRM_UPP\KMX\MIXED"))
        cp_raw = safe_value(tree.FindNode(rf"{spath}\Output\STRM_UPP\CPMX\MIXED"))
        if isinstance(mu_raw, (int, float)) and float(mu_raw) > 0:
            visc_pa_s = float(mu_raw) * (0.001 if "cp" in safe_unit(tree.FindNode(rf"{spath}\Output\STRM_UPP\MUMX\MIXED")).lower() else 1.0)
            prop_source = "aspen_propset"
        else:
            visc_pa_s = 1.4e-5 if phase == "V" else (1.8e-4 if phase == "VL" else 5.5e-4)
            prop_source = "estimated"
        k_w_mk = float(k_raw) if isinstance(k_raw, (int, float)) and float(k_raw) > 0 else (0.028 if phase == "V" else 0.16)
        cp_j_kgk = float(cp_raw) if isinstance(cp_raw, (int, float)) and float(cp_raw) > 0 else (1850.0 if phase == "V" else 2450.0)

        enth_kw = None
        if isinstance(masf, (int, float)) and isinstance(h_mass_cal_g, (int, float)):
            enth_kw = round(float(masf) * float(h_mass_cal_g) * 4.184 / 3600.0, 2)

        comp_mass_flows: dict[str, float] = {}
        comp_mass_fracs: dict[str, float] = {}
        comp_mole_fracs: dict[str, float] = {}
        for cid in comp_ids:
            cmf = safe_value(tree.FindNode(rf"{spath}\Output\MASSFLOW\MIXED\{cid}"))
            cw = safe_value(tree.FindNode(rf"{spath}\Output\MASSFRAC\MIXED\{cid}"))
            cx = safe_value(tree.FindNode(rf"{spath}\Output\MOLEFRAC\MIXED\{cid}"))
            comp_mass_flows[cid] = round(float(cmf), 3) if isinstance(cmf, (int, float)) else 0.0
            comp_mass_fracs[cid] = round(float(cw), 5) if isinstance(cw, (int, float)) else 0.0
            comp_mole_fracs[cid] = round(float(cx), 5) if isinstance(cx, (int, float)) else 0.0

        streams_data.append({
            "stream_id": sid,
            "path": spath,
            "source": src_block,
            "source_port": src_port,
            "destination": dst_block,
            "dest_port": dst_port,
            "phase": phase,
            "temp_c": round(t_c, 2) if t_c is not None else None,
            "pres_kpa": round(p_kpa, 2) if p_kpa is not None else None,
            "vfrac": vf_num,
            "mole_flow_kmol_hr": round(float(molf), 3) if isinstance(molf, (int, float)) else 0.0,
            "mass_flow_kg_hr": round(float(masf), 2) if isinstance(masf, (int, float)) else 0.0,
            "vol_flow_m3_hr": round(vol_m3_hr, 4) if vol_m3_hr is not None else 0.0,
            "density_kg_m3": round(rho_kg_m3, 2) if rho_kg_m3 is not None else None,
            "viscosity_pa_s": round(visc_pa_s, 7),
            "thermal_cond_w_mk": round(k_w_mk, 4),
            "cp_j_kgk": round(cp_j_kgk, 1),
            "prop_source": prop_source,
            "mw": round(float(mw), 3) if isinstance(mw, (int, float)) else None,
            "enthalpy_kw": enth_kw,
            "comp_mass_flows": comp_mass_flows,
            "comp_mass_fracs": comp_mass_fracs,
            "comp_mole_fracs": comp_mole_fracs,
        })

    blocks_data: list[dict[str, Any]] = []
    for bid, bpath, _bnode, btype in raw_blocks:
        q_kw = _extract_block_duty_kw(tree, bpath, btype)
        w_kw = _extract_block_work_kw(tree, bpath)
        spec_summary = _build_equipment_spec_summary(tree, bpath, btype, q_kw, w_kw)
        in_p, out_p = block_ports_cache.get(bid, ({}, {}))

        cond_kw = None
        reb_kw = None
        cond_util = ""
        reb_util = ""
        top_t = None
        bot_t = None
        top_p_kpa = None
        bot_p_kpa = None
        nstage = None
        feed_stages: dict[str, int] = {}
        internals: list[dict[str, Any]] = []

        if btype == "RADFRAC":
            cn = tree.FindNode(rf"{bpath}\Output\COND_DUTY")
            rn = tree.FindNode(rf"{bpath}\Output\REB_DUTY")
            cv = safe_value(cn)
            rv = safe_value(rn)
            if isinstance(cv, (int, float)):
                cond_kw = round(-abs(_to_kw(float(cv), safe_unit(cn))), 2)
            if isinstance(rv, (int, float)):
                reb_kw = round(abs(_to_kw(float(rv), safe_unit(rn))), 2)
            cond_util = str(safe_value(tree.FindNode(rf"{bpath}\Input\COND_UTIL")) or "")
            reb_util = str(safe_value(tree.FindNode(rf"{bpath}\Input\REB_UTIL")) or "")
            top_t = _to_celsius(safe_value(tree.FindNode(rf"{bpath}\Output\TOP_TEMP")), safe_unit(tree.FindNode(rf"{bpath}\Output\TOP_TEMP")))
            bot_t = _to_celsius(safe_value(tree.FindNode(rf"{bpath}\Output\BOTTOM_TEMP")), safe_unit(tree.FindNode(rf"{bpath}\Output\BOTTOM_TEMP")))
            nst = safe_value(tree.FindNode(rf"{bpath}\Input\NSTAGE"))
            nstage = int(nst) if isinstance(nst, (int, float)) else None
            bp_node = tree.FindNode(rf"{bpath}\Output\B_PRES")
            if bp_node is not None:
                bp_vals = []
                for ch in safe_children(bp_node):
                    pv = _to_kpa(safe_value(ch), safe_unit(bp_node) or safe_unit(ch))
                    if pv is not None:
                        bp_vals.append((int(str(ch.Name)) if str(ch.Name).isdigit() else 0, pv))
                if bp_vals:
                    bp_vals.sort(key=lambda x: x[0])
                    top_p_kpa = round(bp_vals[0][1], 2)
                    bot_p_kpa = round(bp_vals[-1][1], 2)
            fs_node = tree.FindNode(rf"{bpath}\Input\FEED_STAGE")
            for ch in safe_children(fs_node):
                fv = safe_value(ch)
                if isinstance(fv, (int, float)):
                    feed_stages[str(ch.Name)] = int(fv)
            internals = _extract_radfrac_internals(tree, bpath)

        vol_v = safe_value(tree.FindNode(rf"{bpath}\Input\VOL"))
        len_v = safe_value(tree.FindNode(rf"{bpath}\Input\LENGTH"))
        diam_v = safe_value(tree.FindNode(rf"{bpath}\Input\DIAM"))
        ntube_v = safe_value(tree.FindNode(rf"{bpath}\Input\NTUBE"))
        pres_n = tree.FindNode(rf"{bpath}\Input\PRES") or tree.FindNode(rf"{bpath}\Input\PRES1")
        pres_raw = safe_value(pres_n)
        pres_in_kpa = _to_kpa(pres_raw, safe_unit(pres_n)) if isinstance(pres_raw, (int, float)) and float(pres_raw) > 0 else None
        temp_n = tree.FindNode(rf"{bpath}\Input\TEMP") or tree.FindNode(rf"{bpath}\Output\B_TEMP")
        temp_in_c = _to_celsius(safe_value(temp_n), safe_unit(temp_n))
        dp_n = tree.FindNode(rf"{bpath}\Input\DELP") or tree.FindNode(rf"{bpath}\Output\DELP")
        dp_kpa = _to_kpa(safe_value(dp_n), safe_unit(dp_n)) if isinstance(safe_value(dp_n), (int, float)) else None
        util_name = str(safe_value(tree.FindNode(rf"{bpath}\Input\UTILITY")) or safe_value(tree.FindNode(rf"{bpath}\Input\UTIL_NAME")) or "")

        blocks_data.append({
            "block_id": bid,
            "path": bpath,
            "hierarchy_prefix": bid.rsplit(".", 1)[0] if "." in bid else "",
            "model_type": btype,
            "is_process_heat_exchange": btype in {"HEATX", "MHEATX"},
            "duty_kw": q_kw,
            "condenser_duty_kw": cond_kw,
            "reboiler_duty_kw": reb_kw,
            "condenser_utility": cond_util,
            "reboiler_utility": reb_util,
            "utility": util_name,
            "shaft_work_kw": w_kw,
            "spec_summary": spec_summary,
            "in_ports": in_p,
            "out_ports": out_p,
            "nstage": nstage,
            "feed_stages": feed_stages,
            "top_temp_c": round(top_t, 2) if top_t is not None else None,
            "bottom_temp_c": round(bot_t, 2) if bot_t is not None else None,
            "top_pres_kpa_a": top_p_kpa,
            "bottom_pres_kpa_a": bot_p_kpa,
            "internals": internals,
            "vol_m3": round(float(vol_v), 3) if isinstance(vol_v, (int, float)) else None,
            "length_m": round(float(len_v), 3) if isinstance(len_v, (int, float)) else None,
            "diam_m": round(float(diam_v), 3) if isinstance(diam_v, (int, float)) else None,
            "ntube": int(ntube_v) if isinstance(ntube_v, (int, float)) else None,
            "pres_kpa_a": round(pres_in_kpa, 2) if pres_in_kpa is not None else None,
            "temp_c": round(temp_in_c, 2) if temp_in_c is not None else None,
            "delta_p_kpa": round(dp_kpa, 2) if dp_kpa is not None else None,
        })

    return {"components": comp_ids, "streams": streams_data, "blocks": blocks_data}


def summarize_external_utilities_kw(blocks: list[dict[str, Any]]) -> tuple[float, float, float]:
    """Compute external `(heating_kw, cooling_kw, electricity_kw)`, excluding internal HEATX duties."""
    heat_kw = 0.0
    cool_kw = 0.0
    elec_kw = 0.0
    for b in blocks:
        btype = str(b.get("model_type") or "").upper()
        elec_kw += max(float(b.get("shaft_work_kw") or 0.0), 0.0)
        if btype in {"HEATX", "MHEATX"} or b.get("is_process_heat_exchange"):
            continue
        if btype == "RADFRAC":
            reb = b.get("reboiler_duty_kw")
            cond = b.get("condenser_duty_kw")
            if reb is not None:
                heat_kw += abs(float(reb))
            elif b.get("duty_kw") is not None and float(b.get("duty_kw") or 0.0) > 0:
                heat_kw += float(b["duty_kw"])
            if cond is not None:
                cool_kw += abs(float(cond))
        else:
            q = float(b.get("duty_kw") or 0.0)
            if q > 0:
                heat_kw += q
            elif q < 0:
                cool_kw += abs(q)
    return round(heat_kw, 2), round(cool_kw, 2), round(elec_kw, 2)


def _detect_block_type(tree: Any, block_ref: str) -> str:
    bpath = block_ref if block_ref.startswith("\\") else rf"\Data\Blocks\{block_ref}"
    return infer_block_type_from_path(tree, bpath)


def _extract_block_duty_kw(tree: Any, block_ref: str, btype: str) -> float | None:
    bpath = block_ref if block_ref.startswith("\\") else rf"\Data\Blocks\{block_ref}"
    keys = (
        ("HX_DUTY", "QCALC", "DUTY", "REB_DUTY", "HEAT_DUTY")
        if btype == "HEATX"
        else ("REB_DUTY", "COND_DUTY", "QCALC", "HEAT_DUTY", "DUTY")
        if btype == "RADFRAC"
        else ("QCALC", "HEAT_DUTY", "DUTY")
    )
    for key in keys:
        n = tree.FindNode(rf"{bpath}\Output\{key}")
        v = safe_value(n)
        if isinstance(v, (int, float)) and abs(float(v)) > 1e-6:
            return round(_to_kw(float(v), safe_unit(n)), 2)
    return None


def _extract_block_work_kw(tree: Any, block_ref: str) -> float | None:
    bpath = block_ref if block_ref.startswith("\\") else rf"\Data\Blocks\{block_ref}"
    for key in ("WNET", "BRAKE_POWER", "POWER_OUT"):
        n = tree.FindNode(rf"{bpath}\Output\{key}")
        v = safe_value(n)
        if isinstance(v, (int, float)) and v != 0:
            return round(_to_kw(float(v), safe_unit(n)), 2)
    return None


def _build_equipment_spec_summary(tree: Any, block_ref: str, btype: str, q_kw: float | None, w_kw: float | None) -> str:
    bpath = block_ref if block_ref.startswith("\\") else rf"\Data\Blocks\{block_ref}"
    if btype == "RADFRAC":
        nstg = safe_value(tree.FindNode(rf"{bpath}\Input\NSTAGE"))
        rr = safe_value(tree.FindNode(rf"{bpath}\Input\BASIS_RR"))
        diam = safe_value(tree.FindNode(rf"{bpath}\Subobjects\Column Internals\INT-1\Input\CA_DIAM\INT-1\CS-1"))
        qc = _extract_specific_duty_kw(tree, rf"{bpath}\Output\COND_DUTY")
        qr = _extract_specific_duty_kw(tree, rf"{bpath}\Output\REB_DUTY")
        d_str = f"D={diam} m, " if isinstance(diam, (int, float)) else ""
        return f"{d_str}N={nstg} stages, RR={rr}, Qc={qc} kW, Qr={qr} kW"
    if btype == "HEATX":
        area = safe_value(tree.FindNode(rf"{bpath}\Output\HX_AREAP")) or safe_value(tree.FindNode(rf"{bpath}\Output\AREA"))
        a_str = f"Area={area:.2f} m2, " if isinstance(area, (int, float)) and area > 0 else ""
        return f"{a_str}Duty Q={abs(q_kw or 0.0):.1f} kW"
    if btype == "RCSTR":
        vol = safe_value(tree.FindNode(rf"{bpath}\Input\VOL"))
        t = safe_value(tree.FindNode(rf"{bpath}\Output\B_TEMP"))
        return f"CSTR V={vol} m3, T={t} C, Q={q_kw or 0.0} kW"
    if btype == "RPLUG":
        l_m = safe_value(tree.FindNode(rf"{bpath}\Input\LENGTH"))
        d_m = safe_value(tree.FindNode(rf"{bpath}\Input\DIAM"))
        nt = safe_value(tree.FindNode(rf"{bpath}\Input\NTUBE")) or 1
        return f"PFR N={nt} tubes, D={d_m} m x L={l_m} m"
    if btype == "MCOMPR":
        nstg = safe_value(tree.FindNode(rf"{bpath}\Input\NSTAGE")) or 2
        return f"Multi-stage compressor ({nstg} stages), Power={w_kw or 0.0:.2f} kW"
    if w_kw is not None:
        return f"Shaft work P={w_kw:.2f} kW"
    if q_kw is not None:
        return f"Heat duty Q={q_kw:.2f} kW"
    return btype or "Unit block"


def _extract_specific_duty_kw(tree: Any, path: str) -> float:
    n = tree.FindNode(path)
    v = safe_value(n)
    return round(_to_kw(float(v), safe_unit(n)), 2) if isinstance(v, (int, float)) else 0.0


def _to_celsius(val: Any, unit: str) -> float | None:
    if not isinstance(val, (int, float)):
        return None
    u = (unit or "C").strip().upper()
    if u == "K":
        return float(val) - 273.15
    if u == "F":
        return (float(val) - 32.0) * 5.0 / 9.0
    return float(val)


def _to_kpa(val: Any, unit: str) -> float | None:
    if not isinstance(val, (int, float)):
        return None
    u = (unit or "bar").strip().lower()
    if u == "bar":
        return float(val) * 100.0
    if u == "mpa":
        return float(val) * 1000.0
    if u == "atm":
        return float(val) * 101.325
    if u in {"pa", "n/sqm"}:
        return float(val) * 0.001
    if u in {"psi", "psia"}:
        return float(val) * 6.89476
    return float(val)


def _to_m3_hr(val: Any, unit: str) -> float | None:
    if not isinstance(val, (int, float)):
        return None
    u = (unit or "").strip().lower()
    if u in {"l/min", "lit/min"}:
        return float(val) * 0.06
    if u in {"l/hr", "l/h", "lit/hr"}:
        return float(val) * 0.001
    if u in {"l/sec", "l/s", "lit/sec"}:
        return float(val) * 3.6
    if u in {"cum/sec", "m3/sec", "m3/s"}:
        return float(val) * 3600.0
    if u in {"cum/min", "m3/min"}:
        return float(val) * 60.0
    if u in {"ft3/hr", "cuft/hr"}:
        return float(val) * 0.0283168
    if u in {"gpm", "gal/min"}:
        return float(val) * 0.227125
    return float(val)


def _to_kg_m3(val: Any, unit: str) -> float | None:
    if not isinstance(val, (int, float)):
        return None
    u = (unit or "").strip().lower()
    if u in {"gm/cc", "g/cc", "g/cm3", "gm/ml", "g/ml", "kg/l"}:
        return float(val) * 1000.0
    if u in {"lb/cuft", "lb/ft3"}:
        return float(val) * 16.0185
    return float(val)


def _to_kw(val: float, unit: str) -> float:
    u = (unit or "").strip().lower()
    if u == "cal/sec":
        return val * 0.004184
    if u == "kcal/hr":
        return val * 4.184 / 3600.0
    if u == "gj/hr":
        return val * 1e6 / 3600.0
    if u == "watt" or u == "w":
        return val * 0.001
    if u == "mw":
        return val * 1000.0
    return val
