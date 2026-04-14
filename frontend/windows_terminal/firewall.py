"""Temporary Windows firewall rules used for mDNS discovery sessions."""

from __future__ import annotations

import subprocess
from dataclasses import dataclass


@dataclass(frozen=True)
class _FirewallRule:
    name: str
    direction: str
    port_argument: str


_RULES = (
    _FirewallRule(name="Allow SuperWeb-Client UDP 5353 Inbound", direction="in", port_argument="localport=5353"),
    _FirewallRule(name="Allow SuperWeb-Client UDP 5353 Outbound", direction="out", port_argument="remoteport=5353"),
)


def _run_netsh(*arguments: str) -> subprocess.CompletedProcess[str]:
    return subprocess.run(
        ["netsh", "advfirewall", "firewall", *arguments],
        capture_output=True,
        text=True,
        check=False,
    )


def add_mdns_rules() -> None:
    """Allow temporary inbound and outbound UDP traffic for mDNS discovery."""

    for rule in _RULES:
        result = _run_netsh(
            "add",
            "rule",
            f"name={rule.name}",
            f"dir={rule.direction}",
            "action=allow",
            "protocol=UDP",
            rule.port_argument,
            "enable=yes",
            "profile=any",
        )
        if result.returncode != 0:
            detail = (result.stderr or result.stdout).strip()
            raise RuntimeError(f"unable to add Windows firewall rule '{rule.name}': {detail}")


def remove_mdns_rules() -> None:
    """Remove the temporary mDNS firewall rules created for one client run."""

    for rule in _RULES:
        _run_netsh("delete", "rule", f"name={rule.name}")


class WindowsFirewallGuard:
    """Add temporary firewall rules for one interactive client session."""

    def __enter__(self) -> "WindowsFirewallGuard":
        add_mdns_rules()
        return self

    def __exit__(self, exc_type, exc, exc_tb) -> None:
        remove_mdns_rules()
