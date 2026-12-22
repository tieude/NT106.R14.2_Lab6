import base64
import datetime
import hashlib
import json
import os
from typing import Any, Optional

import pyodbc

import config
import queue_logic

VALID_ROOMS = {"P1", "P2", "P3", "PHARMACY"}
VALID_SERVICES = {"P2", "P3"}
VALID_RESULT_TYPES = {"AUDIOMETRY", "ENDOSCOPY"}

_VISIT_SELECT_SQL = """
    SELECT
        l.LuotKhamId,
        l.BenhNhanId,
        b.MaBenhNhan,
        b.HoTen,
        b.SoDienThoai,
        b.NamSinh,
        l.MaSoThuTu,
        l.SoThuTuToanCuc,
        l.CoLichHen,
        l.LoaiHang,
        l.TrangThai,
        l.DaDoThinhLuc,
        l.DaNoiSoi,
        l.TuChiDinhCu,
        CASE WHEN t.ToaThuocId IS NOT NULL THEN 1 ELSE 0 END AS HasPrescription,
        l.DangKyLuc,
        l.CapNhatLuc,
        l.ThuTuTrongNhom
    FROM dbo.LuotKham l
    INNER JOIN dbo.BenhNhan b ON b.BenhNhanId = l.BenhNhanId
    LEFT JOIN dbo.ToaThuoc t ON t.LuotKhamId = l.LuotKhamId
"""


class ClinicError(Exception):
    def __init__(self, error_code: str, message: str) -> None:
        super().__init__(message)
        self.error_code = error_code
        self.message = message


def get_connection() -> pyodbc.Connection:
    return pyodbc.connect(config.SQL_CONN_STR, autocommit=False)


def _iso(val: Any) -> Optional[str]:
    if val is None:
        return None
    if isinstance(val, datetime.datetime):
        return val.isoformat() + ("Z" if val.tzinfo is None else "")
    if isinstance(val, datetime.date):
        return val.isoformat()
    return str(val)


def _row_to_visit_dto(
    row: Any,
    queue_pos: int = 0,
    include_sort_key: bool = False,
) -> dict[str, Any]:
    dto: dict[str, Any] = {
        "luotKhamId": int(row[0]),
        "benhNhanId": int(row[1]),
        "maBenhNhan": row[2],
        "hoTen": row[3],
        "soDienThoai": row[4],
        "namSinh": int(row[5]) if row[5] is not None else None,
        "maSoThuTu": row[6],
        "soThuTuToanCuc": int(row[7]),
        "coLichHen": bool(row[8]),
        "loaiHang": row[9],
        "trangThai": row[10],
        "queuePos": int(queue_pos),
        "daDoThinhLuc": bool(row[11]),
        "daNoiSoi": bool(row[12]),
        "tuChiDinhCu": row[13],
        "hasPrescription": bool(row[14]),
        "dangKyLuc": _iso(row[15]),
        "capNhatLuc": _iso(row[16]),
    }
    if include_sort_key:
        dto["thuTuTrongNhom"] = int(row[17])
    return dto


def _lock_counter(cur: pyodbc.Cursor, counter_name: str) -> int:
    cur.execute(
        "SELECT GiaTri FROM dbo.BoDemSo WITH (UPDLOCK, HOLDLOCK) WHERE TenBoDem = ?",
        (counter_name,),
    )
    row = cur.fetchone()
    if row is None:
        raise ClinicError("INTERNAL_ERROR", f"Thiếu bộ đếm dbo.BoDemSo: {counter_name}")
    return int(row[0])


def _set_counter(cur: pyodbc.Cursor, counter_name: str, value: int) -> None:
    cur.execute(
        "UPDATE dbo.BoDemSo SET GiaTri = ? WHERE TenBoDem = ?",
        (int(value), counter_name),
    )


def _next_counter(cur: pyodbc.Cursor, counter_name: str) -> int:
    new_val = _lock_counter(cur, counter_name) + 1
    _set_counter(cur, counter_name, new_val)
    return new_val


def _write_log(
    cur: pyodbc.Cursor,
    client_id: str,
    action: str,
    detail: Optional[str] = None,
) -> None:
    safe_client = (client_id or "unknown")[:64]
    safe_action = (action or "UNKNOWN")[:40]
    safe_detail = detail[:500] if detail is not None else None
    cur.execute(
        "INSERT INTO dbo.NhatKy (ClientId, HanhDong, ChiTiet) VALUES (?, ?, ?)",
        (safe_client, safe_action, safe_detail),
    )


def _get_processed_op(cur: pyodbc.Cursor, op_id: str) -> Optional[dict[str, Any]]:
    cur.execute(
        "SELECT KetQuaJson FROM dbo.MaDaXuLy WITH (UPDLOCK, HOLDLOCK) WHERE OpId = ?",
        (op_id,),
    )
    row = cur.fetchone()
    if row is None:
        return None
    return json.loads(row[0])


def _save_processed_op(
    cur: pyodbc.Cursor,
    op_id: str,
    loai_lenh: str,
    payload: dict[str, Any],
) -> None:
    ket_qua_json = json.dumps(payload, ensure_ascii=False, separators=(",", ":"))
    cur.execute(
        "INSERT INTO dbo.MaDaXuLy (OpId, LoaiLenh, KetQuaJson) VALUES (?, ?, ?)",
        (op_id[:64], loai_lenh[:40], ket_qua_json),
    )


def _fetch_visit_by_id(
    cur: pyodbc.Cursor,
    luot_kham_id: int,
    queue_pos: int = 0,
) -> dict[str, Any]:
    cur.execute(
        _VISIT_SELECT_SQL + " WHERE l.LuotKhamId = ?",
        (int(luot_kham_id),),
    )
    row = cur.fetchone()
    if row is None:
        raise ClinicError("NOT_FOUND", f"Không tìm thấy lượt khám ID={luot_kham_id}")
    return _row_to_visit_dto(row, queue_pos=queue_pos, include_sort_key=False)


def _compute_p1_queue_pos(cur: pyodbc.Cursor, luot_kham_id: int) -> int:
    cycle_idx = _lock_counter(cur, "CYCLE_IDX")
    cur.execute(
        _VISIT_SELECT_SQL + " WHERE l.TrangThai IN ('CHO_P1', 'QUAY_LAI_P1')"
    )
    candidates = [
        _row_to_visit_dto(row, include_sort_key=True)
        for row in cur.fetchall()
    ]
    for item in queue_logic.build_p1_queue(candidates, cycle_idx):
        if item["luotKhamId"] == int(luot_kham_id):
            return int(item["queuePos"])
    return 0


def _compute_fifo_queue_pos(
    cur: pyodbc.Cursor,
    trang_thai: str,
    luot_kham_id: int,
) -> int:
    cur.execute(
        """
        SELECT LuotKhamId
        FROM dbo.LuotKham
        WHERE TrangThai = ?
        ORDER BY ThuTuTrongNhom ASC, LuotKhamId ASC
        """,
        (trang_thai,),
    )
    for idx, row in enumerate(cur.fetchall(), start=1):
        if int(row[0]) == int(luot_kham_id):
            return idx
    return 0


def register_patient(
    op_id: str,
    client_id: str,
    ma_benh_nhan: Optional[str],
    ho_ten: Optional[str],
    so_dien_thoai: Optional[str],
    nam_sinh: Any,
    co_lich_hen: Any,
) -> dict[str, Any]:
    clean_op_id = (op_id or "").strip()
    if not clean_op_id:
        raise ClinicError("BAD_REQUEST", "Thiếu opId bắt buộc cho REGISTER_PATIENT")
    if len(clean_op_id) > 64:
        raise ClinicError("BAD_REQUEST", "opId vượt quá 64 ký tự")

    parsed_nam_sinh: Optional[int] = None
    if nam_sinh is not None and str(nam_sinh).strip() != "":
        try:
            parsed_nam_sinh = int(nam_sinh)
        except (ValueError, TypeError) as exc:
            raise ClinicError("BAD_REQUEST", "namSinh phải là số nguyên") from exc

    is_appt = bool(co_lich_hen)
    clean_ma_bn = (ma_benh_nhan or "").strip() or None
    clean_ho_ten = (ho_ten or "").strip() or None
    clean_sdt = (so_dien_thoai or "").strip() or None

    conn = get_connection()
    try:
        cur = conn.cursor()

        # Lock GLOBAL_SEQ first to prevent deadlocks and duplicate-op races
        locked_global_seq = _lock_counter(cur, "GLOBAL_SEQ")

        existing = _get_processed_op(cur, clean_op_id)
        if existing is not None:
            existing["isDuplicateOp"] = True
            conn.commit()
            return existing

        # Find existing patient or create a new one
        if clean_ma_bn is not None:
            cur.execute(
                "SELECT BenhNhanId FROM dbo.BenhNhan WHERE MaBenhNhan = ?",
                (clean_ma_bn,),
            )
            patient_row = cur.fetchone()
            if patient_row is None:
                raise ClinicError("NOT_FOUND", f"Không tìm thấy bệnh nhân {clean_ma_bn}")
            benh_nhan_id = int(patient_row[0])
        else:
            if not clean_ho_ten:
                raise ClinicError("BAD_REQUEST", "Cần nhập họ tên khi đăng ký bệnh nhân mới")
            patient_seq = _next_counter(cur, "PATIENT_SEQ")
            new_ma_bn = f"BN-{patient_seq:04d}"
            cur.execute(
                """
                INSERT INTO dbo.BenhNhan (MaBenhNhan, HoTen, SoDienThoai, NamSinh)
                OUTPUT INSERTED.BenhNhanId
                VALUES (?, ?, ?, ?)
                """,
                (new_ma_bn, clean_ho_ten, clean_sdt, parsed_nam_sinh),
            )
            benh_nhan_id = int(cur.fetchone()[0])

        # Check pending follow-up order (P2/P3) from previous prescriptions
        cur.execute(
            """
            SELECT TOP 1 t.ToaThuocId, t.ChiDinhTaiKham
            FROM dbo.ToaThuoc t WITH (UPDLOCK, HOLDLOCK)
            INNER JOIN dbo.LuotKham l ON l.LuotKhamId = t.LuotKhamId
            WHERE l.BenhNhanId = ?
              AND t.ChiDinhTaiKham IN ('P2', 'P3')
              AND t.DaThucHienTaiKham = 0
            ORDER BY t.TaoLuc DESC, t.ToaThuocId DESC
            """,
            (benh_nhan_id,),
        )
        pending_ref = cur.fetchone()
        if pending_ref is not None:
            toa_thuoc_id = int(pending_ref[0])
            chi_dinh = str(pending_ref[1])
            cur.execute(
                "UPDATE dbo.ToaThuoc SET DaThucHienTaiKham = 1 WHERE ToaThuocId = ?",
                (toa_thuoc_id,),
            )
            tu_chi_dinh_cu: Optional[str] = chi_dinh
            trang_thai = "CHO_P2" if chi_dinh == "P2" else "CHO_P3"
        else:
            tu_chi_dinh_cu = None
            trang_thai = "CHO_P1"

        # Atomic sequence allocation
        global_seq = locked_global_seq + 1
        _set_counter(cur, "GLOBAL_SEQ", global_seq)

        if is_appt:
            appt_seq = _next_counter(cur, "APPT_SEQ")
            ma_so_thu_tu = f"H-{appt_seq:03d}"
            loai_hang = "APPT"
        else:
            walkin_seq = _next_counter(cur, "WALKIN_SEQ")
            ma_so_thu_tu = f"V-{walkin_seq:03d}"
            loai_hang = "WALKIN"

        subqueue_seq = _next_counter(cur, "SUBQUEUE_SEQ")

        cur.execute(
            """
            INSERT INTO dbo.LuotKham (
                BenhNhanId, MaSoThuTu, SoThuTuToanCuc, CoLichHen,
                LoaiHang, ThuTuTrongNhom, TrangThai, TuChiDinhCu
            )
            OUTPUT INSERTED.LuotKhamId
            VALUES (?, ?, ?, ?, ?, ?, ?, ?)
            """,
            (
                benh_nhan_id,
                ma_so_thu_tu,
                global_seq,
                1 if is_appt else 0,
                loai_hang,
                subqueue_seq,
                trang_thai,
                tu_chi_dinh_cu,
            ),
        )
        luot_kham_id = int(cur.fetchone()[0])

        if trang_thai == "CHO_P1":
            queue_pos = _compute_p1_queue_pos(cur, luot_kham_id)
            message = f"Đã đăng ký {ma_so_thu_tu} vào hàng chờ P1 (vị trí #{queue_pos})."
        else:
            queue_pos = _compute_fifo_queue_pos(cur, trang_thai, luot_kham_id)
            room_name = "P2" if trang_thai == "CHO_P2" else "P3"
            message = (
                f"Đã đăng ký {ma_so_thu_tu}; có chỉ định tái khám cũ -> "
                f"vào thẳng {trang_thai} (vị trí #{queue_pos} tại {room_name})."
            )

        visit_dto = _fetch_visit_by_id(cur, luot_kham_id, queue_pos=queue_pos)
        result: dict[str, Any] = {
            "visit": visit_dto,
            "isDuplicateOp": False,
            "message": message,
        }

        _save_processed_op(cur, clean_op_id, "REGISTER_PATIENT", result)
        _write_log(
            cur,
            client_id,
            "REGISTER_PATIENT",
            f"opId={clean_op_id} maSo={ma_so_thu_tu} status={trang_thai}",
        )
        conn.commit()
        return result
    except Exception:
        conn.rollback()
        raise
    finally:
        conn.close()


def get_state() -> dict[str, Any]:
    conn = get_connection()
    try:
        cur = conn.cursor()
        cur.execute("SELECT GiaTri FROM dbo.BoDemSo WHERE TenBoDem = 'CYCLE_IDX'")
        cycle_row = cur.fetchone()
        cycle_idx = int(cycle_row[0]) if cycle_row is not None else 0

        cur.execute(_VISIT_SELECT_SQL + " ORDER BY l.SoThuTuToanCuc ASC, l.LuotKhamId ASC")
        rows = cur.fetchall()

        raw_visits: list[dict[str, Any]] = []
        p1_candidates: list[dict[str, Any]] = []
        active_rows: list[tuple[dict[str, Any], str, Any]] = []
        p2_candidates: list[tuple[int, int, dict[str, Any]]] = []
        p3_candidates: list[tuple[int, int, dict[str, Any]]] = []
        pharmacy_candidates: list[tuple[int, Any, int, dict[str, Any]]] = []

        for row in rows:
            dto_with_sort = _row_to_visit_dto(row, queue_pos=0, include_sort_key=True)
            sort_key = int(dto_with_sort["thuTuTrongNhom"])
            luot_id = int(dto_with_sort["luotKhamId"])
            trang_thai = dto_with_sort["trangThai"]
            cap_nhat_luc = row[16]

            clean_dto = dict(dto_with_sort)
            clean_dto.pop("thuTuTrongNhom", None)
            raw_visits.append(clean_dto)

            if trang_thai in ("CHO_P1", "QUAY_LAI_P1"):
                p1_candidates.append(dto_with_sort)
            elif trang_thai in ("DANG_KHAM_P1", "DANG_KHAM_P2", "DANG_KHAM_P3"):
                active_rows.append((clean_dto, trang_thai, cap_nhat_luc))
            elif trang_thai == "CHO_P2":
                p2_candidates.append((sort_key, luot_id, clean_dto))
            elif trang_thai == "CHO_P3":
                p3_candidates.append((sort_key, luot_id, clean_dto))
            elif trang_thai in ("CHO_THUOC", "MOI_LAY_THUOC"):
                priority = 0 if trang_thai == "MOI_LAY_THUOC" else 1
                pharmacy_candidates.append((priority, cap_nhat_luc, luot_id, clean_dto))

        p1_queue = queue_logic.build_p1_queue(p1_candidates, cycle_idx)

        active_rows.sort(key=lambda item: (item[1], str(item[2] or "")))
        active_patients = [dict(item[0]) for item in active_rows]

        p2_candidates.sort(key=lambda item: (item[0], item[1]))
        p2_queue: list[dict[str, Any]] = []
        for pos, (_, _, dto) in enumerate(p2_candidates, start=1):
            item = dict(dto)
            item["queuePos"] = pos
            p2_queue.append(item)

        p3_candidates.sort(key=lambda item: (item[0], item[1]))
        p3_queue: list[dict[str, Any]] = []
        for pos, (_, _, dto) in enumerate(p3_candidates, start=1):
            item = dict(dto)
            item["queuePos"] = pos
            p3_queue.append(item)

        pharmacy_candidates.sort(key=lambda item: (item[0], str(item[1] or ""), item[2]))
        pharmacy_queue: list[dict[str, Any]] = []
        for pos, (_, _, _, dto) in enumerate(pharmacy_candidates, start=1):
            item = dict(dto)
            item["queuePos"] = pos
            pharmacy_queue.append(item)

        pos_map: dict[int, int] = {}
        for queue in (p1_queue, p2_queue, p3_queue, pharmacy_queue):
            for item in queue:
                pos_map[item["luotKhamId"]] = item["queuePos"]

        all_visits: list[dict[str, Any]] = []
        for dto in raw_visits:
            item = dict(dto)
            item["queuePos"] = pos_map.get(item["luotKhamId"], 0)
            all_visits.append(item)

        conn.commit()
        return {
            "cycleIdx": cycle_idx,
            "p1Queue": p1_queue,
            "activePatients": active_patients,
            "p2Queue": p2_queue,
            "p3Queue": p3_queue,
            "pharmacyQueue": pharmacy_queue,
            "allVisits": all_visits,
        }
    except Exception:
        conn.rollback()
        raise
    finally:
        conn.close()


def call_next(room: str, client_id: str) -> dict[str, Any]:
    clean_room = (room or "").strip().upper()
    if clean_room not in VALID_ROOMS:
        raise ClinicError("BAD_REQUEST", f"room không hợp lệ: {room}")

    conn = get_connection()
    try:
        cur = conn.cursor()

        if clean_room == "P1":
            cycle_idx = _lock_counter(cur, "CYCLE_IDX")
            cur.execute(
                """
                SELECT
                    l.LuotKhamId,
                    l.BenhNhanId,
                    b.MaBenhNhan,
                    b.HoTen,
                    b.SoDienThoai,
                    b.NamSinh,
                    l.MaSoThuTu,
                    l.SoThuTuToanCuc,
                    l.CoLichHen,
                    l.LoaiHang,
                    l.TrangThai,
                    l.DaDoThinhLuc,
                    l.DaNoiSoi,
                    l.TuChiDinhCu,
                    CASE WHEN t.ToaThuocId IS NOT NULL THEN 1 ELSE 0 END AS HasPrescription,
                    l.DangKyLuc,
                    l.CapNhatLuc,
                    l.ThuTuTrongNhom
                FROM dbo.LuotKham l WITH (UPDLOCK, HOLDLOCK)
                INNER JOIN dbo.BenhNhan b ON b.BenhNhanId = l.BenhNhanId
                LEFT JOIN dbo.ToaThuoc t ON t.LuotKhamId = l.LuotKhamId
                WHERE l.TrangThai IN ('CHO_P1', 'QUAY_LAI_P1')
                """
            )
            candidates = [
                _row_to_visit_dto(row, include_sort_key=True)
                for row in cur.fetchall()
            ]
            chosen, new_cycle_idx = queue_logic.pick_next_p1(candidates, cycle_idx)
            if chosen is None:
                raise ClinicError("EMPTY_QUEUE", "Hàng chờ phòng 1 đang trống")

            chosen_id = int(chosen["luotKhamId"])
            cur.execute(
                """
                UPDATE dbo.LuotKham
                SET TrangThai = 'DANG_KHAM_P1', CapNhatLuc = SYSUTCDATETIME()
                WHERE LuotKhamId = ?
                """,
                (chosen_id,),
            )
            _set_counter(cur, "CYCLE_IDX", new_cycle_idx)
            _write_log(
                cur,
                client_id,
                "CALL_NEXT_P1",
                f"id={chosen_id} maSo={chosen['maSoThuTu']} cycle={cycle_idx}->{new_cycle_idx}",
            )
            visit_dto = _fetch_visit_by_id(cur, chosen_id, queue_pos=0)
            conn.commit()
            return visit_dto

        if clean_room in ("P2", "P3"):
            waiting_status = "CHO_P2" if clean_room == "P2" else "CHO_P3"
            active_status = "DANG_KHAM_P2" if clean_room == "P2" else "DANG_KHAM_P3"
            cur.execute(
                """
                SELECT TOP 1 LuotKhamId, MaSoThuTu
                FROM dbo.LuotKham WITH (UPDLOCK, HOLDLOCK)
                WHERE TrangThai = ?
                ORDER BY ThuTuTrongNhom ASC, LuotKhamId ASC
                """,
                (waiting_status,),
            )
            row = cur.fetchone()
            if row is None:
                raise ClinicError("EMPTY_QUEUE", f"Hàng chờ {clean_room} đang trống")

            chosen_id = int(row[0])
            ma_so = row[1]
            cur.execute(
                """
                UPDATE dbo.LuotKham
                SET TrangThai = ?, CapNhatLuc = SYSUTCDATETIME()
                WHERE LuotKhamId = ?
                """,
                (active_status, chosen_id),
            )
            _write_log(
                cur,
                client_id,
                f"CALL_NEXT_{clean_room}",
                f"id={chosen_id} maSo={ma_so}",
            )
            visit_dto = _fetch_visit_by_id(cur, chosen_id, queue_pos=0)
            conn.commit()
            return visit_dto

        # PHARMACY: CHO_THUOC -> MOI_LAY_THUOC
        cur.execute(
            """
            SELECT TOP 1 LuotKhamId, MaSoThuTu
            FROM dbo.LuotKham WITH (UPDLOCK, HOLDLOCK)
            WHERE TrangThai = 'CHO_THUOC'
            ORDER BY CapNhatLuc ASC, LuotKhamId ASC
            """
        )
        row = cur.fetchone()
        if row is None:
            raise ClinicError("EMPTY_QUEUE", "Hàng chờ thuốc đang trống")

        chosen_id = int(row[0])
        ma_so = row[1]
        cur.execute(
            """
            UPDATE dbo.LuotKham
            SET TrangThai = 'MOI_LAY_THUOC', CapNhatLuc = SYSUTCDATETIME()
            WHERE LuotKhamId = ?
            """,
            (chosen_id,),
        )
        _write_log(
            cur,
            client_id,
            "CALL_NEXT_PHARMACY",
            f"id={chosen_id} maSo={ma_so}",
        )
        visit_dto = _fetch_visit_by_id(cur, chosen_id, queue_pos=0)
        conn.commit()
        return visit_dto
    except Exception:
        conn.rollback()
        raise
    finally:
        conn.close()


def order_service(luot_kham_id: int, service: str, client_id: str) -> dict[str, Any]:
    clean_service = (service or "").strip().upper()
    if clean_service not in VALID_SERVICES:
        raise ClinicError("BAD_REQUEST", f"service không hợp lệ: {service}")

    conn = get_connection()
    try:
        cur = conn.cursor()
        cur.execute(
            """
            SELECT TrangThai, DaDoThinhLuc, DaNoiSoi, MaSoThuTu
            FROM dbo.LuotKham WITH (UPDLOCK, HOLDLOCK)
            WHERE LuotKhamId = ?
            """,
            (int(luot_kham_id),),
        )
        row = cur.fetchone()
        if row is None:
            raise ClinicError("NOT_FOUND", f"Không tìm thấy lượt khám ID={luot_kham_id}")

        trang_thai = str(row[0])
        da_do_thinh_luc = bool(row[1])
        da_noi_soi = bool(row[2])
        ma_so = row[3]

        if trang_thai != "DANG_KHAM_P1":
            raise ClinicError(
                "INVALID_STATE",
                f"Chỉ được chỉ định P2/P3 khi DANG_KHAM_P1 (hiện tại: {trang_thai})",
            )

        if clean_service == "P2" and da_do_thinh_luc:
            raise ClinicError(
                "ALREADY_DONE",
                f"Lượt khám {ma_so} đã đo thính lực (P2) trong lượt này",
            )
        if clean_service == "P3" and da_noi_soi:
            raise ClinicError(
                "ALREADY_DONE",
                f"Lượt khám {ma_so} đã nội soi (P3) trong lượt này",
            )

        subqueue_seq = _next_counter(cur, "SUBQUEUE_SEQ")
        next_status = "CHO_P2" if clean_service == "P2" else "CHO_P3"
        cur.execute(
            """
            UPDATE dbo.LuotKham
            SET TrangThai = ?, ThuTuTrongNhom = ?, CapNhatLuc = SYSUTCDATETIME()
            WHERE LuotKhamId = ?
            """,
            (next_status, subqueue_seq, int(luot_kham_id)),
        )
        _write_log(
            cur,
            client_id,
            "ORDER_SERVICE",
            f"id={luot_kham_id} maSo={ma_so} service={clean_service}",
        )
        queue_pos = _compute_fifo_queue_pos(cur, next_status, int(luot_kham_id))
        visit_dto = _fetch_visit_by_id(cur, int(luot_kham_id), queue_pos=queue_pos)
        conn.commit()
        return visit_dto
    except Exception:
        conn.rollback()
        raise
    finally:
        conn.close()


def save_result(
    luot_kham_id: int,
    result_type: str,
    mo_ta: Optional[str],
    ten_file_goc: Optional[str],
    duong_dan_server: Optional[str],
    sha256_hex: Optional[str],
    kich_thuoc_bytes: Optional[int],
    client_id: str,
    op_id: Optional[str] = None,
) -> dict[str, Any]:
    clean_type = (result_type or "").strip().upper()
    if clean_type not in VALID_RESULT_TYPES:
        raise ClinicError("BAD_REQUEST", f"resultType không hợp lệ: {result_type}")

    clean_op_id = (op_id or "").strip() or None
    expected_status = "DANG_KHAM_P2" if clean_type == "AUDIOMETRY" else "DANG_KHAM_P3"

    conn = get_connection()
    try:
        cur = conn.cursor()

        if clean_op_id is not None:
            existing = _get_processed_op(cur, clean_op_id)
            if existing is not None:
                conn.commit()
                return existing

        cur.execute(
            """
            SELECT TrangThai, MaSoThuTu
            FROM dbo.LuotKham WITH (UPDLOCK, HOLDLOCK)
            WHERE LuotKhamId = ?
            """,
            (int(luot_kham_id),),
        )
        row = cur.fetchone()
        if row is None:
            raise ClinicError("NOT_FOUND", f"Không tìm thấy lượt khám ID={luot_kham_id}")

        trang_thai = str(row[0])
        ma_so = row[1]
        if trang_thai != expected_status:
            raise ClinicError(
                "INVALID_STATE",
                f"Loại kết quả {clean_type} yêu cầu trạng thái {expected_status} (hiện tại: {trang_thai})",
            )

        cur.execute(
            """
            INSERT INTO dbo.KetQuaCanLamSang (
                LuotKhamId, LoaiKetQua, MoTa, TenFileGoc,
                DuongDanServer, Sha256, KichThuocBytes
            )
            OUTPUT INSERTED.KetQuaId
            VALUES (?, ?, ?, ?, ?, ?, ?)
            """,
            (
                int(luot_kham_id),
                clean_type,
                (mo_ta or None),
                (ten_file_goc or None),
                (duong_dan_server or None),
                (sha256_hex.lower() if sha256_hex else None),
                (int(kich_thuoc_bytes) if kich_thuoc_bytes is not None else None),
            ),
        )
        ket_qua_id = int(cur.fetchone()[0])

        subqueue_seq = _next_counter(cur, "SUBQUEUE_SEQ")
        # Keep MaSoThuTu and SoThuTuToanCuc unchanged when returning to P1
        if clean_type == "AUDIOMETRY":
            cur.execute(
                """
                UPDATE dbo.LuotKham
                SET DaDoThinhLuc = 1,
                    TrangThai = 'QUAY_LAI_P1',
                    LoaiHang = 'RETURN',
                    ThuTuTrongNhom = ?,
                    CapNhatLuc = SYSUTCDATETIME()
                WHERE LuotKhamId = ?
                """,
                (subqueue_seq, int(luot_kham_id)),
            )
        else:
            cur.execute(
                """
                UPDATE dbo.LuotKham
                SET DaNoiSoi = 1,
                    TrangThai = 'QUAY_LAI_P1',
                    LoaiHang = 'RETURN',
                    ThuTuTrongNhom = ?,
                    CapNhatLuc = SYSUTCDATETIME()
                WHERE LuotKhamId = ?
                """,
                (subqueue_seq, int(luot_kham_id)),
            )

        queue_pos = _compute_p1_queue_pos(cur, int(luot_kham_id))
        visit_dto = _fetch_visit_by_id(cur, int(luot_kham_id), queue_pos=queue_pos)

        payload: dict[str, Any] = {
            "ketQuaId": ket_qua_id,
            "visit": visit_dto,
            "duongDanServer": duong_dan_server,
            "sha256": sha256_hex.lower() if sha256_hex else None,
            "fileSize": int(kich_thuoc_bytes) if kich_thuoc_bytes is not None else 0,
        }

        if clean_op_id is not None:
            _save_processed_op(cur, clean_op_id, "UPLOAD_RESULT", payload)

        _write_log(
            cur,
            client_id,
            "UPLOAD_RESULT",
            f"id={luot_kham_id} maSo={ma_so} type={clean_type} kqId={ket_qua_id}",
        )
        conn.commit()
        return payload
    except Exception:
        conn.rollback()
        raise
    finally:
        conn.close()


def create_prescription(
    luot_kham_id: int,
    noi_dung_toa: Optional[str],
    chi_dinh_tai_kham: Optional[str],
    ngay_tai_kham: Optional[str],
    client_id: str,
    op_id: Optional[str] = None,
) -> dict[str, Any]:
    clean_content = (noi_dung_toa or "").strip()
    if not clean_content:
        raise ClinicError("BAD_REQUEST", "Nội dung toa thuốc không được để trống")

    clean_ref: Optional[str] = None
    if chi_dinh_tai_kham is not None and str(chi_dinh_tai_kham).strip() != "":
        clean_ref = str(chi_dinh_tai_kham).strip().upper()
        if clean_ref not in ("P2", "P3"):
            raise ClinicError("BAD_REQUEST", f"chiDinhTaiKham không hợp lệ: {chi_dinh_tai_kham}")

    parsed_date: Optional[datetime.date] = None
    if ngay_tai_kham is not None and str(ngay_tai_kham).strip() != "":
        try:
            parsed_date = datetime.date.fromisoformat(str(ngay_tai_kham).strip())
        except ValueError as exc:
            raise ClinicError("BAD_REQUEST", "ngayTaiKham phải đúng định dạng YYYY-MM-DD") from exc

    clean_op_id = (op_id or "").strip() or None

    conn = get_connection()
    try:
        cur = conn.cursor()

        if clean_op_id is not None:
            existing = _get_processed_op(cur, clean_op_id)
            if existing is not None:
                conn.commit()
                return existing

        cur.execute(
            """
            SELECT l.TrangThai, l.MaSoThuTu, t.ToaThuocId
            FROM dbo.LuotKham l WITH (UPDLOCK, HOLDLOCK)
            LEFT JOIN dbo.ToaThuoc t ON t.LuotKhamId = l.LuotKhamId
            WHERE l.LuotKhamId = ?
            """,
            (int(luot_kham_id),),
        )
        row = cur.fetchone()
        if row is None:
            raise ClinicError("NOT_FOUND", f"Không tìm thấy lượt khám ID={luot_kham_id}")

        trang_thai = str(row[0])
        ma_so = row[1]
        existing_toa_id = row[2]
        if trang_thai != "DANG_KHAM_P1":
            raise ClinicError(
                "INVALID_STATE",
                f"Chỉ được ra toa khi DANG_KHAM_P1 (hiện tại: {trang_thai})",
            )
        if existing_toa_id is not None:
            raise ClinicError(
                "INVALID_STATE",
                f"Lượt khám {ma_so} đã có toa thuốc",
            )

        cur.execute(
            """
            INSERT INTO dbo.ToaThuoc (LuotKhamId, NoiDungToa, ChiDinhTaiKham, NgayTaiKham)
            VALUES (?, ?, ?, ?)
            """,
            (int(luot_kham_id), clean_content, clean_ref, parsed_date),
        )
        cur.execute(
            """
            UPDATE dbo.LuotKham
            SET TrangThai = 'CHO_THUOC', CapNhatLuc = SYSUTCDATETIME()
            WHERE LuotKhamId = ?
            """,
            (int(luot_kham_id),),
        )

        visit_dto = _fetch_visit_by_id(cur, int(luot_kham_id), queue_pos=0)
        if clean_op_id is not None:
            _save_processed_op(cur, clean_op_id, "CREATE_PRESCRIPTION", visit_dto)

        _write_log(
            cur,
            client_id,
            "CREATE_PRESCRIPTION",
            f"id={luot_kham_id} maSo={ma_so} ref={clean_ref or 'NONE'}",
        )
        conn.commit()
        return visit_dto
    except Exception:
        conn.rollback()
        raise
    finally:
        conn.close()


def dispense_medicine(
    luot_kham_id: int,
    client_id: str,
    op_id: Optional[str] = None,
) -> dict[str, Any]:
    clean_op_id = (op_id or "").strip() or None

    conn = get_connection()
    try:
        cur = conn.cursor()

        if clean_op_id is not None:
            existing = _get_processed_op(cur, clean_op_id)
            if existing is not None:
                conn.commit()
                return existing

        cur.execute(
            """
            SELECT l.TrangThai, l.MaSoThuTu, t.ToaThuocId, t.DaPhatThuoc
            FROM dbo.LuotKham l WITH (UPDLOCK, HOLDLOCK)
            LEFT JOIN dbo.ToaThuoc t WITH (UPDLOCK, HOLDLOCK) ON t.LuotKhamId = l.LuotKhamId
            WHERE l.LuotKhamId = ?
            """,
            (int(luot_kham_id),),
        )
        row = cur.fetchone()
        if row is None:
            raise ClinicError("NOT_FOUND", f"Không tìm thấy lượt khám ID={luot_kham_id}")

        trang_thai = str(row[0])
        ma_so = row[1]
        toa_thuoc_id = row[2]
        da_phat_thuoc = bool(row[3]) if row[3] is not None else False

        if (
            toa_thuoc_id is None
            or trang_thai not in ("CHO_THUOC", "MOI_LAY_THUOC")
            or da_phat_thuoc
        ):
            raise ClinicError(
                "NO_PRESCRIPTION",
                f"Không thể phát thuốc cho lượt {ma_so} (trạng thái={trang_thai}, có toa={toa_thuoc_id is not None}, đã phát={da_phat_thuoc})",
            )

        cur.execute(
            """
            UPDATE dbo.ToaThuoc
            SET DaPhatThuoc = 1, PhatThuocLuc = SYSUTCDATETIME()
            WHERE ToaThuocId = ?
            """,
            (int(toa_thuoc_id),),
        )
        cur.execute(
            """
            UPDATE dbo.LuotKham
            SET TrangThai = 'HOAN_TAT',
                CapNhatLuc = SYSUTCDATETIME(),
                KetThucLuc = SYSUTCDATETIME()
            WHERE LuotKhamId = ?
            """,
            (int(luot_kham_id),),
        )

        visit_dto = _fetch_visit_by_id(cur, int(luot_kham_id), queue_pos=0)
        if clean_op_id is not None:
            _save_processed_op(cur, clean_op_id, "DISPENSE_MEDICINE", visit_dto)

        _write_log(
            cur,
            client_id,
            "DISPENSE_MEDICINE",
            f"id={luot_kham_id} maSo={ma_so}",
        )
        conn.commit()
        return visit_dto
    except Exception:
        conn.rollback()
        raise
    finally:
        conn.close()


def get_patient_history(
    benh_nhan_id: Optional[int] = None,
    ma_benh_nhan: Optional[str] = None,
) -> dict[str, Any]:
    clean_ma_bn = (ma_benh_nhan or "").strip() or None
    if benh_nhan_id is None and clean_ma_bn is None:
        raise ClinicError("BAD_REQUEST", "Cần cung cấp benhNhanId hoặc maBenhNhan")

    conn = get_connection()
    try:
        cur = conn.cursor()
        if benh_nhan_id is not None:
            cur.execute(
                """
                SELECT BenhNhanId, MaBenhNhan, HoTen, SoDienThoai, NamSinh
                FROM dbo.BenhNhan
                WHERE BenhNhanId = ?
                """,
                (int(benh_nhan_id),),
            )
        else:
            cur.execute(
                """
                SELECT BenhNhanId, MaBenhNhan, HoTen, SoDienThoai, NamSinh
                FROM dbo.BenhNhan
                WHERE MaBenhNhan = ?
                """,
                (clean_ma_bn,),
            )

        p_row = cur.fetchone()
        if p_row is None:
            raise ClinicError("NOT_FOUND", "Không tìm thấy bệnh nhân")

        patient_dto: dict[str, Any] = {
            "benhNhanId": int(p_row[0]),
            "maBenhNhan": p_row[1],
            "hoTen": p_row[2],
            "soDienThoai": p_row[3],
            "namSinh": int(p_row[4]) if p_row[4] is not None else None,
        }
        pid = patient_dto["benhNhanId"]

        cur.execute(
            """
            SELECT LuotKhamId, MaSoThuTu, SoThuTuToanCuc, TrangThai, DangKyLuc
            FROM dbo.LuotKham
            WHERE BenhNhanId = ?
            ORDER BY DangKyLuc DESC, LuotKhamId DESC
            """,
            (pid,),
        )
        visit_rows = cur.fetchall()

        cur.execute(
            """
            SELECT
                t.ToaThuocId, t.LuotKhamId, t.NoiDungToa, t.ChiDinhTaiKham,
                t.DaThucHienTaiKham, t.NgayTaiKham, t.DaPhatThuoc, t.TaoLuc
            FROM dbo.ToaThuoc t
            INNER JOIN dbo.LuotKham l ON l.LuotKhamId = t.LuotKhamId
            WHERE l.BenhNhanId = ?
            """,
            (pid,),
        )
        prescriptions_by_visit: dict[int, dict[str, Any]] = {}
        for t_row in cur.fetchall():
            prescriptions_by_visit[int(t_row[1])] = {
                "toaThuocId": int(t_row[0]),
                "noiDungToa": t_row[2],
                "chiDinhTaiKham": t_row[3],
                "daThucHienTaiKham": bool(t_row[4]),
                "ngayTaiKham": _iso(t_row[5]),
                "daPhatThuoc": bool(t_row[6]),
                "taoLuc": _iso(t_row[7]),
            }

        cur.execute(
            """
            SELECT
                k.KetQuaId, k.LuotKhamId, k.LoaiKetQua, k.MoTa,
                k.TenFileGoc, k.DuongDanServer, k.Sha256, k.KichThuocBytes, k.TaoLuc
            FROM dbo.KetQuaCanLamSang k
            INNER JOIN dbo.LuotKham l ON l.LuotKhamId = k.LuotKhamId
            WHERE l.BenhNhanId = ?
            ORDER BY k.TaoLuc DESC, k.KetQuaId DESC
            """,
            (pid,),
        )
        results_by_visit: dict[int, list[dict[str, Any]]] = {}
        for k_row in cur.fetchall():
            visit_id = int(k_row[1])
            results_by_visit.setdefault(visit_id, []).append(
                {
                    "ketQuaId": int(k_row[0]),
                    "loaiKetQua": k_row[2],
                    "moTa": k_row[3],
                    "tenFileGoc": k_row[4],
                    "duongDanServer": k_row[5],
                    "sha256": k_row[6].strip().lower() if k_row[6] else None,
                    "kichThuocBytes": int(k_row[7]) if k_row[7] is not None else None,
                    "taoLuc": _iso(k_row[8]),
                }
            )

        history_visits: list[dict[str, Any]] = []
        for v_row in visit_rows:
            vid = int(v_row[0])
            history_visits.append(
                {
                    "luotKhamId": vid,
                    "maSoThuTu": v_row[1],
                    "soThuTuToanCuc": int(v_row[2]),
                    "trangThai": v_row[3],
                    "dangKyLuc": _iso(v_row[4]),
                    "prescription": prescriptions_by_visit.get(vid),
                    "results": results_by_visit.get(vid, []),
                }
            )

        conn.commit()
        return {
            "patient": patient_dto,
            "visits": history_visits,
        }
    except Exception:
        conn.rollback()
        raise
    finally:
        conn.close()


def _resolve_server_file(stored_path: str) -> Optional[str]:
    candidates: list[str] = []
    if os.path.isabs(stored_path):
        candidates.append(stored_path)
    else:
        candidates.append(os.path.join(config.BASE_DIR, stored_path))
        candidates.append(os.path.join(config.UPLOAD_DIR, os.path.basename(stored_path)))

    for path in candidates:
        if os.path.isfile(path):
            return path
    return None


def get_result_file(ket_qua_id: int) -> dict[str, Any]:
    conn = get_connection()
    try:
        cur = conn.cursor()
        cur.execute(
            """
            SELECT TenFileGoc, DuongDanServer, Sha256
            FROM dbo.KetQuaCanLamSang
            WHERE KetQuaId = ?
            """,
            (int(ket_qua_id),),
        )
        row = cur.fetchone()
        conn.commit()
    except Exception:
        conn.rollback()
        raise
    finally:
        conn.close()

    if row is None or not row[1]:
        raise ClinicError("NOT_FOUND", f"Không có tệp đính kèm cho ketQuaId={ket_qua_id}")

    ten_file_goc = row[0] or os.path.basename(str(row[1]))
    stored_path = str(row[1])
    db_sha256 = row[2].strip().lower() if row[2] else None

    resolved_path = _resolve_server_file(stored_path)
    if resolved_path is None:
        raise ClinicError("NOT_FOUND", f"Tệp trên server không tồn tại: {stored_path}")

    with open(resolved_path, "rb") as f:
        raw_bytes = f.read()

    actual_sha256 = hashlib.sha256(raw_bytes).hexdigest().lower()
    if db_sha256 and actual_sha256 != db_sha256:
        raise ClinicError(
            "HASH_MISMATCH",
            f"SHA-256 tệp trên đĩa không khớp DB (db={db_sha256}, actual={actual_sha256})",
        )

    return {
        "ketQuaId": int(ket_qua_id),
        "fileName": ten_file_goc,
        "sha256": actual_sha256,
        "fileSize": len(raw_bytes),
        "contentBase64": base64.b64encode(raw_bytes).decode("ascii"),
    }


def get_summary() -> dict[str, Any]:
    conn = get_connection()
    try:
        cur = conn.cursor()
        cur.execute(
            """
            SELECT TrangThai, COUNT(*)
            FROM dbo.LuotKham
            GROUP BY TrangThai
            """
        )
        by_status: dict[str, int] = {}
        total_visits = 0
        for row in cur.fetchall():
            status = str(row[0])
            count = int(row[1])
            by_status[status] = count
            total_visits += count

        cur.execute(
            """
            SELECT COUNT(*)
            FROM dbo.LuotKham l
            LEFT JOIN dbo.ToaThuoc t ON t.LuotKhamId = l.LuotKhamId
            WHERE (l.TrangThai IN ('CHO_THUOC', 'MOI_LAY_THUOC', 'HOAN_TAT') AND t.ToaThuocId IS NULL)
               OR (l.TrangThai = 'HOAN_TAT' AND ISNULL(t.DaPhatThuoc, 0) = 0)
            """
        )
        invalid_count = int(cur.fetchone()[0])

        conn.commit()
        return {
            "totalVisits": total_visits,
            "byStatus": by_status,
            "invalidCount": invalid_count,
        }
    except Exception:
        conn.rollback()
        raise
    finally:
        conn.close()
