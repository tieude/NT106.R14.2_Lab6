-- =====================================================================
-- seed_d4_20bn.sql — Nạp nhanh 20 lượt khám rải đủ 6 trạng thái của D4:
--   1. CHO_P1       (6 BN: 4 APPT, 2 WALKIN)
--   2. DANG_KHAM_P1 (1 BN: 1 APPT — phòng 1 có 1 bác sĩ)
--   3. CHO_P2       (3 BN)
--   4. CHO_P3       (3 BN)
--   5. QUAY_LAI_P1  (4 BN: LoaiHang = 'RETURN', đã làm P2/P3)
--   6. CHO_THUOC    (3 BN: kèm ToaThuoc chưa phát thuốc)
-- Tổng: 6 + 1 + 3 + 3 + 4 + 3 = 20 lượt khám (SoThuTuToanCuc = 1..20)
-- Chạy lại nhiều lần vẫn ra đúng 20 lượt demo và giữ nguyên 3 BN mẫu (-1, -2).
-- =====================================================================

USE [LabExam_DB];
GO

SET NOCOUNT ON;
SET XACT_ABORT ON;

BEGIN TRANSACTION;

-- 1. Dọn dữ liệu demo cũ (giữ nguyên 3 BN mẫu BN-0001..BN-0003 và lượt khám âm -1, -2)
DELETE kq
FROM dbo.KetQuaCanLamSang kq
JOIN dbo.LuotKham lk ON lk.LuotKhamId = kq.LuotKhamId
WHERE lk.SoThuTuToanCuc > 0;

DELETE tt
FROM dbo.ToaThuoc tt
JOIN dbo.LuotKham lk ON lk.LuotKhamId = tt.LuotKhamId
WHERE lk.SoThuTuToanCuc > 0;

DELETE FROM dbo.LuotKham WHERE SoThuTuToanCuc > 0;
DELETE FROM dbo.MaDaXuLy;
DELETE FROM dbo.NhatKy;
DELETE FROM dbo.BenhNhan WHERE MaBenhNhan LIKE N'BN-D4-%';

-- 2. Tạo 20 bệnh nhân phục vụ D4 (BN-D4-01 .. BN-D4-20)
INSERT INTO dbo.BenhNhan (MaBenhNhan, HoTen, SoDienThoai, NamSinh)
VALUES
    (N'BN-D4-01', N'Bệnh nhân D4 - 01', N'0910000001', 1990),
    (N'BN-D4-02', N'Bệnh nhân D4 - 02', N'0910000002', 1991),
    (N'BN-D4-03', N'Bệnh nhân D4 - 03', N'0910000003', 1992),
    (N'BN-D4-04', N'Bệnh nhân D4 - 04', N'0910000004', 1993),
    (N'BN-D4-05', N'Bệnh nhân D4 - 05', N'0910000005', 1994),
    (N'BN-D4-06', N'Bệnh nhân D4 - 06', N'0910000006', 1995),
    (N'BN-D4-07', N'Bệnh nhân D4 - 07', N'0910000007', 1989),
    (N'BN-D4-08', N'Bệnh nhân D4 - 08', N'0910000008', 1988),
    (N'BN-D4-09', N'Bệnh nhân D4 - 09', N'0910000009', 1987),
    (N'BN-D4-10', N'Bệnh nhân D4 - 10', N'0910000010', 1986),
    (N'BN-D4-11', N'Bệnh nhân D4 - 11', N'0910000011', 1996),
    (N'BN-D4-12', N'Bệnh nhân D4 - 12', N'0910000012', 1997),
    (N'BN-D4-13', N'Bệnh nhân D4 - 13', N'0910000013', 1998),
    (N'BN-D4-14', N'Bệnh nhân D4 - 14', N'0910000014', 1999),
    (N'BN-D4-15', N'Bệnh nhân D4 - 15', N'0910000015', 2000),
    (N'BN-D4-16', N'Bệnh nhân D4 - 16', N'0910000016', 1985),
    (N'BN-D4-17', N'Bệnh nhân D4 - 17', N'0910000017', 1984),
    (N'BN-D4-18', N'Bệnh nhân D4 - 18', N'0910000018', 1983),
    (N'BN-D4-19', N'Bệnh nhân D4 - 19', N'0910000019', 1982),
    (N'BN-D4-20', N'Bệnh nhân D4 - 20', N'0910000020', 1981);

-- 3. Nạp 20 lượt khám rải đủ 6 trạng thái của D4
-- Dùng bảng tạm để giữ chính xác SoThuTuToanCuc, MaSoThuTu, LoaiHang, ThuTuTrongNhom
DECLARE @Data TABLE
(
    MaBenhNhan     NVARCHAR(30),
    MaSoThuTu      NVARCHAR(20),
    SoThuTuToanCuc INT,
    CoLichHen      BIT,
    LoaiHang       NVARCHAR(16),
    ThuTuTrongNhom BIGINT,
    TrangThai      NVARCHAR(20),
    DaDoThinhLuc   BIT,
    DaNoiSoi       BIT
);

INSERT INTO @Data VALUES
    -- CHO_P1 (6 BN: 4 APPT + 2 WALKIN)
    (N'BN-D4-01', N'H-001',  1, 1, N'APPT',    1, N'CHO_P1',       0, 0),
    (N'BN-D4-02', N'H-002',  2, 1, N'APPT',    2, N'CHO_P1',       0, 0),
    (N'BN-D4-03', N'V-001',  3, 0, N'WALKIN',  3, N'CHO_P1',       0, 0),
    (N'BN-D4-04', N'H-003',  4, 1, N'APPT',    4, N'CHO_P1',       0, 0),
    (N'BN-D4-05', N'V-002',  5, 0, N'WALKIN',  5, N'CHO_P1',       0, 0),
    (N'BN-D4-06', N'H-004',  6, 1, N'APPT',    6, N'CHO_P1',       0, 0),
    -- DANG_KHAM_P1 (1 BN)
    (N'BN-D4-07', N'H-005',  7, 1, N'APPT',    7, N'DANG_KHAM_P1', 0, 0),
    -- CHO_P2 (3 BN)
    (N'BN-D4-08', N'H-006',  8, 1, N'APPT',    8, N'CHO_P2',       0, 0),
    (N'BN-D4-09', N'V-003',  9, 0, N'WALKIN',  9, N'CHO_P2',       0, 0),
    (N'BN-D4-10', N'H-007', 10, 1, N'APPT',   10, N'CHO_P2',       0, 0),
    -- CHO_P3 (3 BN)
    (N'BN-D4-11', N'H-008', 11, 1, N'APPT',   11, N'CHO_P3',       0, 0),
    (N'BN-D4-12', N'V-004', 12, 0, N'WALKIN', 12, N'CHO_P3',       0, 0),
    (N'BN-D4-13', N'H-009', 13, 1, N'APPT',   13, N'CHO_P3',       0, 0),
    -- QUAY_LAI_P1 (4 BN: đã hoàn tất P2 hoặc P3, đứng ở hàng RETURN)
    (N'BN-D4-14', N'H-010', 14, 1, N'RETURN', 14, N'QUAY_LAI_P1',  1, 0),
    (N'BN-D4-15', N'V-005', 15, 0, N'RETURN', 15, N'QUAY_LAI_P1',  0, 1),
    (N'BN-D4-16', N'H-011', 16, 1, N'RETURN', 16, N'QUAY_LAI_P1',  1, 0),
    (N'BN-D4-17', N'V-006', 17, 0, N'RETURN', 17, N'QUAY_LAI_P1',  0, 1),
    -- CHO_THUOC (3 BN: đã ra toa, chờ quầy thuốc)
    (N'BN-D4-18', N'H-012', 18, 1, N'APPT',   18, N'CHO_THUOC',    1, 0),
    (N'BN-D4-19', N'V-007', 19, 0, N'WALKIN', 19, N'CHO_THUOC',    0, 1),
    (N'BN-D4-20', N'H-013', 20, 1, N'APPT',   20, N'CHO_THUOC',    0, 0);

INSERT INTO dbo.LuotKham
(
    BenhNhanId, MaSoThuTu, SoThuTuToanCuc, CoLichHen, LoaiHang,
    ThuTuTrongNhom, TrangThai, DaDoThinhLuc, DaNoiSoi, TuChiDinhCu,
    DangKyLuc, CapNhatLuc, KetThucLuc
)
SELECT
    bn.BenhNhanId, d.MaSoThuTu, d.SoThuTuToanCuc, d.CoLichHen, d.LoaiHang,
    d.ThuTuTrongNhom, d.TrangThai, d.DaDoThinhLuc, d.DaNoiSoi, NULL,
    DATEADD(MINUTE, -(25 - d.SoThuTuToanCuc), SYSUTCDATETIME()),
    DATEADD(MINUTE, -(25 - d.SoThuTuToanCuc), SYSUTCDATETIME()),
    NULL
FROM @Data d
JOIN dbo.BenhNhan bn ON bn.MaBenhNhan = d.MaBenhNhan
ORDER BY d.SoThuTuToanCuc;

-- 4. Bổ sung kết quả cận lâm sàng mẫu (không có file) cho các BN QUAY_LAI_P1 & CHO_THUOC đã làm P2/P3
INSERT INTO dbo.KetQuaCanLamSang (LuotKhamId, LoaiKetQua, MoTa, TenFileGoc, DuongDanServer, Sha256, KichThuocBytes)
SELECT
    lk.LuotKhamId,
    CASE WHEN lk.DaDoThinhLuc = 1 THEN N'AUDIOMETRY' ELSE N'ENDOSCOPY' END,
    CASE WHEN lk.DaDoThinhLuc = 1
         THEN N'[D4 mẫu] Đã đo thính lực, chờ quay lại P1/lấy thuốc.'
         ELSE N'[D4 mẫu] Đã nội soi, chờ quay lại P1/lấy thuốc.'
    END,
    NULL, NULL, NULL, NULL
FROM dbo.LuotKham lk
WHERE lk.SoThuTuToanCuc > 0
  AND lk.TrangThai IN (N'QUAY_LAI_P1', N'CHO_THUOC')
  AND (lk.DaDoThinhLuc = 1 OR lk.DaNoiSoi = 1);

-- 5. Bổ sung ToaThuoc (chưa phát thuốc) cho 3 BN CHO_THUOC
INSERT INTO dbo.ToaThuoc (LuotKhamId, NoiDungToa, ChiDinhTaiKham, DaThucHienTaiKham, NgayTaiKham, DaPhatThuoc)
SELECT
    lk.LuotKhamId,
    N'[D4 mẫu] Toa thuốc thử nghiệm cho ' + lk.MaSoThuTu + N'.',
    NULL, 0, NULL, 0
FROM dbo.LuotKham lk
WHERE lk.SoThuTuToanCuc > 0
  AND lk.TrangThai = N'CHO_THUOC';

-- 6. Đồng bộ bộ đếm dbo.BoDemSo (APPT_SEQ=13, WALKIN_SEQ=7, GLOBAL_SEQ=20, SUBQUEUE_SEQ=20, CYCLE_IDX=0, PATIENT_SEQ=23)
UPDATE dbo.BoDemSo SET GiaTri = 20 WHERE TenBoDem = N'GLOBAL_SEQ';
UPDATE dbo.BoDemSo SET GiaTri = 13 WHERE TenBoDem = N'APPT_SEQ';
UPDATE dbo.BoDemSo SET GiaTri = 7  WHERE TenBoDem = N'WALKIN_SEQ';
UPDATE dbo.BoDemSo SET GiaTri = 20 WHERE TenBoDem = N'SUBQUEUE_SEQ';
UPDATE dbo.BoDemSo SET GiaTri = 0  WHERE TenBoDem = N'CYCLE_IDX';
UPDATE dbo.BoDemSo SET GiaTri = 23 WHERE TenBoDem = N'PATIENT_SEQ';

COMMIT TRANSACTION;
GO

-- Kiểm tra phân bổ 6 trạng thái của D4
SELECT TrangThai, COUNT(*) AS SoLuong
FROM dbo.LuotKham
WHERE SoThuTuToanCuc > 0
GROUP BY TrangThai
ORDER BY TrangThai;

SELECT TenBoDem, GiaTri
FROM dbo.BoDemSo
ORDER BY TenBoDem;
GO
