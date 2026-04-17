"""Tests for interactive client helpers."""

from __future__ import annotations

import sys
import unittest
from pathlib import Path
from unittest import mock

CLIENT_ROOT = Path(__file__).resolve().parents[3]
if str(CLIENT_ROOT) not in sys.path:
    sys.path.insert(0, str(CLIENT_ROOT))

from client_bootstrap import ensure_python_backend_on_syspath  # noqa: E402

ensure_python_backend_on_syspath()

from superweb_client import interactive  # noqa: E402


class InteractiveClientTests(unittest.TestCase):
    def test_auto_spatial_object_id_keeps_required_workload_suffix(self) -> None:
        with mock.patch(
            "superweb_client.interactive._request_id_from_clock",
            return_value="spatial-object-1234567890",
        ):
            test_object_id = interactive._auto_spatial_object_id("test")
            runtime_object_id = interactive._auto_spatial_object_id("runtime")

        self.assertEqual(test_object_id, "spatial_convolution/spatial-object-1234567890/test")
        self.assertEqual(runtime_object_id, "spatial_convolution/spatial-object-1234567890/runtime")


if __name__ == "__main__":
    unittest.main()
