"""Cross-platform entry point for the superweb-client Python end.

Responsibilities:

- ensure ``Client/python/`` is on ``sys.path`` so the per-domain packages
  (``core``, ``wire``, ``session``, ``terminal``, …) import directly when this
  script is invoked as ``python python/bootstrap.py``
- parse CLI flags shared by every platform (``--verbose`` for now; everything
  else is forwarded to the interactive driver)
- detect the current OS so the role label and default client name match the
  platform the operator is running from
- install the temporary mDNS firewall rules on Windows (no-op on Linux and
  macOS) for the duration of the interactive session
- hand off to ``session.driver.run_interactive_client`` for the actual loop
"""

from __future__ import annotations

import sys
from contextlib import nullcontext
from pathlib import Path

PYTHON_ROOT = Path(__file__).resolve().parent
if str(PYTHON_ROOT) not in sys.path:
    sys.path.insert(0, str(PYTHON_ROOT))

from core.logging_setup import configure_logging  # noqa: E402
from session.driver import run_interactive_client  # noqa: E402


def _platform_role() -> str:
    """Return the per-session log role tag for the current platform."""

    if sys.platform == "win32":
        return "windows-terminal"
    if sys.platform == "darwin":
        return "macos-terminal"
    return "linux-terminal"


def _platform_client_name() -> str:
    """Return the default client_name advertised to the main node."""

    if sys.platform == "win32":
        return "windows superweb client"
    if sys.platform == "darwin":
        return "macos superweb client"
    return "linux superweb client"


def _firewall_guard():
    """Return the firewall context manager appropriate for the current platform.

    On Windows the temporary UDP 5353 (mDNS) and TCP 52021 (data plane) rules
    are installed for the duration of the session and removed on exit. On
    every other platform there is nothing to install, so a ``nullcontext`` is
    returned so the caller can treat the result uniformly.
    """

    if sys.platform != "win32":
        return nullcontext()
    from terminal.firewall import WindowsFirewallGuard

    return WindowsFirewallGuard()


def main(argv: list[str] | None = None) -> int:
    """Run the cross-platform interactive client and return a process exit code."""

    effective_argv = list(argv) if argv is not None else sys.argv[1:]
    role = _platform_role()
    verbose = "--verbose" in effective_argv
    if verbose:
        configure_logging(verbose=True, role=role)

    try:
        with _firewall_guard():
            return run_interactive_client(
                effective_argv,
                description="superweb-client cross-platform interactive launcher",
                role=role,
                default_client_name=_platform_client_name(),
            )
    except RuntimeError as exc:
        print(f"unable to start interactive client: {exc}", flush=True)
        return 1


if __name__ == "__main__":
    sys.exit(main())
