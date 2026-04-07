"""Tests for the standalone client discovery protocol helpers."""

import unittest

from constants import DEFAULT_TCP_PORT, MDNS_SERVICE_TYPE
from protocol import (
    build_announce_message,
    build_discover_message,
    describe_discovery_message,
    parse_announce_message,
    parse_discover_message,
)


class ProtocolTests(unittest.TestCase):
    def test_discover_round_trip(self) -> None:
        message = build_discover_message("termux home client")
        self.assertTrue(parse_discover_message(message))
        self.assertEqual(
            describe_discovery_message(message),
            f"mDNS PTR query for {MDNS_SERVICE_TYPE}",
        )

    def test_announce_round_trip(self) -> None:
        message = build_announce_message("10.0.0.5", DEFAULT_TCP_PORT, "home scheduler")
        payload = parse_announce_message(message)
        self.assertIsNotNone(payload)
        assert payload is not None
        self.assertEqual(payload.host, "10.0.0.5")
        self.assertEqual(payload.port, DEFAULT_TCP_PORT)
        self.assertEqual(payload.node_name, "home scheduler")
        self.assertIn("home scheduler", describe_discovery_message(message))


if __name__ == "__main__":
    unittest.main()
