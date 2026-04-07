"""Tests for the standalone client runtime protocol helpers."""

import socket
import unittest

from runtime_protocol import (
    MessageKind,
    build_client_join,
    build_client_request,
    encode_envelope,
    parse_envelope,
    recv_message,
    send_message,
)


class RuntimeProtocolTests(unittest.TestCase):
    def test_client_join_request_round_trip(self) -> None:
        join = parse_envelope(encode_envelope(build_client_join("termux home client")))
        request = parse_envelope(encode_envelope(build_client_request("termux home client", "req-1", "text", "hello")))

        self.assertEqual(join.kind, MessageKind.CLIENT_JOIN)
        self.assertEqual(join.client_join.client_name, "termux home client")
        self.assertEqual(request.kind, MessageKind.CLIENT_REQUEST)
        self.assertEqual(request.client_request.request_id, "req-1")
        self.assertEqual(request.client_request.payload, "hello")

    def test_framed_send_receive_round_trip(self) -> None:
        left, right = socket.socketpair()
        try:
            left.settimeout(1.0)
            right.settimeout(1.0)

            send_message(left, build_client_request("termux home client", "req-1", "text", "hello"))
            received = recv_message(right)

            self.assertIsNotNone(received)
            assert received is not None
            self.assertEqual(received.kind, MessageKind.CLIENT_REQUEST)
            self.assertEqual(received.client_request.payload, "hello")
        finally:
            left.close()
            right.close()


if __name__ == "__main__":
    unittest.main()
