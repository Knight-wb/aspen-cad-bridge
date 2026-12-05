"""Safe COM primitives, Tree introspection, ROT attachment, and PID lifecycle guards."""
from __future__ import annotations

import csv
import difflib
import io
import os
import re
import subprocess
import winreg
from pathlib import Path
from typing import Any, Iterator

import pythoncom
import win32com.client


ASPEN_EXECUTABLES = ("aspenplus.exe", "apwn.exe", "AspenModeler.exe", "BJacWin.exe")

# Mapping from internal COM ProgID version numbers to AspenTech marketing versions & databanks
ASPEN_VERSION_PROFILES: dict[str, dict[str, Any]] = {
    "42.0": {
        "marketing": "V15",
        "apv": "APV150",
        "pure": "PURE42",
        "apesv": "APESV150",
        "nist": "NISTV150",
        "ad_code": "4200",
        "has_hybrid_lib": True,
    },
    "41.0": {
        "marketing": "V14.2",
        "apv": "APV142",
        "pure": "PURE41",
        "apesv": "APESV142",
        "nist": "NISTV142",
        "ad_code": "4100",
        "has_hybrid_lib": True,
    },
    "40.0": {
        "marketing": "V14",
        "apv": "APV140",
        "pure": "PURE40",
        "apesv": "APESV140",
        "nist": "NISTV140",
        "ad_code": "4000",
        "has_hybrid_lib": True,
    },
    "39.0": {
        "marketing": "V12.1",
        "apv": "APV121",
        "pure": "PURE39",
        "apesv": "APESV121",
        "nist": "NISTV121",
        "ad_code": "3900",
        "has_hybrid_lib": True,
    },
    "38.0": {
        "marketing": "V12",
        "apv": "APV120",
        "pure": "PURE38",
        "apesv": "APESV120",
        "nist": "NISTV120",
        "ad_code": "3800",
        "has_hybrid_lib": True,
    },
    "37.0": {
        "marketing": "V11",
        "apv": "APV110",
        "pure": "PURE37",
        "apesv": "APESV110",
        "nist": "NISTV110",
        "ad_code": "3700",
        "has_hybrid_lib": False,
    },
    "36.0": {
        "marketing": "V10",
        "apv": "APV100",
        "pure": "PURE36",
        "apesv": "APESV100",
        "nist": "NISTV100",
        "ad_code": "3600",
        "has_hybrid_lib": False,
    },
    "35.0": {
        "marketing": "V9",
        "apv": "APV90",
        "pure": "PURE35",
        "apesv": "APESV90",
        "nist": "NISTV90",
        "ad_code": "3500",
        "has_hybrid_lib": False,
    },
    "34.0": {
        "marketing": "V8.8",
        "apv": "APV88",
        "pure": "PURE32",
        "apesv": "APESV88",
        "nist": "NISTV88",
        "ad_code": "3400",
        "has_hybrid_lib": False,
    },
}


def _parse_ver_tuple(ver_str: str) -> tuple[int, ...]:
    nums = re.findall(r"\d+", ver_str)
    return tuple(int(n) for n in nums) if nums else (0,)


def _extract_version_from_progid(progid: str | None) -> str:
    if not progid:
        return "40.0"
    m = re.search(r"(\d+\.\d+)", progid)
    if m:
        return m.group(1)
    m2 = re.search(r"\b(\d{4})\b", progid)
    if m2:
        code = int(m2.group(1))
        return f"{code // 100}.{code % 100}"
    return "40.0"


def build_version_profile(version_str: str) -> dict[str, Any]:
    """Return databank, library, EDR signature, and compatibility metadata for an Aspen version."""
    ver = (version_str or "40.0").strip()
    if ver not in ASPEN_VERSION_PROFILES:
        vt = _parse_ver_tuple(ver)
        major = vt[0] if vt else 40
        minor = vt[1] if len(vt) > 1 else 0
        norm_ver = f"{major}.{minor}"
        if norm_ver in ASPEN_VERSION_PROFILES:
            ver = norm_ver
        elif major >= 43:
            # Forward-compatible synthesis for future AspenTech releases
            v_tag = f"V{major - 27}"
            apv = f"APV{major - 27}0"
            raw = {
                "marketing": v_tag,
                "apv": apv,
                "pure": f"PURE{major}",
                "apesv": f"APESV{major - 27}0",
                "nist": f"NISTV{major - 27}0",
                "ad_code": f"{major}00",
                "has_hybrid_lib": True,
            }
        else:
            raw = ASPEN_VERSION_PROFILES["40.0"]
            ver = "40.0"
    if ver in ASPEN_VERSION_PROFILES:
        raw = ASPEN_VERSION_PROFILES[ver]

    major_num = _parse_ver_tuple(ver)[0]
    if major_num >= 37:
        tier = "full"
    elif major_num >= 35:
        tier = "partial"
    else:
        tier = "unsupported"

    apv = raw["apv"]
    pure = raw["pure"]
    apesv = raw["apesv"]
    nist = raw["nist"]
    marketing = raw["marketing"]
    edr_sig = (
        "AspenTech/EDR V14 (40.0.0.381)"
        if ver == "40.0"
        else f"AspenTech/EDR {marketing} ({ver}.0.0)"
    )

    return {
        "version": ver,
        "marketing_version": marketing,
        "default_databanks": [
            f"{apv} {pure}",
            f"{apv} AQUEOUS",
            f"{apv} SOLIDS",
            f"{apv} INORGANIC",
            f"{apesv} AP-EOS",
            f"{nist} NIST-TRC",
        ],
        "ad_code": raw["ad_code"],
        "has_hybrid_lib": bool(raw["has_hybrid_lib"]),
        "edr_file_signature": edr_sig,
        "compatibility_tier": tier,
    }


def _read_hkcr_curver(progid: str) -> str | None:
    try:
        with winreg.OpenKey(winreg.HKEY_CLASSES_ROOT, rf"{progid}\CurVer") as key:
            val, _ = winreg.QueryValueEx(key, "")
            return str(val).strip() if val else None
    except OSError:
        return None


def _enum_hkcr_prefix(pattern: re.Pattern[str]) -> list[str]:
    matches: list[str] = []
    try:
        with winreg.OpenKey(winreg.HKEY_CLASSES_ROOT, "") as root:
            i = 0
            while True:
                try:
                    name = winreg.EnumKey(root, i)
                    i += 1
                    if pattern.match(name):
                        matches.append(name)
                except OSError:
                    break
    except OSError:
        pass
    matches.sort(key=_parse_ver_tuple, reverse=True)
    return matches


def _hkcr_exists(progid: str) -> bool:
    try:
        with winreg.OpenKey(winreg.HKEY_CLASSES_ROOT, progid):
            return True
    except OSError:
        return False


def detect_aspen_environment(preferred_progid: str | None = None) -> dict[str, Any]:
    """Inspect Windows COM registry to auto-detect installed Aspen Plus / EDR / Dynamics versions."""
    env_ap = (preferred_progid or os.environ.get("ASPEN_PLUS_PROGID") or os.environ.get("ASPEN_PROGID") or "").strip()
    env_edr = (os.environ.get("ASPEN_EDR_PROGID") or "").strip()
    env_dyn = (os.environ.get("ASPEN_DYNAMICS_PROGID") or "").strip()

    ap_curver = _read_hkcr_curver("Apwn.Document")
    ap_versioned = _enum_hkcr_prefix(re.compile(r"^Apwn\.Document\.\d+\.\d+$", re.IGNORECASE))
    ap_has_generic = _hkcr_exists("Apwn.Document")

    edr_curver = _read_hkcr_curver("BJACWIN.BJACApp")
    edr_versioned = _enum_hkcr_prefix(re.compile(r"^BJACWIN\.BJACApp\.\d+\.\d+$", re.IGNORECASE))
    edr_has_generic = _hkcr_exists("BJACWIN.BJACApp")

    dyn_curver = _read_hkcr_curver("AD Application")
    dyn_versioned = _enum_hkcr_prefix(re.compile(r"^AD Application \d+$", re.IGNORECASE))
    dyn_has_generic = _hkcr_exists("AD Application")

    chosen_ap: str | None = None
    if env_ap:
        chosen_ap = env_ap
    elif ap_curver:
        chosen_ap = ap_curver
    elif ap_versioned:
        chosen_ap = ap_versioned[0]
    elif ap_has_generic:
        chosen_ap = "Apwn.Document"

    chosen_edr: str | None = None
    if env_edr:
        chosen_edr = env_edr
    elif edr_curver:
        chosen_edr = edr_curver
    elif edr_versioned:
        chosen_edr = edr_versioned[0]
    elif edr_has_generic:
        chosen_edr = "BJACWIN.BJACApp"

    chosen_dyn: str | None = None
    if env_dyn:
        chosen_dyn = env_dyn
    elif dyn_curver:
        chosen_dyn = dyn_curver
    elif dyn_versioned:
        chosen_dyn = dyn_versioned[0]
    elif dyn_has_generic:
        chosen_dyn = "AD Application"

    ver_str = _extract_version_from_progid(chosen_ap)
    profile = build_version_profile(ver_str)

    return {
        "aspen_plus_installed": bool(chosen_ap),
        "aspen_plus_progid": chosen_ap,
        "aspen_plus_curver": ap_curver,
        "installed_aspen_plus_progids": ap_versioned,
        "aspen_plus_version": profile["version"],
        "marketing_version": profile["marketing_version"],
        "compatibility_tier": profile["compatibility_tier"],
        "default_databanks": profile["default_databanks"],
        "has_hybrid_lib": profile["has_hybrid_lib"],
        "edr_installed": bool(chosen_edr),
        "edr_progid": chosen_edr,
        "installed_edr_progids": edr_versioned,
        "edr_file_signature": profile["edr_file_signature"],
        "dynamics_installed": bool(chosen_dyn),
        "dynamics_progid": chosen_dyn,
        "installed_dynamics_progids": dyn_versioned,
    }


def _build_candidate_progids(
    explicit: str | None,
    curver: str | None,
    versioned: list[str],
    generic: str,
) -> list[str]:
    ordered: list[str] = []
    for cand in [explicit, curver, *versioned, generic]:
        if cand and cand not in ordered:
            ordered.append(cand)
    return ordered


def dispatch_aspen_plus(progid: str | None = None) -> tuple[Any, dict[str, Any]]:
    """Launch an Aspen Plus COM instance across any registered version (V11~V14+)."""
    env = detect_aspen_environment(preferred_progid=progid)
    explicit = (progid or os.environ.get("ASPEN_PLUS_PROGID") or os.environ.get("ASPEN_PROGID") or "").strip() or None
    candidates = _build_candidate_progids(
        explicit,
        env.get("aspen_plus_curver"),
        env.get("installed_aspen_plus_progids", []),
        "Apwn.Document",
    )
    errors: list[str] = []
    for cand in candidates:
        try:
            ap = win32com.client.DispatchEx(cand)
            chosen_ver = _extract_version_from_progid(cand if "." in cand and any(ch.isdigit() for ch in cand) else env.get("aspen_plus_progid"))
            env["active_progid"] = cand
            env.update(build_version_profile(chosen_ver))
            return ap, env
        except Exception as exc:
            errors.append(f"{cand}: {exc}")
    raise RuntimeError(
        "无法启动 Aspen Plus COM 组件，请确认本机 Windows 已安装并注册 Aspen Plus（支持 V11~V14+）。"
        f" 已尝试 ProgID: {candidates}; 详情: {'; '.join(errors)}"
    )


def dispatch_aspen_edr(progid: str | None = None) -> tuple[Any, str]:
    """Launch an Aspen EDR COM instance across any registered version."""
    env = detect_aspen_environment()
    explicit = (progid or os.environ.get("ASPEN_EDR_PROGID") or "").strip() or None
    candidates = _build_candidate_progids(
        explicit,
        _read_hkcr_curver("BJACWIN.BJACApp"),
        env.get("installed_edr_progids", []),
        "BJACWIN.BJACApp",
    )
    errors: list[str] = []
    for cand in candidates:
        try:
            app = win32com.client.DispatchEx(cand)
            return app, cand
        except Exception as exc:
            errors.append(f"{cand}: {exc}")
    raise RuntimeError(
        "无法启动 Aspen EDR COM 组件，请确认本机已安装 Aspen Exchanger Design and Rating。"
        f" 已尝试 ProgID: {candidates}; 详情: {'; '.join(errors)}"
    )


def dispatch_aspen_dynamics(progid: str | None = None) -> tuple[Any, str]:
    """Launch an Aspen Plus Dynamics COM instance across any registered version."""
    env = detect_aspen_environment()
    explicit = (progid or os.environ.get("ASPEN_DYNAMICS_PROGID") or "").strip() or None
    candidates = _build_candidate_progids(
        explicit,
        _read_hkcr_curver("AD Application"),
        env.get("installed_dynamics_progids", []),
        "AD Application",
    )
    errors: list[str] = []
    for cand in candidates:
        try:
            app = win32com.client.DispatchEx(cand)
            return app, cand
        except Exception as exc:
            errors.append(f"{cand}: {exc}")
    raise RuntimeError(
        "无法启动 Aspen Plus Dynamics COM 组件，请确认本机已安装 Aspen Plus Dynamics。"
        f" 已尝试 ProgID: {candidates}; 详情: {'; '.join(errors)}"
    )


def list_process_pids(exe_names: tuple[str, ...] = ASPEN_EXECUTABLES) -> set[int]:
    """Return running PIDs matching any of the given executable names."""
    targets = {n.lower() for n in exe_names}
    pids: set[int] = set()
    try:
        out = subprocess.check_output(
            ["tasklist", "/FO", "CSV", "/NH"],
            text=True,
            encoding="oem",
            errors="ignore",
            creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0),
        )
        for row in csv.reader(io.StringIO(out)):
            if len(row) >= 2 and row[0].strip().lower() in targets:
                try:
                    pids.add(int(row[1].strip()))
                except ValueError:
                    pass
    except Exception:
        pass
    return pids


def kill_pids(pids: set[int]) -> list[int]:
    """Forcefully terminate specific PIDs (never kills untracked user windows)."""
    killed: list[int] = []
    for pid in pids:
        try:
            subprocess.run(
                ["taskkill", "/F", "/T", "/PID", str(pid)],
                capture_output=True,
                creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0),
                timeout=10,
            )
            killed.append(pid)
        except Exception:
            pass
    return killed


def safe_children(node: Any) -> list[Any]:
    """Safely return non-null child COM nodes; catches Aspen V14 leaf-node error 2010."""
    if node is None:
        return []
    try:
        els = node.Elements
        cnt = els.Count
        out = []
        for i in range(cnt):
            ch = els.Item(i)
            if ch is not None:
                out.append(ch)
        return out
    except Exception:
        return []


def safe_child_names(node: Any) -> list[str]:
    """Return child node names without failing on leaf nodes."""
    out: list[str] = []
    for ch in safe_children(node):
        try:
            out.append(str(ch.Name))
        except Exception:
            pass
    return out


def safe_value(node: Any) -> Any:
    """Safely read `.Value` from an Aspen IHNode."""
    if node is None:
        return None
    try:
        val = node.Value
        if isinstance(val, (int, float, str, bool)) or val is None:
            return val
        return str(val)
    except Exception:
        return None


def safe_unit(node: Any) -> str:
    """Safely read `.UnitString` from an Aspen IHNode."""
    if node is None:
        return ""
    try:
        u = node.UnitString
        return str(u) if u else ""
    except Exception:
        return ""


def safe_basis(node: Any) -> str:
    """Safely read `.Basis` from an Aspen IHNode."""
    if node is None:
        return ""
    try:
        b = node.Basis
        return str(b) if b else ""
    except Exception:
        return ""


def resolve_node_with_diagnostics(tree: Any, path: str) -> tuple[Any | None, dict[str, Any]]:
    """Find a node in Aspen `Tree` and return rich suggestions if missing."""
    norm = path.replace("/", "\\")
    if not norm.startswith("\\"):
        norm = "\\" + norm
    node = tree.FindNode(norm)
    if node is not None:
        return node, {}

    # Walk up to find deepest valid ancestor for actionable hints
    parts = [p for p in norm.split("\\") if p]
    missing_leaf = parts[-1] if parts else ""
    for idx in range(len(parts) - 1, 0, -1):
        anc_path = "\\" + "\\".join(parts[:idx])
        anc = tree.FindNode(anc_path)
        if anc is not None:
            siblings = safe_child_names(anc)
            target_seg = parts[idx]
            close = difflib.get_close_matches(target_seg.upper(), [s.upper() for s in siblings], n=8, cutoff=0.35)
            close_orig = [s for s in siblings if s.upper() in close]
            if not close_orig and missing_leaf:
                sub_matches = [s for s in siblings if missing_leaf.upper() in s.upper()][:10]
                close_orig = sub_matches
            return None, {
                "requested_path": norm,
                "nearest_valid_ancestor": anc_path,
                "missing_segment": target_seg,
                "similar_children": close_orig,
                "available_children_sample": siblings[:40],
                "total_children": len(siblings),
            }
    return None, {"requested_path": norm, "error": "Root \\Data not ready"}


def tree_to_dict(
    node: Any,
    max_depth: int = 2,
    compact: bool = True,
    max_children: int = 80,
) -> dict[str, Any]:
    """Serialize an Aspen IHNode subtree into a compact JSON-friendly structure."""
    val = safe_value(node)
    unit = safe_unit(node)
    basis = safe_basis(node)
    kids = safe_children(node)

    res: dict[str, Any] = {}
    if val is not None:
        res["value"] = val
    if unit:
        res["unit"] = unit
    if basis:
        res["basis"] = basis

    if max_depth <= 0 or not kids:
        return res

    children_map: dict[str, Any] = {}
    non_empty_count = 0
    for ch in kids:
        try:
            cname = str(ch.Name)
        except Exception:
            continue
        sub = tree_to_dict(ch, max_depth=max_depth - 1, compact=compact, max_children=max_children)
        if compact and not sub:
            continue
        children_map[cname] = sub
        non_empty_count += 1
        if non_empty_count >= max_children:
            children_map["__truncated__"] = f"Showing {max_children} of {len(kids)} children"
            break

    if children_map:
        res["children"] = children_map
    elif not compact and kids:
        res["child_names"] = [str(k.Name) for k in kids[:max_children]]
    return res


def search_tree_nodes(
    root_node: Any,
    root_path: str,
    keyword: str,
    max_depth: int = 4,
    limit: int = 40,
) -> list[dict[str, Any]]:
    """Breadth/depth search for variable names or values under `root_node`."""
    kw = keyword.strip().upper()
    hits: list[dict[str, Any]] = []

    def _dfs(n: Any, cur_path: str, depth: int) -> None:
        if len(hits) >= limit or depth < 0:
            return
        for ch in safe_children(n):
            if len(hits) >= limit:
                return
            try:
                cname = str(ch.Name)
            except Exception:
                continue
            cpath = f"{cur_path}\\{cname}"
            cval = safe_value(ch)
            if kw in cname.upper() or (isinstance(cval, str) and kw in cval.upper()):
                hits.append(
                    {
                        "path": cpath,
                        "name": cname,
                        "value": cval,
                        "unit": safe_unit(ch),
                    }
                )
            _dfs(ch, cpath, depth - 1)

    _dfs(root_node, root_path.rstrip("\\"), max_depth)
    return hits


def try_attach_rot_document(target_path: str | None = None) -> tuple[Any | None, str | None]:
    """Attempt to attach to an already-open Aspen Plus GUI document via Windows ROT."""
    try:
        rot = pythoncom.GetRunningObjectTable()
        ctx = pythoncom.CreateBindCtx(0)
        norm_target = str(Path(target_path).resolve()).lower() if target_path else None
        stem_target = Path(target_path).stem.lower() if target_path else None

        candidates: list[tuple[str, Any]] = []
        for mk in rot.EnumRunning():
            try:
                disp_name = mk.GetDisplayName(ctx, None)
            except Exception:
                continue
            low = disp_name.lower()
            if any(ext in low for ext in (".bkp", ".apw", ".apwz")):
                candidates.append((disp_name, mk))

        for disp_name, mk in candidates:
            low = disp_name.lower()
            try:
                resolved_cand = str(Path(disp_name).resolve()).lower()
            except Exception:
                resolved_cand = low
            if norm_target is None or resolved_cand == norm_target or (
                stem_target and Path(disp_name).stem.lower() == stem_target
            ):
                obj = rot.GetObject(mk)
                disp = win32com.client.Dispatch(obj.QueryInterface(pythoncom.IID_IDispatch))
                # Verify `.Tree` is accessible
                _ = disp.Tree
                return disp, disp_name
    except Exception:
        pass
    return None, None


def infer_block_type_from_path(tree: Any, block_path: str) -> str:
    """Detect Aspen unit operation model type (UPPERCASE) for any root or Hierarchy block path."""
    bnode = tree.FindNode(block_path)
    if bnode is not None:
        try:
            rt = bnode.AttributeValue(6)
            if isinstance(rt, str) and rt.strip() and rt.strip() != "0":
                return rt.strip().upper()
        except Exception:
            pass
    bt = safe_value(tree.FindNode(rf"{block_path}\Output\BLK_TYPE"))
    if bt and str(bt).strip() not in {"0", ""}:
        return str(bt).strip().upper()
    if tree.FindNode(rf"{block_path}\Ports\H(IN)") is not None:
        return "HEATX"
    if tree.FindNode(rf"{block_path}\Ports\LD(OUT)") is not None or tree.FindNode(rf"{block_path}\Ports\VD(OUT)") is not None:
        return "RADFRAC"
    if tree.FindNode(rf"{block_path}\Input\VOL") is not None:
        return "RCSTR"
    if tree.FindNode(rf"{block_path}\Input\OPT_TSPEC") is not None:
        return "RPLUG"
    if tree.FindNode(rf"{block_path}\Input\FRAC") is not None:
        return "FSPLIT"
    if tree.FindNode(rf"{block_path}\Input\EFF") is not None:
        return "PUMP"
    if tree.FindNode(rf"{block_path}\Output\QCALC") is not None:
        return "HEATER"
    return "MIXER"


def _is_hierarchy_block(tree: Any, block_path: str, bnode: Any) -> bool:
    try:
        rt = str(bnode.AttributeValue(6) or "").strip().upper()
        if rt == "HIERARCHY":
            return True
    except Exception:
        pass
    return tree.FindNode(rf"{block_path}\Data\Blocks") is not None


def iter_all_blocks(
    tree: Any,
    root: str = r"\Data\Blocks",
    prefix: str = "",
) -> Iterator[tuple[str, str, Any, str]]:
    """Recursively yield `(display_id, full_block_path, bnode, record_type_upper)` penetrating HIERARCHY."""
    root_node = tree.FindNode(root)
    if root_node is None:
        return
    for bnode in safe_children(root_node):
        bid = str(bnode.Name)
        full_path = rf"{root}\{bid}"
        disp_id = f"{prefix}.{bid}" if prefix else bid
        if _is_hierarchy_block(tree, full_path, bnode):
            yield from iter_all_blocks(tree, root=rf"{full_path}\Data\Blocks", prefix=disp_id)
        else:
            yield disp_id, full_path, bnode, infer_block_type_from_path(tree, full_path)


def iter_all_streams(
    tree: Any,
    streams_root: str = r"\Data\Streams",
    blocks_root: str = r"\Data\Blocks",
    prefix: str = "",
) -> Iterator[tuple[str, str, Any]]:
    """Recursively yield `(display_stream_id, full_stream_path, snode)` including inside HIERARCHY blocks."""
    s_root_node = tree.FindNode(streams_root)
    if s_root_node is not None:
        for snode in safe_children(s_root_node):
            sid = str(snode.Name)
            disp_sid = f"{prefix}.{sid}" if prefix else sid
            yield disp_sid, rf"{streams_root}\{sid}", snode

    b_root_node = tree.FindNode(blocks_root)
    if b_root_node is not None:
        for bnode in safe_children(b_root_node):
            bid = str(bnode.Name)
            full_bpath = rf"{blocks_root}\{bid}"
            disp_pfx = f"{prefix}.{bid}" if prefix else bid
            if _is_hierarchy_block(tree, full_bpath, bnode):
                yield from iter_all_streams(
                    tree,
                    streams_root=rf"{full_bpath}\Data\Streams",
                    blocks_root=rf"{full_bpath}\Data\Blocks",
                    prefix=disp_pfx,
                )
