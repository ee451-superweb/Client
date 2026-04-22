"""Shared path bootstrap helpers for client-side Python entrypoints."""

from __future__ import annotations

import sys
from pathlib import Path


PYTHON_ROOT = Path(__file__).resolve().parent
CLIENT_ROOT = PYTHON_ROOT.parent


def ensure_python_root_on_syspath() -> Path:
    """Ensure the Python end of the client workspace is importable.

    With ``Client/python/`` on ``sys.path`` both ``client_bootstrap`` and
    ``superweb_client`` resolve directly without any further indirection.
    """

    python_root = str(PYTHON_ROOT)
    if python_root not in sys.path:
        sys.path.insert(0, python_root)
    return PYTHON_ROOT


def ensure_client_root_on_syspath() -> Path:
    """Ensure the top-level Client workspace is importable."""

    client_root = str(CLIENT_ROOT)
    if client_root not in sys.path:
        sys.path.insert(0, client_root)
    return CLIENT_ROOT


def ensure_python_backend_on_syspath() -> Path:
    """Ensure the shared Python backend package is importable.

    Kept for callers that were written against the previous layout where the
    Python backend lived under ``backend/python/``.
    """

    return ensure_python_root_on_syspath()
