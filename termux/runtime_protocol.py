"""Standalone runtime protocol helpers for the Home Cluster client."""

from __future__ import annotations

import enum
import socket
import struct
from dataclasses import dataclass

from constants import DEFAULT_MAX_PROTOBUF_MESSAGE_SIZE, HOME_CLIENT_NAME

FRAME_HEADER = struct.Struct("!I")
WIRE_VARINT = 0
WIRE_LENGTH_DELIMITED = 2
MAX_MESSAGE_SIZE = DEFAULT_MAX_PROTOBUF_MESSAGE_SIZE


class MessageKind(enum.IntEnum):
    """Runtime message kinds used by the minimal client."""

    UNSPECIFIED = 0
    REGISTER_WORKER = 1
    REGISTER_OK = 2
    HEARTBEAT = 3
    HEARTBEAT_OK = 4
    CLIENT_JOIN = 5
    CLIENT_REQUEST = 6
    CLIENT_RESPONSE = 7


@dataclass(slots=True)
class ClientJoin:
    client_name: str


@dataclass(slots=True)
class ClientRequest:
    client_name: str
    request_id: str
    command: str
    payload: str


@dataclass(slots=True)
class ClientResponse:
    request_id: str
    ok: bool
    message: str
    payload: str
    worker_count: int
    client_count: int


@dataclass(slots=True)
class RuntimeEnvelope:
    kind: MessageKind
    client_join: ClientJoin | None = None
    client_request: ClientRequest | None = None
    client_response: ClientResponse | None = None


def _encode_varint(value: int) -> bytes:
    if value < 0:
        raise ValueError("protobuf varints must be non-negative")

    encoded = bytearray()
    current = value
    while True:
        byte = current & 0x7F
        current >>= 7
        if current:
            encoded.append(byte | 0x80)
        else:
            encoded.append(byte)
            return bytes(encoded)


def _decode_varint(data: bytes, offset: int) -> tuple[int, int]:
    value = 0
    shift = 0

    while True:
        if offset >= len(data):
            raise ValueError("truncated protobuf varint")
        byte = data[offset]
        offset += 1
        value |= (byte & 0x7F) << shift
        if not byte & 0x80:
            return value, offset
        shift += 7
        if shift > 63:
            raise ValueError("protobuf varint is too large")


def _encode_key(field_number: int, wire_type: int) -> bytes:
    return _encode_varint((field_number << 3) | wire_type)


def _encode_uint_field(field_number: int, value: int) -> bytes:
    return _encode_key(field_number, WIRE_VARINT) + _encode_varint(value)


def _encode_bool_field(field_number: int, value: bool) -> bytes:
    return _encode_uint_field(field_number, 1 if value else 0)


def _encode_string_field(field_number: int, value: str) -> bytes:
    raw = value.encode("utf-8")
    return _encode_key(field_number, WIRE_LENGTH_DELIMITED) + _encode_varint(len(raw)) + raw


def _encode_message_field(field_number: int, payload: bytes) -> bytes:
    return _encode_key(field_number, WIRE_LENGTH_DELIMITED) + _encode_varint(len(payload)) + payload


def _parse_fields(payload: bytes) -> list[tuple[int, int, int | bytes]]:
    fields: list[tuple[int, int, int | bytes]] = []
    offset = 0

    while offset < len(payload):
        key, offset = _decode_varint(payload, offset)
        field_number = key >> 3
        wire_type = key & 0x07

        if wire_type == WIRE_VARINT:
            value, offset = _decode_varint(payload, offset)
        elif wire_type == WIRE_LENGTH_DELIMITED:
            length, offset = _decode_varint(payload, offset)
            value = payload[offset : offset + length]
            if len(value) != length:
                raise ValueError("truncated protobuf field payload")
            offset += length
        else:
            raise ValueError(f"unsupported protobuf wire type: {wire_type}")

        fields.append((field_number, wire_type, value))

    return fields


def _require_varint(wire_type: int, value: int | bytes) -> int:
    if wire_type != WIRE_VARINT or not isinstance(value, int):
        raise ValueError("expected protobuf varint field")
    return value


def _require_bool(wire_type: int, value: int | bytes) -> bool:
    return bool(_require_varint(wire_type, value))


def _require_bytes(wire_type: int, value: int | bytes) -> bytes:
    if wire_type != WIRE_LENGTH_DELIMITED or not isinstance(value, bytes):
        raise ValueError("expected protobuf length-delimited field")
    return value


def _encode_client_join(payload: ClientJoin) -> bytes:
    return _encode_string_field(1, payload.client_name)


def _parse_client_join(payload: bytes) -> ClientJoin:
    client_name = ""
    for field_number, wire_type, value in _parse_fields(payload):
        if field_number == 1:
            client_name = _require_bytes(wire_type, value).decode("utf-8", errors="replace")
    return ClientJoin(client_name=client_name)


def _encode_client_request(payload: ClientRequest) -> bytes:
    return b"".join(
        [
            _encode_string_field(1, payload.client_name),
            _encode_string_field(2, payload.request_id),
            _encode_string_field(3, payload.command),
            _encode_string_field(4, payload.payload),
        ]
    )


def _parse_client_request(payload: bytes) -> ClientRequest:
    client_name = ""
    request_id = ""
    command = ""
    request_payload = ""
    for field_number, wire_type, value in _parse_fields(payload):
        if field_number == 1:
            client_name = _require_bytes(wire_type, value).decode("utf-8", errors="replace")
        elif field_number == 2:
            request_id = _require_bytes(wire_type, value).decode("utf-8", errors="replace")
        elif field_number == 3:
            command = _require_bytes(wire_type, value).decode("utf-8", errors="replace")
        elif field_number == 4:
            request_payload = _require_bytes(wire_type, value).decode("utf-8", errors="replace")
    return ClientRequest(client_name=client_name, request_id=request_id, command=command, payload=request_payload)


def _encode_client_response(payload: ClientResponse) -> bytes:
    return b"".join(
        [
            _encode_string_field(1, payload.request_id),
            _encode_bool_field(2, payload.ok),
            _encode_string_field(3, payload.message),
            _encode_string_field(4, payload.payload),
            _encode_uint_field(5, payload.worker_count),
            _encode_uint_field(6, payload.client_count),
        ]
    )


def _parse_client_response(payload: bytes) -> ClientResponse:
    request_id = ""
    ok = False
    message = ""
    response_payload = ""
    worker_count = 0
    client_count = 0
    for field_number, wire_type, value in _parse_fields(payload):
        if field_number == 1:
            request_id = _require_bytes(wire_type, value).decode("utf-8", errors="replace")
        elif field_number == 2:
            ok = _require_bool(wire_type, value)
        elif field_number == 3:
            message = _require_bytes(wire_type, value).decode("utf-8", errors="replace")
        elif field_number == 4:
            response_payload = _require_bytes(wire_type, value).decode("utf-8", errors="replace")
        elif field_number == 5:
            worker_count = _require_varint(wire_type, value)
        elif field_number == 6:
            client_count = _require_varint(wire_type, value)
    return ClientResponse(
        request_id=request_id,
        ok=ok,
        message=message,
        payload=response_payload,
        worker_count=worker_count,
        client_count=client_count,
    )


def encode_envelope(message: RuntimeEnvelope) -> bytes:
    parts = [_encode_uint_field(1, int(message.kind))]

    if message.kind == MessageKind.CLIENT_JOIN:
        if message.client_join is None:
            raise ValueError("CLIENT_JOIN envelope missing payload")
        parts.append(_encode_message_field(6, _encode_client_join(message.client_join)))
    elif message.kind == MessageKind.CLIENT_REQUEST:
        if message.client_request is None:
            raise ValueError("CLIENT_REQUEST envelope missing payload")
        parts.append(_encode_message_field(7, _encode_client_request(message.client_request)))
    elif message.kind == MessageKind.CLIENT_RESPONSE:
        if message.client_response is None:
            raise ValueError("CLIENT_RESPONSE envelope missing payload")
        parts.append(_encode_message_field(8, _encode_client_response(message.client_response)))

    return b"".join(parts)


def parse_envelope(payload: bytes) -> RuntimeEnvelope:
    kind = MessageKind.UNSPECIFIED
    client_join = None
    client_request = None
    client_response = None

    for field_number, wire_type, value in _parse_fields(payload):
        if field_number == 1:
            kind = MessageKind(_require_varint(wire_type, value))
        elif field_number == 6:
            client_join = _parse_client_join(_require_bytes(wire_type, value))
        elif field_number == 7:
            client_request = _parse_client_request(_require_bytes(wire_type, value))
        elif field_number == 8:
            client_response = _parse_client_response(_require_bytes(wire_type, value))

    return RuntimeEnvelope(
        kind=kind,
        client_join=client_join,
        client_request=client_request,
        client_response=client_response,
    )


def _recv_exactly(sock: socket.socket, size: int) -> bytes | None:
    chunks = bytearray()
    while len(chunks) < size:
        chunk = sock.recv(size - len(chunks))
        if not chunk:
            if not chunks:
                return None
            raise ConnectionError("truncated framed protobuf message")
        chunks.extend(chunk)
    return bytes(chunks)


def send_message(sock: socket.socket, message: RuntimeEnvelope) -> None:
    payload = encode_envelope(message)
    sock.sendall(FRAME_HEADER.pack(len(payload)))
    sock.sendall(payload)


def recv_message(sock: socket.socket, max_size: int = MAX_MESSAGE_SIZE) -> RuntimeEnvelope | None:
    header = _recv_exactly(sock, FRAME_HEADER.size)
    if header is None:
        return None

    (payload_size,) = FRAME_HEADER.unpack(header)
    if payload_size <= 0 or payload_size > max_size:
        raise ValueError(f"invalid protobuf message size: {payload_size}")

    payload = _recv_exactly(sock, payload_size)
    if payload is None:
        return None

    return parse_envelope(payload)


def build_client_join(client_name: str = HOME_CLIENT_NAME) -> RuntimeEnvelope:
    return RuntimeEnvelope(kind=MessageKind.CLIENT_JOIN, client_join=ClientJoin(client_name=client_name))


def build_client_request(client_name: str, request_id: str, command: str, payload: str) -> RuntimeEnvelope:
    return RuntimeEnvelope(
        kind=MessageKind.CLIENT_REQUEST,
        client_request=ClientRequest(
            client_name=client_name,
            request_id=request_id,
            command=command,
            payload=payload,
        ),
    )
