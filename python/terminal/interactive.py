"""Cross-platform interactive launcher for the superweb client terminal.

On Windows the launcher wraps the session in a temporary firewall guard so the
mDNS discovery and the artifact data plane are reachable without manual
configuration. On Linux and macOS no firewall guard is needed and the session
runs directly.
"""

from __future__ import annotations

import sys
from contextlib import nullcontext
from pathlib import Path

PYTHON_ROOT = Path(__file__).resolve().parents[1]
if str(PYTHON_ROOT) not in sys.path:
    sys.path.insert(0, str(PYTHON_ROOT))

from client_bootstrap import ensure_python_backend_on_syspath  # noqa: E402

ensure_python_backend_on_syspath()

from superweb_client.interactive import run_interactive_client  # noqa: E402
from superweb_client.logging_setup import configure_logging  # noqa: E402


def _platform_role() -> str:
    if sys.platform == "win32":
        return "windows-terminal"
    if sys.platform == "darwin":
        return "macos-terminal"
    return "linux-terminal"


def _platform_client_name() -> str:
    if sys.platform == "win32":
        return "windows superweb client"
    if sys.platform == "darwin":
        return "macos superweb client"
    return "linux superweb client"


def _firewall_guard():
    if sys.platform != "win32":
        return nullcontext()
    from terminal.firewall import WindowsFirewallGuard

    return WindowsFirewallGuard()


def main(argv: list[str] | None = None) -> int:
    """Run the shared interactive client with platform-appropriate setup."""

    role = _platform_role()
    verbose = bool(argv and "--verbose" in argv)
    if verbose:
        configure_logging(verbose=True, role=role)

    try:
        with _firewall_guard():
            return run_interactive_client(
                argv,
                description="superweb-client interactive terminal launcher",
                role=role,
                default_client_name=_platform_client_name(),
            )
    except RuntimeError as exc:
        print(f"unable to start interactive client: {exc}", flush=True)
        return 1


if __name__ == "__main__":
    raise SystemExit(main(sys.argv[1:]))
