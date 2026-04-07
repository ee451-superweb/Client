"""Minimal interactive Home Cluster client for Termux or any Python terminal."""

from __future__ import annotations

import argparse
import socket
from itertools import count

from constants import (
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
)
from discovery import discover_scheduler
from runtime_protocol import MessageKind, build_client_join, build_client_request, recv_message, send_message

QUIT_WORDS = {"/quit", "/exit", "quit", "exit"}


def build_parser() -> argparse.ArgumentParser:
    parser = argparse.ArgumentParser(description="Minimal Home Cluster client.")
    parser.add_argument("host", nargs="?", help="Optional home scheduler host or IP override.")
    parser.add_argument(
        "--port",
        type=int,
        help="Optional home scheduler TCP port override. Defaults to the discovered port or 52020.",
    )
    parser.add_argument("--client-name", default=DEFAULT_CLIENT_NAME, help="Client name sent to the scheduler.")
    parser.add_argument("--command", default="text", help="CLIENT_REQUEST command label to use for typed lines.")
    parser.add_argument("--timeout", type=float, default=DEFAULT_TCP_CONNECT_TIMEOUT, help="Socket timeout in seconds.")
    parser.add_argument("--multicast-group", default=DEFAULT_MULTICAST_GROUP, help="mDNS multicast group.")
    parser.add_argument("--udp-port", type=int, default=DEFAULT_DISCOVERY_PORT, help="mDNS UDP port.")
    parser.add_argument(
        "--discovery-timeout",
        type=float,
        default=DEFAULT_DISCOVERY_TIMEOUT,
        help="Seconds to wait for one mDNS discovery reply.",
    )
    parser.add_argument(
        "--discover-attempts",
        type=int,
        default=DEFAULT_DISCOVERY_ATTEMPTS,
        help="How many mDNS discovery attempts to make before failing.",
    )
    parser.add_argument(
        "--retry-delay",
        type=float,
        default=DEFAULT_DISCOVERY_RETRY_DELAY,
        help="Seconds to wait between mDNS discovery attempts.",
    )
    parser.add_argument("--buffer-size", type=int, default=DEFAULT_BUFFER_SIZE, help="UDP receive buffer size.")
    parser.add_argument("--multicast-ttl", type=int, default=DEFAULT_MULTICAST_TTL, help="mDNS sender TTL.")
    return parser


def expect_client_response(sock: socket.socket):
    message = recv_message(sock)
    if message is None:
        raise ConnectionError("scheduler closed the TCP session")
    if message.kind != MessageKind.CLIENT_RESPONSE or message.client_response is None:
        raise ValueError(f"expected CLIENT_RESPONSE, got {message.kind.name}")
    return message.client_response


def resolve_scheduler_endpoint(args: argparse.Namespace) -> tuple[str, int, str]:
    if args.host:
        port = args.port if args.port is not None else DEFAULT_TCP_PORT
        return args.host, port, "explicit"

    result = discover_scheduler(
        args.client_name,
        multicast_group=args.multicast_group,
        udp_port=args.udp_port,
        discovery_timeout=args.discovery_timeout,
        discovery_attempts=args.discover_attempts,
        discovery_retry_delay=args.retry_delay,
        buffer_size=args.buffer_size,
        multicast_ttl=args.multicast_ttl,
    )
    if not result.success or not result.peer_address:
        raise RuntimeError(result.message or "Home scheduler discovery failed.")

    port = args.port if args.port is not None else result.peer_port or DEFAULT_TCP_PORT
    return result.peer_address, port, result.source


def main() -> int:
    args = build_parser().parse_args()

    try:
        host, port, source = resolve_scheduler_endpoint(args)
    except RuntimeError as exc:
        print(f"unable to resolve home scheduler: {exc}", flush=True)
        return 1

    print(f"connecting to home scheduler {host}:{port} via {source}", flush=True)

    sock = None
    request_ids = count(1)
    try:
        sock = socket.create_connection((host, port), timeout=args.timeout)
        sock.settimeout(args.timeout)

        send_message(sock, build_client_join(args.client_name))
        join_response = expect_client_response(sock)
        print(
            f"connected request_id={join_response.request_id} ok={join_response.ok} "
            f"message={join_response.message!r}",
            flush=True,
        )
        print("type text and press Enter to send it to the home scheduler; type /quit to exit", flush=True)

        while True:
            try:
                line = input("home-cluster> ")
            except EOFError:
                print("input closed", flush=True)
                return 0

            if line.strip() in QUIT_WORDS:
                print("closing client session", flush=True)
                return 0
            if not line:
                continue

            request_id = f"cli-{next(request_ids)}"
            send_message(sock, build_client_request(args.client_name, request_id, args.command, line))
            response = expect_client_response(sock)
            print(
                f"CLIENT_RESPONSE request_id={response.request_id} ok={response.ok} "
                f"message={response.message!r} payload={response.payload!r}",
                flush=True,
            )
    except (OSError, ValueError, ConnectionError) as exc:
        print(f"client session failed: {exc}", flush=True)
        return 1
    finally:
        if sock is not None:
            sock.close()


if __name__ == "__main__":
    raise SystemExit(main())
