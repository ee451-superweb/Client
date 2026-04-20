"""Termux launcher for the interactive superweb client."""

from __future__ import annotations

import sys
from pathlib import Path

CLIENT_ROOT = Path(__file__).resolve().parents[2]
if str(CLIENT_ROOT) not in sys.path:
    sys.path.insert(0, str(CLIENT_ROOT))

from client_bootstrap import ensure_python_backend_on_syspath  # noqa: E402

ensure_python_backend_on_syspath()

from superweb_client.interactive import run_interactive_client  # noqa: E402


def main(argv: list[str] | None = None) -> int:
    """Run the shared interactive client in Termux."""

    return run_interactive_client(
        argv,
        description="superweb-client Termux terminal launcher",
        role="termux",
        default_client_name="termux superweb client",
    )


if __name__ == "__main__":
    raise SystemExit(main(sys.argv[1:]))
