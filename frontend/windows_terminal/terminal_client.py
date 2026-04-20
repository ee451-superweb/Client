"""Windows terminal launcher for the interactive superweb client."""

from __future__ import annotations

import sys
from pathlib import Path

CLIENT_ROOT = Path(__file__).resolve().parents[2]
if str(CLIENT_ROOT) not in sys.path:
    sys.path.insert(0, str(CLIENT_ROOT))

from client_bootstrap import ensure_python_backend_on_syspath  # noqa: E402

ensure_python_backend_on_syspath()

from superweb_client.interactive import run_interactive_client  # noqa: E402
from superweb_client.logging_setup import configure_logging  # noqa: E402

from frontend.windows_terminal.firewall import WindowsFirewallGuard  # noqa: E402


def main(argv: list[str] | None = None) -> int:
    """Run the Windows terminal client with temporary mDNS firewall rules."""

    verbose = bool(argv and "--verbose" in argv)
    if verbose:
        configure_logging(verbose=True, role="windows-terminal")

    try:
        with WindowsFirewallGuard():
            return run_interactive_client(
                argv,
                description="superweb-client Windows terminal launcher",
                role="windows-terminal",
                default_client_name="windows superweb client",
            )
    except RuntimeError as exc:
        print(f"unable to configure Windows firewall for mDNS discovery: {exc}", flush=True)
        return 1


if __name__ == "__main__":
    raise SystemExit(main(sys.argv[1:]))
