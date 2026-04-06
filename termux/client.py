"""Minimal interactive Home Cluster client for Termux or any Python terminal."""

from __future__ import annotations

import argparse
import socket
from itertools import count

from runtime_protocol import MessageKind, build_client_join, build_client_request, recv_message, send_message

DEFAULT_HOST = "127.0.0.1"
DEFAULT_PORT = 52020
DEFAULT_CLIENT_NAME = "termux home client"
QUIT_WORDS = {"/quit", "/exit", "quit", "exit"}


def build_parser() -> argparse.ArgumentParser:
    parser = argparse.ArgumentParser(description="Minimal Home Cluster client.")
    parser.add_argument("host", nargs="?", default=DEFAULT_HOST, help="Home scheduler host or IP.")
    parser.add_argument("--port", type=int, default=DEFAULT_PORT, help="Home scheduler TCP port.")
    parser.add_argument("--client-name", default=DEFAULT_CLIENT_NAME, help="Client name sent to the scheduler.")
    parser.add_argument("--command", default="text", help="CLIENT_REQUEST command label to use for typed lines.")
    parser.add_argument("--timeout", type=float, default=5.0, help="Socket timeout in seconds.")
    return parser


def expect_client_response(sock: socket.socket):
    message = recv_message(sock)
    if message is None:
        raise ConnectionError("scheduler closed the TCP session")
    if message.kind != MessageKind.CLIENT_RESPONSE or message.client_response is None:
        raise ValueError(f"expected CLIENT_RESPONSE, got {message.kind.name}")
    return message.client_response


def main() -> int:
    args = build_parser().parse_args()

    sock = socket.create_connection((args.host, args.port), timeout=args.timeout)
    sock.settimeout(args.timeout)
    request_ids = count(1)

    try:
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
    finally:
        sock.close()


if __name__ == "__main__":
    raise SystemExit(main())