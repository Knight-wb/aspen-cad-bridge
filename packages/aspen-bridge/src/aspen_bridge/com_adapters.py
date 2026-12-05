"""Generic thermal stream extraction and thin COM adapters for Aspen EDR & Dynamics."""
from __future__ import annotations

from dataclasses import asdict, dataclass
from pathlib import Path
from typing import Any

import pythoncom

from .com_utils import (
    dispatch_aspen_dynamics,
    dispatch_aspen_edr,
    iter_all_blocks,
    safe_children,
    safe_unit,
    safe_value,
)
from .extractor import _to_celsius, _to_kw


@dataclass
class ThermalStream:
    """Normalized process heating/cooling stream extracted from steady-state results."""

    stream_id: str
    name: str
    tin_c: float
    tout_c: float
    duty_kw: float
    source_block: str = ""
    phase_change: bool = False

    def to_dict(self) -> dict[str, Any]:
        return asdict(self)


def extract_thermal_streams_from_aspen(ap: Any) -> list[ThermalStream]:
    """Extract heating/cooling process streams from `Heater`, `HeatX`, and `RadFrac` blocks."""
    tree = ap.Tree
    if safe_value(tree.FindNode(r"\Data\Results Summary\Run-Status\Output\UOSSTAT2")) is None:
        try:
            ap.Engine.Run2(False)
        except Exception:
            pass
    streams: list[ThermalStream] = []

    def _stream_prefix(bpath: str) -> str:
        if r"\Data\Blocks" in bpath:
            parent_data = bpath.rsplit(r"\Blocks", 1)[0]
            return rf"{parent_data}\Streams"
        return r"\Data\Streams"

    for bid, bpath, _bnode, btype in iter_all_blocks(tree):
        s_root = _stream_prefix(bpath)
        leaf_bid = bid.split(".")[-1]

        if btype == "HEATER":
            q_node = tree.FindNode(rf"{bpath}\Output\QCALC")
            q_val = safe_value(q_node)
            if not isinstance(q_val, (int, float)) or abs(q_val) < 1.0:
                continue
            q_kw = abs(_to_kw(float(q_val), safe_unit(q_node)))
            in_s, out_s = _find_block_in_out_streams(tree, leaf_bid, streams_root=s_root)
            if in_s and out_s:
                t_in = _stream_temp_c(tree, in_s[0], streams_root=s_root)
                t_out = _stream_temp_c(tree, out_s[0], streams_root=s_root)
                if t_in is not None and t_out is not None:
                    streams.append(
                        ThermalStream(
                            stream_id=f"{bid}_{in_s[0]}",
                            name=f"{bid} ({in_s[0]}->{out_s[0]})",
                            tin_c=round(t_in, 2),
                            tout_c=round(t_out, 2),
                            duty_kw=round(q_kw, 2),
                            source_block=bid,
                            phase_change=abs(t_in - t_out) < 2.0,
                        )
                    )

        elif btype == "HEATX":
            q_node = tree.FindNode(rf"{bpath}\Output\HX_DUTY") or tree.FindNode(rf"{bpath}\Output\QCALC")
            q_val = safe_value(q_node)
            if not isinstance(q_val, (int, float)) or abs(q_val) < 1.0:
                continue
            q_kw = abs(_to_kw(float(q_val), safe_unit(q_node)))

            def _port_stream(port_name: str, fallback_inp: str) -> str | None:
                pnode = tree.FindNode(rf"{bpath}\Ports\{port_name}")
                ch = safe_children(pnode)
                if ch:
                    return str(ch[0].Name)
                v = safe_value(tree.FindNode(rf"{bpath}\Input\{fallback_inp}"))
                return str(v) if v else None

            hot_in = _port_stream("H(IN)", "FEEDS_HOT")
            cold_in = _port_stream("C(IN)", "FEEDS_COLD")
            hot_out = _port_stream("H(OUT)", "OUT_HOT")
            cold_out = _port_stream("C(OUT)", "OUT_COLD")
            if hot_in and hot_out:
                th1 = _stream_temp_c(tree, str(hot_in), streams_root=s_root)
                th2 = _stream_temp_c(tree, str(hot_out), streams_root=s_root)
                if th1 is not None and th2 is not None:
                    streams.append(
                        ThermalStream(
                            stream_id=f"{bid}_H",
                            name=f"{bid} hot ({hot_in}->{hot_out})",
                            tin_c=round(th1, 2),
                            tout_c=round(th2, 2),
                            duty_kw=round(q_kw, 2),
                            source_block=bid,
                            phase_change=abs(th1 - th2) < 2.0,
                        )
                    )
            if cold_in and cold_out:
                tc1 = _stream_temp_c(tree, str(cold_in), streams_root=s_root)
                tc2 = _stream_temp_c(tree, str(cold_out), streams_root=s_root)
                if tc1 is not None and tc2 is not None:
                    streams.append(
                        ThermalStream(
                            stream_id=f"{bid}_C",
                            name=f"{bid} cold ({cold_in}->{cold_out})",
                            tin_c=round(tc1, 2),
                            tout_c=round(tc2, 2),
                            duty_kw=round(q_kw, 2),
                            source_block=bid,
                            phase_change=abs(tc1 - tc2) < 2.0,
                        )
                    )

        elif btype == "RADFRAC":
            qc_node = tree.FindNode(rf"{bpath}\Output\COND_DUTY")
            qr_node = tree.FindNode(rf"{bpath}\Output\REB_DUTY")
            t_top = _to_celsius(
                safe_value(tree.FindNode(rf"{bpath}\Output\TOP_TEMP")),
                safe_unit(tree.FindNode(rf"{bpath}\Output\TOP_TEMP")),
            )
            t_bot = _to_celsius(
                safe_value(tree.FindNode(rf"{bpath}\Output\BOTTOM_TEMP")),
                safe_unit(tree.FindNode(rf"{bpath}\Output\BOTTOM_TEMP")),
            )
            qc_val = safe_value(qc_node)
            if isinstance(qc_val, (int, float)) and abs(qc_val) > 1.0 and t_top is not None:
                qc_kw = abs(_to_kw(float(qc_val), safe_unit(qc_node)))
                streams.append(
                    ThermalStream(
                        stream_id=f"{bid}_COND",
                        name=f"{bid} condenser",
                        tin_c=round(t_top + 0.5, 2),
                        tout_c=round(t_top, 2),
                        duty_kw=round(qc_kw, 2),
                        source_block=bid,
                        phase_change=True,
                    )
                )
            qr_val = safe_value(qr_node)
            if isinstance(qr_val, (int, float)) and abs(qr_val) > 1.0 and t_bot is not None:
                qr_kw = abs(_to_kw(float(qr_val), safe_unit(qr_node)))
                streams.append(
                    ThermalStream(
                        stream_id=f"{bid}_REB",
                        name=f"{bid} reboiler",
                        tin_c=round(t_bot, 2),
                        tout_c=round(t_bot + 0.5, 2),
                        duty_kw=round(qr_kw, 2),
                        source_block=bid,
                        phase_change=True,
                    )
                )
    return streams


class AspenEDRAdapter:
    """Thin COM connector for Aspen Exchanger Design and Rating (`BJACWIN.BJACApp`).

    Note: Supports COM connection, optional visibility toggle, opening an existing
    `.edr` file, and clean shutdown. Does not execute EDR sizing over COM.
    """

    def __init__(self) -> None:
        self.app: Any = None
        self.active_path: str | None = None
        self.progid: str | None = None

    def connect(self, filepath: str | None = None, visible: bool = False) -> dict[str, Any]:
        pythoncom.CoInitialize()
        if self.app is None:
            self.app, self.progid = dispatch_aspen_edr()
        try:
            self.app.Visible = bool(visible)
        except Exception:
            pass
        if filepath and Path(filepath).exists():
            resolved = str(Path(filepath).resolve())
            self.app.Open(resolved)
            self.active_path = resolved
        return {
            "engine": f"Aspen EDR ({self.progid or 'BJACWIN.BJACApp'})",
            "progid": self.progid,
            "connected": True,
            "active_file": self.active_path,
            "visible": visible,
        }

    def close(self) -> None:
        if self.app is not None:
            try:
                self.app.Quit()
            except Exception:
                pass
            self.app = None
            self.active_path = None
            self.progid = None


class AspenDynamicsAdapter:
    """COM controller for Aspen Plus Dynamics (`AD Application`)."""

    def __init__(self) -> None:
        self.app: Any = None
        self.doc: Any = None
        self.active_path: str | None = None
        self.progid: str | None = None

    def connect(self, dynf_path: str | None = None, visible: bool = False) -> dict[str, Any]:
        pythoncom.CoInitialize()
        if self.app is None:
            self.app, self.progid = dispatch_aspen_dynamics()
        self.app.Visible = bool(visible)
        if dynf_path and Path(dynf_path).exists():
            resolved = str(Path(dynf_path).resolve())
            self.doc = self.app.OpenDocument(resolved)
            self.active_path = resolved
        return {
            "engine": f"Aspen Plus Dynamics ({self.progid or 'AD Application'})",
            "progid": self.progid,
            "connected": True,
            "active_file": self.active_path,
            "visible": visible,
        }

    def run_dynamic_step(self, run_mode: str = "Dynamic", end_time_hr: float | None = None) -> dict[str, Any]:
        if self.doc is None:
            raise RuntimeError("No `.dynf` dynamic simulation document is open.")
        sim = self.doc
        sim.RunMode = run_mode
        if end_time_hr is not None:
            sim.EndTime = float(end_time_hr)
        sim.Run(True)
        return {"run_mode": run_mode, "end_time": getattr(sim, "Time", end_time_hr)}

    def extract_control_loops(self, ap_steady: Any = None) -> list[dict[str, Any]]:
        """Read PID controllers from an open `.dynf` document or steady-state Design-Spec blocks."""
        loops: list[dict[str, Any]] = []
        if self.doc is not None:
            try:
                fs = getattr(self.doc, "Flowsheet", None)
                blocks = getattr(fs, "Blocks", None) if fs is not None else None
                if blocks is not None:
                    for i in range(1, int(blocks.Count) + 1):
                        blk = blocks.Item(i)
                        bname = str(getattr(blk, "Name", ""))
                        btype = str(getattr(blk, "TypeName", getattr(blk, "Class", ""))).upper()
                        if "PID" in btype or bname.upper().startswith(("LIC", "PIC", "TIC", "FIC", "AIC")):
                            loops.append({
                                "tag": bname,
                                "source": "aspen_dynamics",
                                "controller_type": btype or "PIDIncr",
                                "pv_desc": str(getattr(blk, "PVName", "")),
                                "op_desc": str(getattr(blk, "OPName", "")),
                            })
            except Exception:
                pass
        if not loops and ap_steady is not None:
            try:
                ds_root = ap_steady.Tree.FindNode(r"\Data\Flowsheeting Options\Design-Spec")
                for ch in safe_children(ds_root):
                    ds_name = str(ch.Name)
                    loops.append({
                        "tag": ds_name,
                        "source": "steady_design_spec",
                        "controller_type": "DesignSpec",
                        "pv_desc": str(safe_value(ap_steady.Tree.FindNode(rf"\Data\Flowsheeting Options\Design-Spec\{ds_name}\Input\SPEC_EXPR")) or ""),
                        "op_desc": str(safe_value(ap_steady.Tree.FindNode(rf"\Data\Flowsheeting Options\Design-Spec\{ds_name}\Input\VARY_BLOCK")) or ""),
                    })
            except Exception:
                pass
        return loops

    def close(self) -> None:
        if self.app is not None:
            try:
                self.app.Quit()
            except Exception:
                pass
            self.app = None
            self.doc = None
            self.active_path = None
            self.progid = None


def _find_block_in_out_streams(
    tree: Any,
    bid: str,
    streams_root: str = r"\Data\Streams",
) -> tuple[list[str], list[str]]:
    ins, outs = [], []
    root_n = tree.FindNode(streams_root)
    if root_n is None:
        return ins, outs
    for snode in safe_children(root_n):
        sid = str(snode.Name)
        src = str(safe_value(tree.FindNode(rf"{streams_root}\{sid}\Output\SOURCE")) or "")
        dst = str(safe_value(tree.FindNode(rf"{streams_root}\{sid}\Output\DESTINATION")) or "")
        if dst == bid:
            ins.append(sid)
        if src == bid:
            outs.append(sid)
    return ins, outs


def _stream_temp_c(tree: Any, sid: str, streams_root: str = r"\Data\Streams") -> float | None:
    return _to_celsius(
        safe_value(tree.FindNode(rf"{streams_root}\{sid}\Output\TEMP_OUT\MIXED")),
        safe_unit(tree.FindNode(rf"{streams_root}\{sid}\Output\TEMP_OUT")),
    )
