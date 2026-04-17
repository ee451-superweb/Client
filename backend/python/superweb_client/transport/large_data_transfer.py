"""Client-side fetch helpers for the artifact TCP data plane."""

from __future__ import annotations

import hashlib
import os
import socket
from pathlib import Path

from superweb_client.wire.control_plane_message import ArtifactDescriptor
from superweb_client.wire.data_plane_message import (
    CHUNK_HEADER,
    END_HEADER,
    ERROR_HEADER,
    INIT_HEADER,
    REQUEST_HEADER,
    decode_chunk,
    decode_end,
    decode_error,
    decode_init,
    encode_request,
)


def _recv_exactly(sock: socket.socket, size: int) -> bytes:
    chunks: list[bytes] = []
    remaining = size
    while remaining:
        chunk = sock.recv(remaining)
        if not chunk:
            raise ConnectionError("peer closed data-plane socket mid-frame")
        chunks.append(chunk)
        remaining -= len(chunk)
    return b"".join(chunks)


def _read_init_payload(sock: socket.socket, init_header: bytes) -> tuple[int, int, str, str]:
    _, _, _, size_bytes, chunk_size, checksum_len, content_type_len = INIT_HEADER.unpack(init_header)
    payload = _recv_exactly(sock, checksum_len + content_type_len)
    _, _, checksum, content_type = decode_init(init_header, payload)
    return size_bytes, chunk_size, checksum, content_type


def fetch_artifact_to_file(
    descriptor: ArtifactDescriptor,
    destination_path: Path,
    *,
    timeout: float,
) -> Path:
    """Download one artifact and verify its size and checksum."""

    destination_path.parent.mkdir(parents=True, exist_ok=True)
    tmp_path = destination_path.with_suffix(destination_path.suffix + ".tmp")
    digest = hashlib.sha256()
    bytes_written = 0
    server_checksum = descriptor.checksum

    with socket.create_connection((descriptor.transfer_host, descriptor.transfer_port), timeout=timeout) as sock:
        sock.settimeout(timeout)
        sock.sendall(encode_request(descriptor.artifact_id))

        header = _recv_exactly(sock, 6)
        message_type = header[5]
        if message_type == 2:
            rest = _recv_exactly(sock, INIT_HEADER.size - 6)
            init_header = header + rest
            _size_bytes, _chunk_size, server_checksum, _content_type = _read_init_payload(sock, init_header)
        elif message_type == 5:
            rest = _recv_exactly(sock, ERROR_HEADER.size - 6)
            error_header = header + rest
            _, _, _, length = ERROR_HEADER.unpack(error_header)
            raise RuntimeError(decode_error(error_header, _recv_exactly(sock, length)))
        else:
            raise ValueError("unexpected first data-plane message type")

        with tmp_path.open("wb") as handle:
            while True:
                header = _recv_exactly(sock, 6)
                message_type = header[5]
                if message_type == 3:
                    rest = _recv_exactly(sock, CHUNK_HEADER.size - 6)
                    chunk_header = header + rest
                    _, _, _, _offset, length = CHUNK_HEADER.unpack(chunk_header)
                    _offset, payload = decode_chunk(chunk_header, _recv_exactly(sock, length))
                    handle.write(payload)
                    digest.update(payload)
                    bytes_written += len(payload)
                elif message_type == 4:
                    rest = _recv_exactly(sock, END_HEADER.size - 6)
                    end_header = header + rest
                    total_size = decode_end(end_header)
                    if total_size != bytes_written:
                        raise ValueError("artifact end size mismatch")
                    break
                elif message_type == 5:
                    rest = _recv_exactly(sock, ERROR_HEADER.size - 6)
                    error_header = header + rest
                    _, _, _, length = ERROR_HEADER.unpack(error_header)
                    raise RuntimeError(decode_error(error_header, _recv_exactly(sock, length)))
                else:
                    raise ValueError("unexpected data-plane message type")

    checksum = digest.hexdigest()
    if checksum != server_checksum:
        raise ValueError("artifact checksum mismatch")
    if bytes_written != descriptor.size_bytes:
        raise ValueError("artifact size mismatch")
    os.replace(tmp_path, destination_path)
    return destination_path
