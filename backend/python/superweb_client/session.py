"""High-level Python client session helpers."""

from __future__ import annotations

import socket
from dataclasses import dataclass

from .constants import (
    DEFAULT_CLIENT_NAME,
    DEFAULT_MAX_PROTOBUF_MESSAGE_SIZE,
    DEFAULT_TCP_CONNECT_TIMEOUT,
    DEFAULT_TCP_PORT,
    METHOD_FREE_CONTENT,
    METHOD_FIXED_MATRIX_VECTOR_MULTIPLICATION,
    STATUS_OK,
)
from .discovery import discover_main_node
from .float32_codec import pack_float32_values, unpack_float32_bytes
from .wire.runtime import (
    ClientResponse,
    MessageKind,
    build_client_join,
    build_client_request,
    recv_message,
    send_message,
)


@dataclass(slots=True)
class RequestResult:
    """Decoded client response plus any float32-decoded output."""

    response: ClientResponse
    output_values: list[float]


class SuperWebClientSession:
    """Simple TCP session for client join and request/response exchange."""

    def __init__(self, sock: socket.socket, *, max_message_size: int = DEFAULT_MAX_PROTOBUF_MESSAGE_SIZE) -> None:
        self.sock = sock
        self.max_message_size = max_message_size

    def close(self) -> None:
        """Close the underlying TCP socket."""

        try:
            self.sock.close()
        except OSError:
            return

    def join(self, client_name: str = DEFAULT_CLIENT_NAME) -> ClientResponse:
        """Send CLIENT_JOIN and expect the initial CLIENT_RESPONSE."""

        send_message(self.sock, build_client_join(client_name))
        response = self.expect_client_response()
        if response.status_code != STATUS_OK:
            raise RuntimeError(response.error_message or "CLIENT_JOIN failed")
        return response

    def request_fixed_matrix_vector(
        self,
        *,
        client_name: str,
        request_id: str,
        vector_values: list[float],
        iteration_count: int = 1,
        object_id: str = "",
        stream_id: str = "",
        timestamp_ms: int | None = None,
    ) -> RequestResult:
        """Send one fixed-matrix-vector request and return the decoded output vector."""

        vector_data = pack_float32_values(vector_values)
        return self.request_payload(
            client_name=client_name,
            request_id=request_id,
            method=METHOD_FIXED_MATRIX_VECTOR_MULTIPLICATION,
            payload=vector_data,
            payload_length=len(vector_values),
            iteration_count=iteration_count,
            object_id=object_id,
            stream_id=stream_id,
            timestamp_ms=timestamp_ms,
            decode_output_as_float32=True,
        )

    def request_free_content(
        self,
        *,
        client_name: str,
        request_id: str,
        content: str,
        iteration_count: int = 1,
        object_id: str = "",
        stream_id: str = "",
        timestamp_ms: int | None = None,
        method: str = METHOD_FREE_CONTENT,
    ) -> RequestResult:
        """Send one free-form UTF-8 payload request."""

        payload = content.encode("utf-8")
        return self.request_payload(
            client_name=client_name,
            request_id=request_id,
            method=method,
            payload=payload,
            payload_length=len(payload),
            iteration_count=iteration_count,
            object_id=object_id,
            stream_id=stream_id,
            timestamp_ms=timestamp_ms,
            decode_output_as_float32=False,
        )

    def request_payload(
        self,
        *,
        client_name: str,
        request_id: str,
        method: str,
        payload: bytes,
        payload_length: int,
        iteration_count: int = 1,
        object_id: str = "",
        stream_id: str = "",
        timestamp_ms: int | None = None,
        decode_output_as_float32: bool,
    ) -> RequestResult:
        """Send one structured request and optionally decode float32 output."""

        send_message(
            self.sock,
            build_client_request(
                client_name=client_name,
                request_id=request_id,
                method=method,
                vector_data=payload,
                object_id=object_id,
                stream_id=stream_id,
                timestamp_ms=timestamp_ms,
                vector_length=payload_length,
                iteration_count=iteration_count,
            ),
        )
        response = self.expect_client_response()
        output_values: list[float] = []
        if decode_output_as_float32 and response.output_vector:
            output_values = unpack_float32_bytes(response.output_vector)
        return RequestResult(response=response, output_values=output_values)

    def expect_client_response(self) -> ClientResponse:
        """Read one CLIENT_RESPONSE from the socket."""

        message = recv_message(self.sock, max_size=self.max_message_size)
        if message is None:
            raise ConnectionError("main node closed the TCP session")
        if message.kind != MessageKind.CLIENT_RESPONSE or message.client_response is None:
            raise ValueError(f"expected CLIENT_RESPONSE, got {message.kind.name}")
        return message.client_response


def resolve_main_node_endpoint(
    *,
    host: str | None,
    port: int | None,
    client_name: str,
    multicast_group: str,
    udp_port: int,
    discovery_timeout: float,
    discovery_attempts: int,
    discovery_retry_delay: float,
    buffer_size: int,
    multicast_ttl: int,
) -> tuple[str, int, str]:
    """Return the explicit or discovered main-node endpoint."""

    if host:
        resolved_port = port if port is not None else DEFAULT_TCP_PORT
        return host, resolved_port, "explicit"

    result = discover_main_node(
        client_name,
        multicast_group=multicast_group,
        udp_port=udp_port,
        discovery_timeout=discovery_timeout,
        discovery_attempts=discovery_attempts,
        discovery_retry_delay=discovery_retry_delay,
        buffer_size=buffer_size,
        multicast_ttl=multicast_ttl,
    )
    if not result.success or not result.peer_address:
        raise RuntimeError(result.message or "superweb-cluster main node discovery failed")

    resolved_port = port if port is not None else result.peer_port or DEFAULT_TCP_PORT
    return result.peer_address, resolved_port, result.source


def connect_session(host: str, port: int, *, timeout: float = DEFAULT_TCP_CONNECT_TIMEOUT) -> SuperWebClientSession:
    """Open one TCP session to a superweb-cluster main node."""

    sock = socket.create_connection((host, port), timeout=timeout)
    sock.settimeout(timeout)
    return SuperWebClientSession(sock)
