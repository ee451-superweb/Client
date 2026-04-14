"""Compatibility re-exports for the synced client discovery wire protocol."""

from __future__ import annotations

import sys
from pathlib import Path

CLIENT_ROOT = Path(__file__).resolve().parents[2]
SOURCE_ROOT = CLIENT_ROOT / "src"
if str(SOURCE_ROOT) not in sys.path:
    sys.path.insert(0, str(SOURCE_ROOT))

from superweb_client.wire.discovery import *  # noqa: F401,F403,E402
