"""High-level Python client session helpers."""

from __future__ import annotations

import socket
import threading
import time
from collections import defaultdict, deque
from dataclasses import dataclass
from pathlib import Path

from .constants import (
    DEFAULT_CLIENT_NAME,
    DEFAULT_ARTIFACT_TRANSFER_TIMEOUT,
    DEFAULT_CLIENT_INFO_FAILURE_LIMIT,
    DEFAULT_CLIENT_INFO_INTERVAL,
    DEFAULT_DOWNLOAD_DIR,
    DEFAULT_MAX_PROTOBUF_MESSAGE_SIZE,
    DEFAULT_TCP_CONNECT_TIMEOUT,
    DEFAULT_TCP_PORT,
    METHOD_FREE_CONTENT,
    METHOD_FIXED_MATRIX_VECTOR_MULTIPLICATION,
    METHOD_SPATIAL_CONVOLUTION,
    STATUS_OK,
)
from .discovery import discover_main_node
from .float32_codec import pack_float32_values, unpack_float32_bytes
from .transport.large_data_transfer import fetch_artifact_to_file
from .wire.runtime import (
    ClientResponse,
    FixedMatrixVectorRequestPayload,
    MessageKind,
    SpatialConvolutionRequestPayload,
    build_heartbeat_ok,
    build_client_join,
    build_client_info_request,
    build_client_request,
    recv_message,
    send_message,
)


@dataclass(slots=True)
class RequestResult:
    """Decoded client response plus any float32-decoded output."""

    response: ClientResponse
    output_values: list[float]
    output_bytes: bytes
    saved_output_path: Path | None = None
    artifact_path: Path | None = None
    artifact_downloaded: bool = False


_INVALID_OUTPUT_PATH_CHARS = str.maketrans({char: "-" for char in '<>:"/\\|?*'})


def _sanitize_output_component(value: str, fallback: str) -> str:
    sanitized = value.translate(_INVALID_OUTPUT_PATH_CHARS).strip(" .-_")
    return sanitized or fallback


class SuperWebClientSession:
    """Simple TCP session for client join and request/response exchange."""

    def __init__(
        self,
        sock: socket.socket,
        *,
        max_message_size: int = DEFAULT_MAX_PROTOBUF_MESSAGE_SIZE,
        artifact_timeout: float = DEFAULT_ARTIFACT_TRANSFER_TIMEOUT,
        artifact_download_dir: Path | None = None,
    ) -> None:
        self.sock = sock
        self.max_message_size = max_message_size
        self.artifact_timeout = artifact_timeout
        self.artifact_download_dir = DEFAULT_DOWNLOAD_DIR if artifact_download_dir is None else Path(artifact_download_dir)
        self.client_name = DEFAULT_CLIENT_NAME
        self.client_id = ""
        self._send_lock = threading.Lock()
        self._condition = threading.Condition()
        self._closed_reason: str | None = None
        self._response_queue = deque()
        self._info_reply_queue: dict[int, deque] = defaultdict(deque)
        self._pending_request_ids: set[str] = set()
        self._info_poll_failures = 0
        self._info_request_in_flight_ms: int | None = None
        self._stop_event = threading.Event()
        self._system_dead = False
        self._reader_thread = threading.Thread(target=self._reader_loop, name="superweb-client-reader", daemon=True)
        self._reader_thread.start()
        self._info_poll_thread: threading.Thread | None = None

    def close(self) -> None:
        """Close the underlying TCP socket."""

        self._stop_event.set()
        try:
            self.sock.close()
        except OSError:
            pass
        finally:
            with self._condition:
                if self._closed_reason is None:
                    self._closed_reason = "client session closed"
                self._condition.notify_all()

    def _ensure_alive(self) -> None:
        if self._system_dead:
            raise ConnectionError("main node info polling failed repeatedly; treating the system as dead")
        if self._closed_reason is not None:
            raise ConnectionError(self._closed_reason)

    def _reader_loop(self) -> None:
        while not self._stop_event.is_set():
            try:
                message = recv_message(self.sock, max_size=self.max_message_size)
            except socket.timeout:
                continue
            except (OSError, ValueError, ConnectionError) as exc:
                with self._condition:
                    if self._closed_reason is None:
                        self._closed_reason = str(exc)
                    self._condition.notify_all()
                return

            if message is None:
                with self._condition:
                    if self._closed_reason is None:
                        self._closed_reason = "main node closed the TCP session"
                    self._condition.notify_all()
                return

            if message.kind == MessageKind.HEARTBEAT and message.heartbeat is not None:
                with self._send_lock:
                    send_message(
                        self.sock,
                        build_heartbeat_ok(
                            node_name=self.client_name,
                            heartbeat_unix_time_ms=message.heartbeat.unix_time_ms,
                        ),
                    )
                continue

            with self._condition:
                if message.kind == MessageKind.CLIENT_RESPONSE and message.client_response is not None:
                    self._response_queue.append(message.client_response)
                elif message.kind == MessageKind.CLIENT_INFO_REPLY and message.client_info_reply is not None:
                    self._info_reply_queue[message.client_info_reply.request_timestamp_ms].append(message.client_info_reply)
                    self._info_poll_failures = 0
                    if self._info_request_in_flight_ms == message.client_info_reply.request_timestamp_ms:
                        self._info_request_in_flight_ms = None
                else:
                    if self._closed_reason is None:
                        self._closed_reason = f"unexpected runtime message: {message.kind.name}"
                self._condition.notify_all()

    def _wait_for(self, timeout: float | None, pop_message, description: str):
        deadline = None if timeout is None else (time.monotonic() + timeout)
        with self._condition:
            while True:
                message = pop_message()
                if message is not None:
                    return message
                if self._closed_reason is not None:
                    raise ConnectionError(self._closed_reason)
                if deadline is None:
                    self._condition.wait(0.5)
                    continue
                remaining = deadline - time.monotonic()
                if remaining <= 0:
                    raise socket.timeout(f"timed out waiting for {description}")
                self._condition.wait(remaining)

    def _pop_client_response(self):
        return self._response_queue.popleft() if self._response_queue else None

    def _pop_client_info_reply(self, request_timestamp_ms: int):
        queue = self._info_reply_queue.get(request_timestamp_ms)
        if not queue:
            return None
        message = queue.popleft()
        if not queue:
            self._info_reply_queue.pop(request_timestamp_ms, None)
        return message

    def _start_info_polling(self) -> None:
        if self._info_poll_thread is not None and self._info_poll_thread.is_alive():
            return
        self._info_poll_thread = threading.Thread(
            target=self._client_info_poll_loop,
            name="superweb-client-info",
            daemon=True,
        )
        self._info_poll_thread.start()

    def _client_info_poll_loop(self) -> None:
        while not self._stop_event.wait(DEFAULT_CLIENT_INFO_INTERVAL):
            should_close = False
            with self._condition:
                has_pending_requests = bool(self._pending_request_ids)
                if not self.client_id or not has_pending_requests:
                    self._info_request_in_flight_ms = None
                    self._info_poll_failures = 0
                    continue
                if self._info_request_in_flight_ms is not None:
                    self._info_poll_failures += 1
                    self._info_request_in_flight_ms = None
                if self._info_poll_failures >= DEFAULT_CLIENT_INFO_FAILURE_LIMIT:
                    self._system_dead = True
                    if self._closed_reason is None:
                        self._closed_reason = (
                            f"client info polling failed {DEFAULT_CLIENT_INFO_FAILURE_LIMIT} consecutive times"
                        )
                    self._condition.notify_all()
                    should_close = True
                request_timestamp_ms = int(time.time() * 1000)
                self._info_request_in_flight_ms = request_timestamp_ms
            if should_close:
                self.close()
                return
            try:
                with self._send_lock:
                    send_message(
                        self.sock,
                        build_client_info_request(
                            client_id=self.client_id,
                            client_name=self.client_name,
                            timestamp_ms=request_timestamp_ms,
                        ),
                    )
            except (OSError, ValueError, ConnectionError):
                with self._condition:
                    self._info_request_in_flight_ms = None
                    self._info_poll_failures += 1
                    if self._info_poll_failures >= DEFAULT_CLIENT_INFO_FAILURE_LIMIT:
                        self._system_dead = True
                        if self._closed_reason is None:
                            self._closed_reason = (
                                f"client info polling failed {DEFAULT_CLIENT_INFO_FAILURE_LIMIT} consecutive times"
                            )
                        self._condition.notify_all()
                        should_close = True
                if should_close:
                    self.close()
                    return

    def _mark_request_started(self, request_id: str) -> None:
        with self._condition:
            self._pending_request_ids.add(request_id)
        self._start_info_polling()

    def _mark_request_finished(self, request_id: str) -> None:
        with self._condition:
            self._pending_request_ids.discard(request_id)
            if not self._pending_request_ids:
                self._info_request_in_flight_ms = None
                self._info_poll_failures = 0

    def _wait_for_client_info_reply(self, request_timestamp_ms: int, *, timeout: float | None):
        return self._wait_for(
            timeout,
            lambda: self._pop_client_info_reply(request_timestamp_ms),
            f"client info reply for {request_timestamp_ms}",
        )

    def _has_pending_requests(self) -> bool:
        with self._condition:
            return bool(self._pending_request_ids)

    def join(self, client_name: str = DEFAULT_CLIENT_NAME) -> ClientResponse:
        """Send CLIENT_JOIN and expect the initial CLIENT_RESPONSE."""

        self._ensure_alive()
        self.client_name = client_name
        with self._send_lock:
            send_message(self.sock, build_client_join(client_name))
        response = self.expect_client_response()
        if response.status_code != STATUS_OK:
            raise RuntimeError(response.error_message or "CLIENT_JOIN failed")
        self.client_id = response.client_id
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
            request_payload=FixedMatrixVectorRequestPayload(
                vector_length=len(vector_values),
                vector_data=vector_data,
            ),
            iteration_count=iteration_count,
            object_id=object_id,
            stream_id=stream_id,
            timestamp_ms=timestamp_ms,
            decode_output_as_float32=True,
        )

    def request_spatial_convolution(
        self,
        *,
        client_name: str,
        request_id: str,
        workload: str = "test",
        object_id: str | None = None,
        iteration_count: int = 1,
        stream_id: str = "",
        timestamp_ms: int | None = None,
    ) -> RequestResult:
        """Send one spatial-convolution request that resolves to a named workload."""

        normalized_workload = workload.strip().lower() or "test"
        if normalized_workload not in {"test", "runtime"}:
            raise ValueError("spatial workload must be 'test' or 'runtime'")
        resolved_object_id = object_id or f"spatial_convolution/{normalized_workload}"
        return self.request_payload(
            client_name=client_name,
            request_id=request_id,
            method=METHOD_SPATIAL_CONVOLUTION,
            request_payload=SpatialConvolutionRequestPayload(),
            iteration_count=iteration_count,
            object_id=resolved_object_id,
            stream_id=stream_id,
            timestamp_ms=timestamp_ms,
            decode_output_as_float32=False,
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
            request_payload=FixedMatrixVectorRequestPayload(
                vector_length=len(payload),
                vector_data=payload,
            ),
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
        request_payload,
        iteration_count: int = 1,
        object_id: str = "",
        stream_id: str = "",
        timestamp_ms: int | None = None,
        decode_output_as_float32: bool,
    ) -> RequestResult:
        """Send one structured request and optionally decode float32 output."""

        self._ensure_alive()
        self.client_name = client_name
        with self._send_lock:
            send_message(
                self.sock,
                build_client_request(
                    client_name=client_name,
                    request_id=request_id,
                    method=method,
                    vector_data=(request_payload.vector_data if hasattr(request_payload, "vector_data") else b""),
                    object_id=object_id,
                    stream_id=stream_id,
                    timestamp_ms=timestamp_ms,
                    iteration_count=iteration_count,
                    request_payload=request_payload,
                ),
            )
            self._mark_request_started(request_id)
        response = self.expect_client_response()
        output_bytes, saved_output_path, artifact_path, artifact_downloaded = self._materialize_response_output(response)
        output_values: list[float] = []
        if decode_output_as_float32 and output_bytes:
            output_values = unpack_float32_bytes(output_bytes)
        return RequestResult(
            response=response,
            output_values=output_values,
            output_bytes=output_bytes,
            saved_output_path=saved_output_path,
            artifact_path=artifact_path,
            artifact_downloaded=artifact_downloaded,
        )

    def _build_output_path(self, response: ClientResponse, *, content_type: str | None = None) -> Path:
        self.artifact_download_dir.mkdir(parents=True, exist_ok=True)
        method_component = _sanitize_output_component(response.method or "response", "response")
        request_component = _sanitize_output_component(response.request_id or "response", "response")
        suffix = ".txt" if (content_type or "").startswith("text/") or response.method == METHOD_FREE_CONTENT else ".bin"
        base_name = f"{method_component}-{request_component}"
        candidate = self.artifact_download_dir / f"{base_name}{suffix}"
        if not candidate.exists():
            return candidate
        for index in range(1, 10_000):
            candidate = self.artifact_download_dir / f"{base_name}-{index}{suffix}"
            if not candidate.exists():
                return candidate
        raise RuntimeError("unable to allocate a unique output path in the client download directory")

    def _materialize_response_output(self, response: ClientResponse) -> tuple[bytes, Path | None, Path | None, bool]:
        if response.result_artifact is None:
            output_bytes = response.output_vector
            if not output_bytes:
                return b"", None, None, False
            output_path = self._build_output_path(response)
            output_path.write_bytes(output_bytes)
            return output_bytes, output_path, None, False

        artifact_path = self._build_output_path(
            response,
            content_type=response.result_artifact.content_type,
        )
        fetch_artifact_to_file(
            response.result_artifact,
            artifact_path,
            timeout=self.artifact_timeout,
        )
        output_bytes = b""
        if response.result_artifact.size_bytes <= 16 * 1024 * 1024:
            output_bytes = artifact_path.read_bytes()
        return output_bytes, artifact_path, artifact_path, True

    def expect_client_response(self) -> ClientResponse:
        """Read one CLIENT_RESPONSE from the socket."""

        self._ensure_alive()
        response = self._wait_for(
            None,
            self._pop_client_response,
            "client response",
        )
        self._mark_request_finished(response.request_id)
        return response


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


def connect_session(
    host: str,
    port: int,
    *,
    timeout: float = DEFAULT_TCP_CONNECT_TIMEOUT,
    artifact_timeout: float = DEFAULT_ARTIFACT_TRANSFER_TIMEOUT,
    artifact_download_dir: Path | None = None,
) -> SuperWebClientSession:
    """Open one TCP session to a superweb-cluster main node."""

    sock = socket.create_connection((host, port), timeout=timeout)
    sock.settimeout(timeout)
    return SuperWebClientSession(
        sock,
        artifact_timeout=artifact_timeout,
        artifact_download_dir=artifact_download_dir,
    )
