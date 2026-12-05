"""Offline unit tests for aspen-bridge (no live AspenTech license required)."""
from __future__ import annotations

import importlib
import sys
import tempfile
import unittest
from pathlib import Path

import numpy as np

PKG_SRC = Path(__file__).resolve().parents[1] / "src"
if str(PKG_SRC) not in sys.path:
    sys.path.insert(0, str(PKG_SRC))


class AspenBridgeOfflineTests(unittest.TestCase):
    def test_all_modules_import_cleanly(self) -> None:
        modules = (
            "aspen_bridge",
            "aspen_bridge.config",
            "aspen_bridge.com_utils",
            "aspen_bridge.client",
            "aspen_bridge.extractor",
            "aspen_bridge.com_adapters",
            "aspen_bridge.convergence_doctor",
            "aspen_bridge.optimization",
            "aspen_bridge.session_daemon",
            "aspen_bridge.mcp_server",
            "aspen_bridge.cli",
        )
        for mod in modules:
            imported = importlib.import_module(mod)
            self.assertIsNotNone(imported)

    def test_scratch_file_filter(self) -> None:
        from aspen_bridge.config import is_aspen_scratch_file

        with tempfile.TemporaryDirectory() as tmp:
            tdir = Path(tmp)
            his = tdir / "_1234.his"
            dmp = tdir / "crash.dmp"
            bkp = tdir / "model.bkp"
            his.write_text("x", encoding="utf-8")
            dmp.write_text("x", encoding="utf-8")
            bkp.write_text("x", encoding="utf-8")
            self.assertTrue(is_aspen_scratch_file(his))
            self.assertTrue(is_aspen_scratch_file(dmp))
            self.assertFalse(is_aspen_scratch_file(bkp))

    def test_version_profile_resolution(self) -> None:
        from aspen_bridge.com_utils import build_version_profile

        v14 = build_version_profile("40.0")
        self.assertEqual(v14["marketing_version"], "V14")
        self.assertEqual(v14["compatibility_tier"], "full")
        v10 = build_version_profile("36.0")
        self.assertEqual(v10["compatibility_tier"], "partial")

    def test_unit_conversions_and_utility_summary(self) -> None:
        from aspen_bridge.extractor import (
            _to_celsius,
            _to_kg_m3,
            _to_kpa,
            _to_kw,
            _to_m3_hr,
            summarize_external_utilities_kw,
        )

        self.assertAlmostEqual(_to_celsius(373.15, "K"), 100.0, places=3)
        self.assertAlmostEqual(_to_celsius(212.0, "F"), 100.0, places=3)
        self.assertAlmostEqual(_to_kpa(2.5, "bar"), 250.0, places=3)
        self.assertAlmostEqual(_to_m3_hr(1.0, "m3/sec"), 3600.0, places=3)
        self.assertAlmostEqual(_to_kg_m3(0.85, "g/cm3"), 850.0, places=3)
        self.assertAlmostEqual(_to_kw(1.5, "MW"), 1500.0, places=3)

        heat, cool, elec = summarize_external_utilities_kw([
            {"model_type": "HEATX", "duty_kw": 500.0},
            {"model_type": "RADFRAC", "reboiler_duty_kw": 320.0, "condenser_duty_kw": -280.0},
            {"model_type": "PUMP", "shaft_work_kw": 12.5},
        ])
        self.assertEqual((heat, cool, elec), (320.0, 280.0, 12.5))

    def test_nsga2_sorting_crowding_and_topsis(self) -> None:
        from aspen_bridge.optimization import (
            _crowding_distances,
            _fast_non_dominated_ranks,
            _select_topsis_knee,
        )

        f_mat = np.array([
            [1.0, 5.0],
            [2.0, 2.0],
            [5.0, 1.0],
            [4.0, 4.0],
        ])
        cv = np.zeros(4)
        ranks = _fast_non_dominated_ranks(f_mat, cv)
        self.assertEqual(ranks[0], 0)
        self.assertEqual(ranks[1], 0)
        self.assertEqual(ranks[2], 0)
        self.assertEqual(ranks[3], 1)

        crowd = _crowding_distances(f_mat, ranks)
        self.assertGreater(crowd[0], 1e8)
        self.assertGreater(crowd[2], 1e8)

        front = [{"id": 0}, {"id": 1}, {"id": 2}]
        knee = _select_topsis_knee(front, f_mat[:3])
        self.assertEqual(knee["id"], 1)

    def test_mcp_and_cli_surface(self) -> None:
        from aspen_bridge import cli, mcp_server

        expected_cli = {
            "detect", "status", "open", "gui", "tree", "search", "get", "set",
            "run", "sync-dp", "extract", "sensitivity", "nsga2",
            "edr-connect", "dynamics-connect", "save", "close",
        }
        self.assertEqual(set(cli.main.commands.keys()), expected_cli)

        tool_names = set(mcp_server.mcp._tool_manager._tools.keys())
        expected_mcp = {
            "aspen_session_status",
            "aspen_connect_or_open",
            "aspen_set_gui_visibility",
            "aspen_inspect_tree",
            "aspen_search_variables",
            "aspen_get_set_nodes",
            "aspen_run_simulation",
            "aspen_sync_column_pressure_drop",
            "aspen_extract_flowsheet_data",
            "aspen_sensitivity_sweep",
            "aspen_nsga2_optimize",
            "aspen_edr_connect",
            "aspen_dynamics_connect",
            "aspen_save_model",
            "aspen_close_sessions",
        }
        self.assertEqual(tool_names, expected_mcp)


if __name__ == "__main__":
    unittest.main()
