import json
import socket
import struct
import threading
import time
from typing import Any, Optional

from config import MAX_FRAME_BYTES

HEADER_FORMAT = "!I"
HEADER_SIZE = 4


def now_unix_ms() -> int:
    return int(time.time() * 1000)


def make_envelope(
    msg_type: str,
    req_id: str,
    payload: Any = None,
    *,
    op_id: Optional[str] = None,
    client_id: Optional[str] = None,
    ok: bool = True,
    error_code: Optional[str] = None,
    error: Optional[str] = None,
) -> dict[str, Any]:
    return {
        "type": msg_type,
        "reqId": req_id,
        "opId": op_id,
        "clientId": client_id,
        "timestampUnixMs": now_unix_ms(),
        "ok": bool(ok),
        "errorCode": error_code,
        "error": error,
        "payload": (payload if payload is not None else {}) if ok else payload,
    }


def encode_frame(message: dict[str, Any]) -> bytes:
    body = json.dumps(message, ensure_ascii=False, separators=(",", ":")).encode("utf-8")
    body_len = len(body)
    if body_len <= 0 or body_len > MAX_FRAME_BYTES:
        raise ValueError(
            f"Frame length out of bounds: {body_len} (allowed 1..{MAX_FRAME_BYTES})"
        )
    return struct.pack(HEADER_FORMAT, body_len) + body


def recv_exact(
    sock: socket.socket,
    n: int,
    *,
    allow_clean_eof: bool = False,
) -> Optional[bytes]:
    if n < 0:
        raise ValueError(f"Invalid byte count to receive: {n}")
    buf = bytearray()
    while len(buf) < n:
        chunk = sock.recv(n - len(buf))
        if chunk == b"":
            if allow_clean_eof and len(buf) == 0:
                return None
            raise ConnectionError(
                f"Unexpected EOF while reading TCP frame (got {len(buf)}/{n} bytes)"
            )
        buf.extend(chunk)
    return bytes(buf)


def recv_frame(sock: socket.socket) -> Optional[dict[str, Any]]:
    header = recv_exact(sock, HEADER_SIZE, allow_clean_eof=True)
    if header is None:
        return None
    length = struct.unpack(HEADER_FORMAT, header)[0]
    if length < 1 or length > MAX_FRAME_BYTES:
        raise ValueError(
            f"Frame length out of bounds: {length} (allowed 1..{MAX_FRAME_BYTES})"
        )
    body = recv_exact(sock, length, allow_clean_eof=False)
    assert body is not None
    data = json.loads(body.decode("utf-8"))
    if not isinstance(data, dict):
        raise ValueError("Decoded TCP frame JSON must be an object")
    return data


def send_frame(
    sock: socket.socket,
    message: dict[str, Any],
    send_lock: threading.Lock,
) -> None:
    frame = encode_frame(message)
    with send_lock:
        sock.sendall(frame)
