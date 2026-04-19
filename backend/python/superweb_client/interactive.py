"""Shared interactive terminal client used by Windows and Termux launchers."""

from __future__ import annotations

import argparse
import itertools

from .constants import (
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
    METHOD_GEMV,
    METHOD_FREE_CONTENT,
    METHOD_CONV2D,
    WORKLOAD_SIZE_LARGE,
)
from .session import RequestResult, SuperWebClientSession, connect_session, resolve_main_node_endpoint
from .dataset.gemv import (
    DEFAULT_VECTOR_SEED,
    generate_default_request_vector_values,
    normalize_request_size,
    vector_length_for_size,
)
from .wire.discovery import normalize_manual_address

_LOCAL_REQUEST_COUNTER = itertools.count(1)


def build_terminal_parser(description: str) -> argparse.ArgumentParser:
    """Build one CLI parser for the interactive terminal clients."""

    parser = argparse.ArgumentParser(description=description)
    parser.add_argument("host", nargs="?", help="Optional main-node host or IP override.")
    parser.add_argument("--port", type=int, help="Optional main-node TCP port override.")
    parser.add_argument("--client-name", default=DEFAULT_CLIENT_NAME, help="Client name sent to the main node.")
    parser.add_argument("--timeout", type=float, default=DEFAULT_TCP_CONNECT_TIMEOUT, help="Socket timeout in seconds. Defaults to 30.")
    parser.add_argument("--preview-count", type=int, default=8, help="How many response floats to preview.")
    parser.add_argument(
        "--vector-seed",
        type=lambda raw: int(raw, 0),
        default=DEFAULT_VECTOR_SEED,
        help="Seed used for the default deterministic 32K request vector.",
    )
    parser.add_argument(
        "--iteration-count",
        type=int,
        default=1,
        help="How many times the cluster should execute the same request math before responding.",
    )
    parser.add_argument(
        "--object-id",
        default="",
        help="Optional default object id for structured requests. The conv2d terminal flow asks separately for a local download name.",
    )
    parser.add_argument("--stream-id", default="", help="Optional default stream id for structured requests.")
    parser.add_argument("--multicast-group", default=DEFAULT_MULTICAST_GROUP, help="mDNS multicast group.")
    parser.add_argument("--udp-port", type=int, default=DEFAULT_DISCOVERY_PORT, help="mDNS UDP port.")
    parser.add_argument("--discovery-timeout", type=float, default=DEFAULT_DISCOVERY_TIMEOUT, help="Seconds to wait for one discovery reply.")
    parser.add_argument("--discover-attempts", type=int, default=DEFAULT_DISCOVERY_ATTEMPTS, help="How many discovery attempts to make.")
    parser.add_argument("--retry-delay", type=float, default=DEFAULT_DISCOVERY_RETRY_DELAY, help="Seconds to wait between discovery attempts.")
    parser.add_argument("--buffer-size", type=int, default=DEFAULT_BUFFER_SIZE, help="UDP receive buffer size.")
    parser.add_argument("--multicast-ttl", type=int, default=DEFAULT_MULTICAST_TTL, help="mDNS sender TTL.")
    return parser


def _request_id_from_clock(prefix: str = "client") -> str:
    normalized_prefix = (prefix.strip().lower() or "req").split("-", 1)[0][:4] or "req"
    return f"{normalized_prefix}-{next(_LOCAL_REQUEST_COUNTER):x}"


def _auto_conv2d_download_name(size: str) -> str:
    normalized_size = normalize_request_size(size, default=WORKLOAD_SIZE_LARGE)
    return f"{_request_id_from_clock('conv2d')}-{normalized_size}"


def _prompt_size(prompt: str, *, default: str = WORKLOAD_SIZE_LARGE) -> str:
    raw = input(prompt).strip()
    normalized = normalize_request_size(raw, default=default)
    if normalized not in {"small", "mid", "large"}:
        raise ValueError("size must be small, mid, or large")
    return normalized


def _preview(values: list[float], count: int) -> str:
    preview_count = max(0, min(count, len(values)))
    return "[" + ", ".join(f"{value:.6f}" for value in values[:preview_count]) + "]"


def _decode_text_preview(raw: bytes, limit: int = 240) -> str | None:
    if not raw:
        return None
    try:
        text = raw.decode("utf-8")
    except UnicodeDecodeError:
        return None
    if len(text) > limit:
        return text[:limit] + "..."
    return text


def _print_response(result: RequestResult, preview_count: int) -> None:
    response = result.response
    print(
        f"CLIENT_RESPONSE task_id={response.task_id or response.request_id or '<empty>'} "
        f"method={response.method or '<empty>'} "
        f"size={response.size or '<empty>'} "
        f"status_code={response.status_code} client_id={response.client_id or '<empty>'} "
        f"iteration_count={response.iteration_count} worker_count={response.worker_count} "
        f"client_count={response.client_count} elapsed_ms={response.elapsed_ms}",
        flush=True,
    )
    print(
        f"client_elapsed_ms={result.client_elapsed_ms} "
        f"request_accept_latency_ms={result.request_accept_latency_ms} "
        f"transmission_overhead_ms={result.transmission_overhead_ms}",
        flush=True,
    )
    if response.error_message:
        print(f"error_message={response.error_message}", flush=True)
    if response.result_artifact is not None:
        print(
            f"cluster_artifact_id={response.result_artifact.artifact_id} "
            f"artifact_bytes={response.result_artifact.size_bytes}",
            flush=True,
        )
    if result.saved_output_path is not None:
        print(f"downloaded_to={result.saved_output_path}", flush=True)
    if result.artifact_downloaded:
        return
    if result.output_values:
        print(f"output_preview={_preview(result.output_values, preview_count)}", flush=True)
        return

    raw_output = result.output_bytes or response.output_vector
    text_preview = _decode_text_preview(raw_output)
    if text_preview:
        print(f"output_text={text_preview}", flush=True)
    elif raw_output:
        print(f"output_bytes={len(raw_output)}", flush=True)


def _send_conv2d_request(session: SuperWebClientSession, args: argparse.Namespace) -> None:
    size = _prompt_size("size [small/mid/large, default large]: ")
    download_name = _prompt_optional(
        "download name [used as your local download name; press Enter for an auto-assigned name]: "
    )
    resolved_download_name = download_name or _auto_conv2d_download_name(size)
    print(
        f"sending {METHOD_CONV2D} "
        f"size={size} download_name={resolved_download_name} "
        f"iteration_count={args.iteration_count}",
        flush=True,
    )
    result = session.request_conv2d(
        client_name=args.client_name,
        request_id=_request_id_from_clock(f"conv2d-{size}"),
        size=size,
        local_download_name=resolved_download_name,
        iteration_count=args.iteration_count,
        stream_id=args.stream_id,
        on_task_accepted=lambda task_id: print(
            f"CLIENT_REQUEST_OK task_id={task_id} method={METHOD_CONV2D} size={size} download_name={resolved_download_name}",
            flush=True,
        ),
    )
    _print_response(result, args.preview_count)


def _prompt_optional(prompt: str) -> str:
    return input(prompt).strip()


def _resolve_endpoint_with_fallback(args: argparse.Namespace) -> tuple[str, int, str]:
    try:
        return resolve_main_node_endpoint(
            host=args.host,
            port=args.port,
            client_name=args.client_name,
            multicast_group=args.multicast_group,
            udp_port=args.udp_port,
            discovery_timeout=args.discovery_timeout,
            discovery_attempts=args.discover_attempts,
            discovery_retry_delay=args.retry_delay,
            buffer_size=args.buffer_size,
            multicast_ttl=args.multicast_ttl,
        )
    except RuntimeError as exc:
        print(f"main-node discovery failed: {exc}", flush=True)
        manual = input("Enter host[:port] for manual connect, or press Enter to quit: ").strip()
        if not manual:
            raise
        host, port = normalize_manual_address(manual, args.port or DEFAULT_TCP_PORT)
        return host, port, "manual"


def _connect_and_join(args: argparse.Namespace) -> SuperWebClientSession:
    host, port, source = _resolve_endpoint_with_fallback(args)
    print(f"connecting to {host}:{port} via {source}", flush=True)
    session = connect_session(host, port, timeout=args.timeout)
    join_response = session.join(args.client_name)
    print(
        f"CLIENT_JOIN status_code={join_response.status_code} "
        f"client_id={join_response.client_id or '<empty>'} "
        f"worker_count={join_response.worker_count} client_count={join_response.client_count}",
        flush=True,
    )
    return session


def _send_gemv_request(session: SuperWebClientSession, args: argparse.Namespace) -> None:
    size = _prompt_size("size [small/mid/large, default large]: ")
    vector_values = generate_default_request_vector_values(seed=args.vector_seed, size=size)
    vector_length = vector_length_for_size(size)
    print(
        f"sending {METHOD_GEMV} "
        f"size={size} vector_length={vector_length} seed=0x{args.vector_seed:016X} "
        f"iteration_count={args.iteration_count}",
        flush=True,
    )
    result = session.request_gemv(
        client_name=args.client_name,
        request_id=_request_id_from_clock("fixed"),
        vector_values=vector_values,
        size=size,
        iteration_count=args.iteration_count,
        object_id=args.object_id,
        stream_id=args.stream_id,
        on_task_accepted=lambda task_id: print(
            f"CLIENT_REQUEST_OK task_id={task_id} method={METHOD_GEMV} size={size} object_id={args.object_id or '<empty>'}",
            flush=True,
        ),
    )
    _print_response(result, args.preview_count)


def _send_free_content(session: SuperWebClientSession, args: argparse.Namespace) -> None:
    method = METHOD_FREE_CONTENT
    content = input("free content [press Enter to cancel]: ")
    if not content:
        print("nothing sent", flush=True)
        return
    print(f"sending {method} with {len(content.encode('utf-8'))} UTF-8 bytes", flush=True)
    result = session.request_free_content(
        client_name=args.client_name,
        request_id=_request_id_from_clock("text"),
        content=content,
        iteration_count=args.iteration_count,
        object_id=args.object_id,
        stream_id=args.stream_id,
        method=method,
        on_task_accepted=lambda task_id: print(
            f"CLIENT_REQUEST_OK task_id={task_id} method={method} object_id={args.object_id or '<empty>'}",
            flush=True,
        ),
    )
    _print_response(result, args.preview_count)


def run_interactive_client(argv: list[str] | None, *, description: str) -> int:
    """Run the interactive terminal client loop."""

    args = build_terminal_parser(description).parse_args(argv)
    session: SuperWebClientSession | None = None
    try:
        session = _connect_and_join(args)
        while True:
            print("", flush=True)
            print("superweb-client menu", flush=True)
            print(f"1. Generate and send {METHOD_GEMV}", flush=True)
            print(f"2. Send {METHOD_CONV2D}", flush=True)
            print("3. Send free content", flush=True)
            print("4. Exit", flush=True)
            choice = input("> ").strip()

            if choice == "1":
                _send_gemv_request(session, args)
            elif choice == "2":
                _send_conv2d_request(session, args)
            elif choice == "3":
                _send_free_content(session, args)
            elif choice == "4":
                print("bye", flush=True)
                return 0
            else:
                print("please choose 1, 2, 3, or 4", flush=True)
    except KeyboardInterrupt:
        print("\ninterrupted", flush=True)
        return 130
    except (OSError, RuntimeError, ValueError, ConnectionError) as exc:
        print(f"client session failed: {exc}", flush=True)
        return 1
    finally:
        if session is not None:
            session.close()
