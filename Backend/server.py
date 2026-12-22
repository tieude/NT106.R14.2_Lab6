import base64
import binascii
import hashlib
import os
import re
import socket
import sys
import threading
import traceback
import uuid
from typing import Any, Optional

import pyodbc

# Allow running from repo root (`python Backend/server.py`) or from inside `Backend/`
BASE_DIR = os.path.dirname(os.path.abspath(__file__))
if BASE_DIR not in sys.path:
    sys.path.insert(0, BASE_DIR)

import config
import db
import tcp_codec

VALID_ROLES = {"QuayNhanBenh", "Phong1", "Phong2", "Phong3", "QuayThuoc"}
_SAFE_NAME_RE = re.compile(r"[^A-Za-z0-9._-]+")


class ClientSession:
    def __init__(self, sock: socket.socket, addr: tuple[str, int]) -> None:
        self.sock = sock
        self.addr = addr
        self.send_lock = threading.Lock()
        self.client_id = f"{addr[0]}:{addr[1]}"
        self.role = "UNKNOWN"


clients_lock = threading.Lock()
clients: set[ClientSession] = set()


def _log(prefix: str, message: str) -> None:
    print(f"[{prefix}] {message}", flush=True)


def _sanitize_filename(file_name: Optional[str]) -> str:
    raw = os.path.basename((file_name or "result.bin").strip())
    cleaned = _SAFE_NAME_RE.sub("_", raw).strip("._")
    return cleaned or "result.bin"


def _persist_uploaded_file(
    luot_kham_id: int,
    file_name: Optional[str],
    content_base64: str,
    expected_sha256: Optional[str],
) -> tuple[str, str, str, int, str]:
    """Decode Base64, verify SHA-256, and write raw bytes outside any lock/DB transaction."""
    try:
        raw_bytes = base64.b64decode(content_base64, validate=True)
    except (binascii.Error, ValueError) as exc:
        raise db.ClinicError("BAD_REQUEST", f"contentBase64 không hợp lệ: {exc}") from exc

    actual_sha256 = hashlib.sha256(raw_bytes).hexdigest().lower()
    if expected_sha256 is not None and expected_sha256.strip() != "":
        exp = expected_sha256.strip().lower()
        if actual_sha256 != exp:
            raise db.ClinicError(
                "HASH_MISMATCH",
                f"SHA-256 không khớp (client={exp}, server={actual_sha256})",
            )

    safe_orig = _sanitize_filename(file_name)
    stored_name = f"lk{luot_kham_id}_{uuid.uuid4().hex[:12]}_{safe_orig}"
    abs_path = os.path.join(config.UPLOAD_DIR, stored_name)

    os.makedirs(config.UPLOAD_DIR, exist_ok=True)
    with open(abs_path, "wb") as f:
        f.write(raw_bytes)

    try:
        rel_or_abs = os.path.relpath(abs_path, config.BASE_DIR).replace("\\", "/")
        if rel_or_abs.startswith(".."):
            stored_path = abs_path
        else:
            stored_path = rel_or_abs
    except ValueError:
        stored_path = abs_path

    _log(
        "UPLOAD",
        f"luotKhamId={luot_kham_id} file={safe_orig} size={len(raw_bytes)}B sha256={actual_sha256}",
    )
    return safe_orig, stored_path, actual_sha256, len(raw_bytes), abs_path


def broadcast_state() -> None:
    try:
        state = db.get_state()
    except Exception as exc:
        _log("ERR", f"broadcast_state db.get_state failed: {exc}")
        return

    envelope = tcp_codec.make_envelope(
        "STATE_UPDATED",
        req_id="broadcast",
        payload=state,
        ok=True,
    )

    with clients_lock:
        snapshot = list(clients)

    sent_count = 0
    for client in snapshot:
        try:
            tcp_codec.send_frame(client.sock, envelope, client.send_lock)
            sent_count += 1
        except OSError as exc:
            _log("ERR", f"broadcast send failed client={client.client_id}: {exc}")
        except ValueError as exc:
            _log("ERR", f"broadcast encode failed client={client.client_id}: {exc}")

    _log("SEND", f"STATE_UPDATED -> {sent_count}/{len(snapshot)} clients")


def _parse_int(value: Any, field_name: str) -> int:
    if value is None or isinstance(value, bool):
        raise db.ClinicError("BAD_REQUEST", f"{field_name} phải là số nguyên")
    try:
        return int(value)
    except (ValueError, TypeError) as exc:
        raise db.ClinicError("BAD_REQUEST", f"{field_name} phải là số nguyên") from exc


def _parse_optional_int(value: Any, field_name: str) -> Optional[int]:
    if value is None or str(value).strip() == "":
        return None
    return _parse_int(value, field_name)


def _handle_upload_result(
    session: ClientSession,
    payload: dict[str, Any],
    op_id: Optional[str],
) -> dict[str, Any]:
    luot_kham_id = _parse_int(payload.get("luotKhamId"), "luotKhamId")
    result_type = str(payload.get("resultType") or "").strip().upper()
    if result_type not in db.VALID_RESULT_TYPES:
        raise db.ClinicError("BAD_REQUEST", f"resultType không hợp lệ: {result_type}")

    mo_ta = payload.get("moTa")
    file_name = payload.get("fileName")
    content_b64 = payload.get("contentBase64")
    expected_sha256 = payload.get("sha256")

    ten_file_goc: Optional[str] = None
    stored_path: Optional[str] = None
    actual_sha256: Optional[str] = None
    file_size = 0
    written_abs_path: Optional[str] = None

    # Write raw file bytes & verify SHA-256 OUTSIDE global locks and DB transaction
    if content_b64 is not None and str(content_b64) != "":
        ten_file_goc, stored_path, actual_sha256, file_size, written_abs_path = (
            _persist_uploaded_file(
                luot_kham_id=luot_kham_id,
                file_name=file_name,
                content_base64=str(content_b64),
                expected_sha256=expected_sha256,
            )
        )

    try:
        return db.save_result(
            luot_kham_id=luot_kham_id,
            result_type=result_type,
            mo_ta=mo_ta,
            ten_file_goc=ten_file_goc,
            duong_dan_server=stored_path,
            sha256_hex=actual_sha256,
            kich_thuoc_bytes=file_size if written_abs_path else None,
            client_id=session.client_id,
            op_id=op_id,
        )
    except Exception:
        if written_abs_path and os.path.exists(written_abs_path):
            try:
                os.remove(written_abs_path)
            except OSError as rm_exc:
                _log("ERR", f"cleanup failed file={written_abs_path}: {rm_exc}")
        raise


def handle_message(session: ClientSession, msg: dict[str, Any]) -> None:
    req_type = str(msg.get("type") or "").strip().upper()
    req_id = str(msg.get("reqId") or "")
    op_id = msg.get("opId")
    msg_client_id = msg.get("clientId")
    payload = msg.get("payload")
    if payload is None:
        payload = {}
    if not isinstance(payload, dict):
        payload = {}

    if msg_client_id:
        session.client_id = str(msg_client_id)[:64]

    if req_type != "PING":
        _log(
            "RECV",
            f"type={req_type} client={session.client_id} reqId={req_id} opId={op_id}",
        )

    resp_type = "PONG" if req_type == "PING" else f"{req_type}_RES"
    should_broadcast = False

    try:
        if req_type == "PING":
            resp_payload: Any = {}

        elif req_type == "HELLO":
            client_id = str(payload.get("clientId") or session.client_id).strip()
            role = str(payload.get("role") or "").strip()
            if not client_id:
                raise db.ClinicError("BAD_REQUEST", "clientId không được để trống")
            if role not in VALID_ROLES:
                raise db.ClinicError("BAD_REQUEST", f"role không hợp lệ: {role}")
            session.client_id = client_id[:64]
            session.role = role
            resp_payload = {"clientId": session.client_id, "role": session.role}

        elif req_type == "GET_STATE":
            resp_payload = db.get_state()

        elif req_type == "REGISTER_PATIENT":
            if not op_id:
                raise db.ClinicError("BAD_REQUEST", "REGISTER_PATIENT bắt buộc có opId")
            resp_payload = db.register_patient(
                op_id=str(op_id),
                client_id=session.client_id,
                ma_benh_nhan=payload.get("maBenhNhan"),
                ho_ten=payload.get("hoTen"),
                so_dien_thoai=payload.get("soDienThoai"),
                nam_sinh=payload.get("namSinh"),
                co_lich_hen=payload.get("coLichHen", False),
            )
            if not resp_payload.get("isDuplicateOp", False):
                should_broadcast = True

        elif req_type == "CALL_NEXT":
            room = str(payload.get("room") or "")
            resp_payload = db.call_next(room=room, client_id=session.client_id)
            should_broadcast = True

        elif req_type == "ORDER_SERVICE":
            luot_kham_id = _parse_int(payload.get("luotKhamId"), "luotKhamId")
            service = str(payload.get("service") or "")
            resp_payload = db.order_service(
                luot_kham_id=luot_kham_id,
                service=service,
                client_id=session.client_id,
            )
            should_broadcast = True

        elif req_type == "UPLOAD_RESULT":
            resp_payload = _handle_upload_result(
                session=session,
                payload=payload,
                op_id=str(op_id) if op_id else None,
            )
            should_broadcast = True

        elif req_type == "CREATE_PRESCRIPTION":
            luot_kham_id = _parse_int(payload.get("luotKhamId"), "luotKhamId")
            resp_payload = db.create_prescription(
                luot_kham_id=luot_kham_id,
                noi_dung_toa=payload.get("noiDungToa"),
                chi_dinh_tai_kham=payload.get("chiDinhTaiKham"),
                ngay_tai_kham=payload.get("ngayTaiKham"),
                client_id=session.client_id,
                op_id=str(op_id) if op_id else None,
            )
            should_broadcast = True

        elif req_type == "DISPENSE_MEDICINE":
            luot_kham_id = _parse_int(payload.get("luotKhamId"), "luotKhamId")
            resp_payload = db.dispense_medicine(
                luot_kham_id=luot_kham_id,
                client_id=session.client_id,
                op_id=str(op_id) if op_id else None,
            )
            should_broadcast = True

        elif req_type == "GET_PATIENT_HISTORY":
            benh_nhan_id = _parse_optional_int(payload.get("benhNhanId"), "benhNhanId")
            ma_benh_nhan = payload.get("maBenhNhan")
            resp_payload = db.get_patient_history(
                benh_nhan_id=benh_nhan_id,
                ma_benh_nhan=ma_benh_nhan,
            )

        elif req_type == "GET_RESULT_FILE":
            ket_qua_id = _parse_int(payload.get("ketQuaId"), "ketQuaId")
            resp_payload = db.get_result_file(ket_qua_id=ket_qua_id)

        elif req_type == "GET_SUMMARY":
            resp_payload = db.get_summary()

        else:
            raise db.ClinicError("BAD_REQUEST", f"Loại message không hỗ trợ: {req_type}")

        resp = tcp_codec.make_envelope(
            resp_type,
            req_id=req_id,
            payload=resp_payload,
            op_id=str(op_id) if op_id else None,
            client_id=session.client_id,
            ok=True,
        )
    except db.ClinicError as exc:
        _log("ERR", f"type={req_type} code={exc.error_code} msg={exc.message}")
        resp = tcp_codec.make_envelope(
            resp_type,
            req_id=req_id,
            payload=None,
            op_id=str(op_id) if op_id else None,
            client_id=session.client_id,
            ok=False,
            error_code=exc.error_code,
            error=exc.message,
        )
    except (ValueError, TypeError, KeyError) as exc:
        _log("ERR", f"type={req_type} BAD_REQUEST: {exc}")
        resp = tcp_codec.make_envelope(
            resp_type,
            req_id=req_id,
            payload=None,
            op_id=str(op_id) if op_id else None,
            client_id=session.client_id,
            ok=False,
            error_code="BAD_REQUEST",
            error=str(exc),
        )
    except pyodbc.Error as exc:
        _log("ERR", f"type={req_type} DB_ERROR: {exc}\n{traceback.format_exc()}")
        resp = tcp_codec.make_envelope(
            resp_type,
            req_id=req_id,
            payload=None,
            op_id=str(op_id) if op_id else None,
            client_id=session.client_id,
            ok=False,
            error_code="INTERNAL_ERROR",
            error=f"Lỗi cơ sở dữ liệu: {exc}",
        )
    except Exception as exc:
        _log("ERR", f"type={req_type} INTERNAL_ERROR: {exc}\n{traceback.format_exc()}")
        resp = tcp_codec.make_envelope(
            resp_type,
            req_id=req_id,
            payload=None,
            op_id=str(op_id) if op_id else None,
            client_id=session.client_id,
            ok=False,
            error_code="INTERNAL_ERROR",
            error=str(exc),
        )

    tcp_codec.send_frame(session.sock, resp, session.send_lock)
    if req_type != "PING":
        _log(
            "SEND",
            f"type={resp_type} ok={resp['ok']} client={session.client_id} err={resp['errorCode']}",
        )

    if should_broadcast and resp["ok"]:
        broadcast_state()


def handle_client(session: ClientSession) -> None:
    with clients_lock:
        clients.add(session)
    _log("RECV", f"Connected from {session.addr[0]}:{session.addr[1]}")

    try:
        while True:
            msg = tcp_codec.recv_frame(session.sock)
            if msg is None:
                break
            handle_message(session, msg)
    except (ConnectionError, OSError) as exc:
        _log("ERR", f"Client disconnected client={session.client_id}: {exc}")
    except ValueError as exc:
        _log("ERR", f"Invalid frame client={session.client_id}: {exc}")
    except Exception as exc:
        _log(
            "ERR",
            f"Unhandled client error client={session.client_id}: {exc}\n{traceback.format_exc()}",
        )
    finally:
        with clients_lock:
            clients.discard(session)
        try:
            session.sock.close()
        except OSError as exc:
            _log("ERR", f"Socket close error client={session.client_id}: {exc}")
        _log("SEND", f"Closed session client={session.client_id}")


def run_server() -> None:
    os.makedirs(config.UPLOAD_DIR, exist_ok=True)
    server_sock = socket.socket(socket.AF_INET, socket.SOCK_STREAM)
    server_sock.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
    server_sock.bind((config.HOST, config.PORT))
    server_sock.listen(128)
    server_sock.settimeout(1.0)

    _log(
        "SEND",
        f"TCP Clinic Server listening on {config.HOST}:{config.PORT} "
        f"(MAX_FRAME_BYTES={config.MAX_FRAME_BYTES}, UPLOAD_DIR={config.UPLOAD_DIR})",
    )

    try:
        while True:
            try:
                client_sock, addr = server_sock.accept()
            except socket.timeout:
                continue
            client_sock.setsockopt(socket.IPPROTO_TCP, socket.TCP_NODELAY, 1)
            session = ClientSession(client_sock, addr)
            t = threading.Thread(target=handle_client, args=(session,), daemon=True)
            t.start()
    except KeyboardInterrupt:
        _log("SEND", "Server shutting down (KeyboardInterrupt)")
    finally:
        try:
            server_sock.close()
        except OSError as exc:
            _log("ERR", f"Server socket close error: {exc}")


if __name__ == "__main__":
    run_server()
