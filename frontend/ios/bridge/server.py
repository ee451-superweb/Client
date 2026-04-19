"""HTTP bridge for the iOS simulator frontend.

The simulator app talks to this local bridge over HTTP. The bridge reuses the
existing Python backend for discovery, TCP session management, and request
execution so the iOS UI can be exercised without reimplementing the protobuf
runtime in Swift yet.
"""

from __future__ import annotations

import argparse
import json
import logging
import socketserver
import threading
import time
import uuid
from http import HTTPStatus
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from typing import Any

CLIENT_ROOT = Path(__file__).resolve().parents[3]

import sys

if str(CLIENT_ROOT) not in sys.path:
    sys.path.insert(0, str(CLIENT_ROOT))

from client_bootstrap import ensure_python_backend_on_syspath

ensure_python_backend_on_syspath()

from superweb_client.constants import (  # noqa: E402
    DEFAULT_BUFFER_SIZE,
    DEFAULT_CLIENT_NAME,
    DEFAULT_DISCOVERY_ATTEMPTS,
    DEFAULT_DISCOVERY_PORT,
    DEFAULT_DISCOVERY_RETRY_DELAY,
    DEFAULT_DISCOVERY_TIMEOUT,
    DEFAULT_MULTICAST_GROUP,
    DEFAULT_MULTICAST_TTL,
    DEFAULT_TCP_CONNECT_TIMEOUT,
    DEFAULT_TCP_PORT,
    METHOD_CONV2D,
    METHOD_FREE_CONTENT,
    METHOD_GEMV,
)
from superweb_client.discovery import discover_main_node  # noqa: E402
from superweb_client.session import RequestResult, SuperWebClientSession, connect_session, resolve_main_node_endpoint  # noqa: E402
from superweb_client.vector import generate_default_request_vector_values, normalize_request_size  # noqa: E402

LOGGER = logging.getLogger("superweb-client.ios.bridge")


def _safe_int(raw: Any, default: int) -> int:
    if raw in (None, ""):
        return default
    return int(raw)


def _safe_float(raw: Any, default: float) -> float:
    if raw in (None, ""):
        return default
    return float(raw)


def _safe_text(raw: Any) -> str:
    if raw is None:
        return ""
    return str(raw).strip()


def _request_id(prefix: str) -> str:
    return f"{prefix}-{uuid.uuid4().hex[:10]}"


def _decode_output_text(result: RequestResult) -> str:
    raw = result.output_bytes or result.response.output_vector
    if not raw:
        return ""
    try:
        text = raw.decode("utf-8")
    except UnicodeDecodeError:
        return ""
    if len(text) > 480:
        return text[:480] + "..."
    return text


class BridgeState:
    def __init__(self) -> None:
        self._lock = threading.RLock()
        self._session: SuperWebClientSession | None = None
        self._connection: dict[str, Any] | None = None
        self._client_name = DEFAULT_CLIENT_NAME

    def _session_closed_reason(self) -> str:
        if self._session is None:
            return ""
        closed_reason = getattr(self._session, "_closed_reason", None)
        if closed_reason:
            return str(closed_reason)
        if getattr(self._session, "_system_dead", False):
            return "main node info polling marked the system as dead"
        return ""

    def _session_is_active(self) -> bool:
        if self._session is None:
            return False
        return not bool(self._session_closed_reason())

    def _snapshot_connection(self) -> dict[str, Any] | None:
        if self._connection is None:
            return None
        return dict(self._connection)

    def close(self) -> None:
        with self._lock:
            if self._session is not None:
                self._session.close()
            self._session = None
            self._connection = None

    def health(self) -> dict[str, Any]:
        with self._lock:
            closed_reason = self._session_closed_reason()
            connected = self._session_is_active()
            if not connected and self._session is not None:
                try:
                    self._session.close()
                except Exception:  # noqa: BLE001
                    LOGGER.debug("Best-effort close of inactive session failed.", exc_info=True)
                self._session = None
            return {
                "status": "ok",
                "connected": connected,
                "bridge_version": "0.1.0",
                "connection": self._snapshot_connection() if connected else None,
                "closed_reason": closed_reason,
            }

    def methods(self) -> list[dict[str, str]]:
        return [
            {
                "method": METHOD_GEMV,
                "title": "gemv",
                "subtitle": "Fixed vector request backed by the current Python session runtime.",
            },
            {
                "method": METHOD_CONV2D,
                "title": "conv2d",
                "subtitle": "Structured workload request that may download a result artifact.",
            },
            {
                "method": METHOD_FREE_CONTENT,
                "title": "free_content / custom",
                "subtitle": "UTF-8 content sender that can override the method name.",
            },
        ]

    def discover(self, payload: dict[str, Any]) -> dict[str, Any]:
        client_name = _safe_text(payload.get("client_name")) or self._client_name
        result = discover_main_node(
            client_name,
            multicast_group=_safe_text(payload.get("multicast_group")) or DEFAULT_MULTICAST_GROUP,
            udp_port=_safe_int(payload.get("udp_port"), DEFAULT_DISCOVERY_PORT),
            discovery_timeout=_safe_float(payload.get("discovery_timeout"), DEFAULT_DISCOVERY_TIMEOUT),
            discovery_attempts=_safe_int(payload.get("discovery_attempts"), DEFAULT_DISCOVERY_ATTEMPTS),
            discovery_retry_delay=_safe_float(payload.get("retry_delay"), DEFAULT_DISCOVERY_RETRY_DELAY),
            buffer_size=_safe_int(payload.get("buffer_size"), DEFAULT_BUFFER_SIZE),
            multicast_ttl=_safe_int(payload.get("multicast_ttl"), DEFAULT_MULTICAST_TTL),
        )
        results: list[dict[str, Any]] = []
        if result.success and result.peer_address:
            results.append(
                {
                    "host": result.peer_address,
                    "port": result.peer_port or DEFAULT_TCP_PORT,
                    "source": result.source,
                    "message": result.message,
                }
            )
        return {
            "results": results,
            "message": result.message,
        }

    def connect(self, payload: dict[str, Any]) -> dict[str, Any]:
        with self._lock:
            client_name = _safe_text(payload.get("client_name")) or DEFAULT_CLIENT_NAME
            host_override = _safe_text(payload.get("host_override")) or None
            port_override = _safe_int(payload.get("port_override"), 52020) if payload.get("port_override") not in (None, "") else None
            timeout = _safe_float(payload.get("timeout"), DEFAULT_TCP_CONNECT_TIMEOUT)

            host, port, source = resolve_main_node_endpoint(
                host=host_override,
                port=port_override,
                client_name=client_name,
                multicast_group=_safe_text(payload.get("multicast_group")) or DEFAULT_MULTICAST_GROUP,
                udp_port=_safe_int(payload.get("udp_port"), DEFAULT_DISCOVERY_PORT),
                discovery_timeout=_safe_float(payload.get("discovery_timeout"), DEFAULT_DISCOVERY_TIMEOUT),
                discovery_attempts=_safe_int(payload.get("discovery_attempts"), DEFAULT_DISCOVERY_ATTEMPTS),
                discovery_retry_delay=_safe_float(payload.get("retry_delay"), DEFAULT_DISCOVERY_RETRY_DELAY),
                buffer_size=_safe_int(payload.get("buffer_size"), DEFAULT_BUFFER_SIZE),
                multicast_ttl=_safe_int(payload.get("multicast_ttl"), DEFAULT_MULTICAST_TTL),
            )

            session = connect_session(host, port, timeout=timeout)
            join_response = session.join(client_name)

            if self._session is not None:
                self._session.close()

            self._session = session
            self._client_name = client_name
            self._connection = {
                "host": host,
                "port": port,
                "source": source,
                "client_id": join_response.client_id or "",
                "worker_count": int(join_response.worker_count or 0),
                "client_count": int(join_response.client_count or 0),
                "status_code": int(join_response.status_code or 0),
            }
            return dict(self._connection)

    def disconnect(self) -> dict[str, bool]:
        self.close()
        return {"disconnected": True}

    def _require_session(self) -> SuperWebClientSession:
        if self._session is None:
            raise RuntimeError("No active cluster session. Connect first.")
        closed_reason = self._session_closed_reason()
        if closed_reason:
            self.close()
            raise RuntimeError(f"Cluster session is no longer active: {closed_reason}")
        return self._session

    def request_gemv(self, payload: dict[str, Any]) -> dict[str, Any]:
        with self._lock:
            session = self._require_session()
            client_name = _safe_text(payload.get("client_name")) or self._client_name
            size = normalize_request_size(_safe_text(payload.get("size")) or "large", default="large")
            vector_seed = int(_safe_text(payload.get("vector_seed")) or "0x0FEDCBA987654321", 0)
            result = session.request_gemv(
                client_name=client_name,
                request_id=_request_id("gemv"),
                vector_values=generate_default_request_vector_values(seed=vector_seed, size=size),
                size=size,
                iteration_count=_safe_int(payload.get("iteration_count"), 1),
                object_id=_safe_text(payload.get("object_id")),
                stream_id=_safe_text(payload.get("stream_id")),
            )
            return self._serialize_result(result)

    def request_conv2d(self, payload: dict[str, Any]) -> dict[str, Any]:
        with self._lock:
            session = self._require_session()
            client_name = _safe_text(payload.get("client_name")) or self._client_name
            size = normalize_request_size(_safe_text(payload.get("size")) or "large", default="large")
            result = session.request_conv2d(
                client_name=client_name,
                request_id=_request_id("conv2d"),
                size=size,
                object_id=_safe_text(payload.get("object_id")) or None,
                local_download_name=_safe_text(payload.get("local_download_name")) or None,
                iteration_count=_safe_int(payload.get("iteration_count"), 1),
                stream_id=_safe_text(payload.get("stream_id")),
            )
            return self._serialize_result(result)

    def request_free_content(self, payload: dict[str, Any]) -> dict[str, Any]:
        with self._lock:
            session = self._require_session()
            client_name = _safe_text(payload.get("client_name")) or self._client_name
            content = _safe_text(payload.get("content"))
            if not content:
                raise ValueError("content must not be empty")
            result = session.request_free_content(
                client_name=client_name,
                request_id=_request_id("text"),
                content=content,
                iteration_count=_safe_int(payload.get("iteration_count"), 1),
                object_id=_safe_text(payload.get("object_id")),
                stream_id=_safe_text(payload.get("stream_id")),
                method=_safe_text(payload.get("method")) or METHOD_FREE_CONTENT,
            )
            return self._serialize_result(result)

    def _serialize_result(self, result: RequestResult) -> dict[str, Any]:
        response = result.response
        artifact = None
        if response.result_artifact is not None:
            artifact = {
                "artifact_id": response.result_artifact.artifact_id,
                "content_type": response.result_artifact.content_type,
                "size_bytes": int(response.result_artifact.size_bytes),
                "checksum": response.result_artifact.checksum,
                "transfer_host": response.result_artifact.transfer_host,
                "transfer_port": int(response.result_artifact.transfer_port),
            }

        return {
            "accepted_task_id": result.accepted_task_id,
            "request_accept_latency_ms": int(result.request_accept_latency_ms),
            "client_elapsed_ms": int(result.client_elapsed_ms),
            "transmission_overhead_ms": int(result.transmission_overhead_ms),
            "output_preview": [float(value) for value in result.output_values[:8]],
            "output_text": _decode_output_text(result),
            "output_byte_count": len(result.output_bytes or b""),
            "saved_output_path": str(result.saved_output_path) if result.saved_output_path is not None else "",
            "artifact_path": str(result.artifact_path) if result.artifact_path is not None else "",
            "artifact_downloaded": bool(result.artifact_downloaded),
            "artifact": artifact,
            "response": {
                "request_id": response.request_id or "",
                "task_id": response.task_id or "",
                "method": response.method or "",
                "size": response.size or "",
                "object_id": response.object_id or "",
                "stream_id": response.stream_id or "",
                "status_code": int(response.status_code or 0),
                "error_message": response.error_message or "",
                "worker_count": int(response.worker_count or 0),
                "client_count": int(response.client_count or 0),
                "client_id": response.client_id or "",
                "iteration_count": int(response.iteration_count or 0),
                "elapsed_ms": int(response.elapsed_ms or 0),
            },
        }


STATE = BridgeState()


class LocalThreadingHTTPServer(ThreadingHTTPServer):
    allow_reuse_address = True

    def server_bind(self) -> None:
        socketserver.TCPServer.server_bind(self)
        host, port = self.server_address[:2]
        self.server_name = str(host)
        self.server_port = int(port)


class BridgeHandler(BaseHTTPRequestHandler):
    server_version = "SuperWebClientIOSBridge/0.1"

    def log_message(self, format: str, *args: Any) -> None:  # noqa: A003
        LOGGER.info("%s - %s", self.address_string(), format % args)

    def do_GET(self) -> None:  # noqa: N802
        try:
            if self.path == "/api/health":
                self._write_json(HTTPStatus.OK, {"ok": True, "data": STATE.health()})
                return
            if self.path == "/api/methods":
                self._write_json(HTTPStatus.OK, {"ok": True, "data": STATE.methods()})
                return
            self._write_json(HTTPStatus.NOT_FOUND, {"ok": False, "error": f"Unknown path: {self.path}"})
        except Exception as exc:  # noqa: BLE001
            LOGGER.exception("GET %s failed", self.path)
            self._write_json(HTTPStatus.INTERNAL_SERVER_ERROR, {"ok": False, "error": str(exc)})

    def do_POST(self) -> None:  # noqa: N802
        try:
            payload = self._read_json_body()

            if self.path == "/api/discover":
                data = STATE.discover(payload)
            elif self.path == "/api/connect":
                data = STATE.connect(payload)
            elif self.path == "/api/disconnect":
                data = STATE.disconnect()
            elif self.path == "/api/request/gemv":
                data = STATE.request_gemv(payload)
            elif self.path == "/api/request/conv2d":
                data = STATE.request_conv2d(payload)
            elif self.path == "/api/request/free-content":
                data = STATE.request_free_content(payload)
            else:
                self._write_json(HTTPStatus.NOT_FOUND, {"ok": False, "error": f"Unknown path: {self.path}"})
                return

            self._write_json(HTTPStatus.OK, {"ok": True, "data": data})
        except (ValueError, RuntimeError) as exc:
            self._write_json(HTTPStatus.BAD_REQUEST, {"ok": False, "error": str(exc)})
        except Exception as exc:  # noqa: BLE001
            LOGGER.exception("POST %s failed", self.path)
            self._write_json(HTTPStatus.INTERNAL_SERVER_ERROR, {"ok": False, "error": str(exc)})

    def _read_json_body(self) -> dict[str, Any]:
        content_length = int(self.headers.get("Content-Length", "0"))
        if content_length <= 0:
            return {}
        raw = self.rfile.read(content_length)
        if not raw:
            return {}
        payload = json.loads(raw.decode("utf-8"))
        if not isinstance(payload, dict):
            raise ValueError("JSON body must be an object")
        return payload

    def _write_json(self, status: HTTPStatus, payload: dict[str, Any]) -> None:
        encoded = json.dumps(payload).encode("utf-8")
        self.send_response(status)
        self.send_header("Content-Type", "application/json; charset=utf-8")
        self.send_header("Content-Length", str(len(encoded)))
        self.end_headers()
        self.wfile.write(encoded)


def build_parser() -> argparse.ArgumentParser:
    parser = argparse.ArgumentParser(description="Run the superweb-client iOS bridge.")
    parser.add_argument("--host", default="127.0.0.1", help="Host to bind the local HTTP bridge.")
    parser.add_argument("--port", type=int, default=8765, help="Port to bind the local HTTP bridge.")
    parser.add_argument("--verbose", action="store_true", help="Enable debug logging.")
    return parser


def main(argv: list[str] | None = None) -> int:
    args = build_parser().parse_args(argv)
    logging.basicConfig(
        level=logging.DEBUG if args.verbose else logging.INFO,
        format="%(levelname)s %(message)s",
    )

    server = LocalThreadingHTTPServer((args.host, args.port), BridgeHandler)
    LOGGER.info("iOS bridge listening on http://%s:%s", args.host, args.port)

    try:
        server.serve_forever()
    except KeyboardInterrupt:
        LOGGER.info("Stopping bridge after keyboard interrupt.")
    finally:
        STATE.close()
        server.server_close()
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
