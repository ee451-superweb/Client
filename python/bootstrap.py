"""Shared sys.path helper for client-side Python entrypoints."""

from __future__ import annotations

import sys
from pathlib import Path


PYTHON_ROOT = Path(__file__).resolve().parent
CLIENT_ROOT = PYTHON_ROOT.parent


def ensure_python_root_on_syspath() -> Path:
    """Add ``Client/python/`` to ``sys.path`` so the per-domain packages import directly."""

    python_root = str(PYTHON_ROOT)
    if python_root not in sys.path:
        sys.path.insert(0, python_root)
    return PYTHON_ROOT


def ensure_client_root_on_syspath() -> Path:
    """Add the top-level ``Client/`` workspace to ``sys.path``."""

    client_root = str(CLIENT_ROOT)
    if client_root not in sys.path:
        sys.path.insert(0, client_root)
    return CLIENT_ROOT
