"""Tests for the synced client runtime protocol helpers."""

from __future__ import annotations

import socket
import sys
import unittest
from pathlib import Path

CLIENT_ROOT = Path(__file__).resolve().parents[3]
PYTHON_BACKEND_ROOT = CLIENT_ROOT / "backend" / "python"
if str(PYTHON_BACKEND_ROOT) not in sys.path:
    sys.path.insert(0, str(PYTHON_BACKEND_ROOT))

from superweb_client.constants import METHOD_FIXED_MATRIX_VECTOR_MULTIPLICATION, METHOD_FREE_CONTENT, SUPERWEB_CLIENT_NAME  # noqa: E402
from superweb_client.vector import build_request_vector_spec, generate_default_request_vector_bytes  # noqa: E402
from superweb_client.wire.runtime import (  # noqa: E402
    MessageKind,
    build_client_join,
    build_client_request,
    build_client_response,
    build_task_accept,
    build_task_assign,
    build_task_fail,
    build_task_result,
    encode_envelope,
    parse_envelope,
    recv_message,
    send_message,
)


class RuntimeProtocolTests(unittest.TestCase):
    def test_client_join_request_round_trip(self) -> None:
        vector_spec = build_request_vector_spec()
        vector_data = generate_default_request_vector_bytes()

        join = parse_envelope(encode_envelope(build_client_join(SUPERWEB_CLIENT_NAME)))
        request = parse_envelope(
            encode_envelope(
                build_client_request(
                    client_name=SUPERWEB_CLIENT_NAME,
                    request_id="req-1",
                    method=METHOD_FIXED_MATRIX_VECTOR_MULTIPLICATION,
                    vector_data=vector_data,
                    object_id="matrix-A",
                    stream_id="stream-1",
                    vector_length=vector_spec.length,
                    timestamp_ms=1234,
                    iteration_count=9,
                )
            )
        )

        self.assertEqual(join.kind, MessageKind.CLIENT_JOIN)
        self.assertEqual(join.client_join.client_name, SUPERWEB_CLIENT_NAME)
        self.assertEqual(request.kind, MessageKind.CLIENT_REQUEST)
        self.assertEqual(request.client_request.request_id, "req-1")
        self.assertEqual(request.client_request.method, METHOD_FIXED_MATRIX_VECTOR_MULTIPLICATION)
        self.assertEqual(request.client_request.vector_length, vector_spec.length)
        self.assertEqual(request.client_request.iteration_count, 9)
        self.assertEqual(request.client_request.vector_data, vector_data)

    def test_client_response_round_trip(self) -> None:
        response = parse_envelope(
            encode_envelope(
                build_client_response(
                    request_id="req-1",
                    status_code=200,
                    method=METHOD_FIXED_MATRIX_VECTOR_MULTIPLICATION,
                    output_vector=b"\x00\x00\x80?",
                    output_length=1,
                    worker_count=2,
                    client_count=1,
                    client_id="client-1",
                    iteration_count=9,
                )
            )
        )

        self.assertEqual(response.kind, MessageKind.CLIENT_RESPONSE)
        self.assertEqual(response.client_response.request_id, "req-1")
        self.assertEqual(response.client_response.output_length, 1)
        self.assertEqual(response.client_response.worker_count, 2)
        self.assertEqual(response.client_response.client_id, "client-1")
        self.assertEqual(response.client_response.iteration_count, 9)

    def test_free_content_request_round_trip(self) -> None:
        payload = "hello from termux".encode("utf-8")
        request = parse_envelope(
            encode_envelope(
                build_client_request(
                    client_name=SUPERWEB_CLIENT_NAME,
                    request_id="text-1",
                    method=METHOD_FREE_CONTENT,
                    vector_data=payload,
                    vector_length=len(payload),
                    iteration_count=3,
                )
            )
        )

        self.assertEqual(request.kind, MessageKind.CLIENT_REQUEST)
        self.assertEqual(request.client_request.method, METHOD_FREE_CONTENT)
        self.assertEqual(request.client_request.vector_length, len(payload))
        self.assertEqual(request.client_request.iteration_count, 3)
        self.assertEqual(request.client_request.vector_data, payload)

    def test_task_messages_round_trip(self) -> None:
        vector_data = generate_default_request_vector_bytes()
        task_assign = parse_envelope(
            encode_envelope(
                build_task_assign(
                    request_id="req-1",
                    node_id="worker-1",
                    task_id="task-1",
                    method=METHOD_FIXED_MATRIX_VECTOR_MULTIPLICATION,
                    row_start=128,
                    row_end=256,
                    vector_data=vector_data,
                    object_id="matrix-A",
                    stream_id="stream-1",
                    vector_length=32_768,
                    timestamp_ms=1234,
                    iteration_count=12,
                )
            )
        )
        task_accept = parse_envelope(
            encode_envelope(
                build_task_accept(
                    request_id="req-1",
                    node_id="worker-1",
                    task_id="task-1",
                    status_code=202,
                    timestamp_ms=1235,
                )
            )
        )
        task_fail = parse_envelope(
            encode_envelope(
                build_task_fail(
                    request_id="req-1",
                    node_id="worker-1",
                    task_id="task-1",
                    status_code=500,
                    error_message="kernel launch failed",
                    timestamp_ms=1236,
                )
            )
        )
        task_result = parse_envelope(
            encode_envelope(
                build_task_result(
                    request_id="req-1",
                    node_id="worker-1",
                    task_id="task-1",
                    status_code=200,
                    row_start=128,
                    row_end=256,
                    output_vector=b"\x00\x00\x80?\x00\x00\x00@",
                    output_length=2,
                    timestamp_ms=1237,
                    iteration_count=12,
                )
            )
        )

        self.assertEqual(task_assign.kind, MessageKind.TASK_ASSIGN)
        self.assertEqual(task_assign.task_assign.row_start, 128)
        self.assertEqual(task_assign.task_assign.row_end, 256)
        self.assertEqual(task_assign.task_assign.iteration_count, 12)
        self.assertEqual(task_assign.task_assign.vector_data, vector_data)
        self.assertEqual(task_accept.kind, MessageKind.TASK_ACCEPT)
        self.assertEqual(task_accept.task_accept.status_code, 202)
        self.assertEqual(task_fail.kind, MessageKind.TASK_FAIL)
        self.assertEqual(task_fail.task_fail.error_message, "kernel launch failed")
        self.assertEqual(task_result.kind, MessageKind.TASK_RESULT)
        self.assertEqual(task_result.task_result.output_length, 2)
        self.assertEqual(task_result.task_result.iteration_count, 12)

    def test_framed_send_receive_round_trip(self) -> None:
        left, right = socket.socketpair()
        try:
            left.settimeout(1.0)
            right.settimeout(1.0)

            send_message(
                left,
                build_client_request(
                    client_name=SUPERWEB_CLIENT_NAME,
                    request_id="req-1",
                    method=METHOD_FIXED_MATRIX_VECTOR_MULTIPLICATION,
                    vector_data=generate_default_request_vector_bytes(),
                    iteration_count=4,
                ),
            )
            received = recv_message(right, max_size=4 * 1024 * 1024)

            self.assertIsNotNone(received)
            assert received is not None
            self.assertEqual(received.kind, MessageKind.CLIENT_REQUEST)
            self.assertEqual(received.client_request.vector_length, 32_768)
            self.assertEqual(received.client_request.iteration_count, 4)
        finally:
            left.close()
            right.close()


if __name__ == "__main__":
    unittest.main()
