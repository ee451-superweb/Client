"""Shared path bootstrap helpers for client-side Python entrypoints."""

from __future__ import annotations

import sys
from pathlib import Path


CLIENT_ROOT = Path(__file__).resolve().parent
PYTHON_BACKEND_ROOT = CLIENT_ROOT / "backend" / "python"


def ensure_client_root_on_syspath() -> Path:
    """Ensure the top-level Client workspace is importable."""

    client_root = str(CLIENT_ROOT)
    if client_root not in sys.path:
        sys.path.insert(0, client_root)
    return CLIENT_ROOT


def ensure_python_backend_on_syspath() -> Path:
    """Ensure the shared Python backend package is importable."""

    ensure_client_root_on_syspath()
    backend_root = str(PYTHON_BACKEND_ROOT)
    if backend_root not in sys.path:
        sys.path.insert(0, backend_root)
    return PYTHON_BACKEND_ROOT
