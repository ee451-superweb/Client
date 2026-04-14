"""Windows terminal launcher for the interactive superweb client."""

from __future__ import annotations

import sys
from pathlib import Path

CLIENT_ROOT = Path(__file__).resolve().parents[2]
PYTHON_BACKEND_ROOT = CLIENT_ROOT / "backend" / "python"
if str(CLIENT_ROOT) not in sys.path:
    sys.path.insert(0, str(CLIENT_ROOT))
if str(PYTHON_BACKEND_ROOT) not in sys.path:
    sys.path.insert(0, str(PYTHON_BACKEND_ROOT))

from superweb_client.interactive import run_interactive_client  # noqa: E402

from frontend.windows_terminal.firewall import WindowsFirewallGuard  # noqa: E402


def main(argv: list[str] | None = None) -> int:
    """Run the Windows terminal client with temporary mDNS firewall rules."""

    try:
        with WindowsFirewallGuard():
            return run_interactive_client(
                argv,
                description="superweb-client Windows terminal launcher",
            )
    except RuntimeError as exc:
        print(f"unable to configure Windows firewall for mDNS discovery: {exc}", flush=True)
        return 1


if __name__ == "__main__":
    raise SystemExit(main(sys.argv[1:]))
