-- =====================================================================
-- reset_demo.sql — Xóa sạch dữ liệu demo, reset bộ đếm và nạp lại 3 BN mẫu
-- Thứ tự xóa theo khóa ngoại:
--   NhatKy -> MaDaXuLy -> KetQuaCanLamSang -> ToaThuoc -> LuotKham -> BenhNhan
-- =====================================================================

USE [LabExam_DB];
GO

SET NOCOUNT ON;
SET XACT_ABORT ON;

BEGIN TRANSACTION;

-- 1. Xóa đúng thứ tự khóa ngoại
DELETE FROM dbo.NhatKy;
DELETE FROM dbo.MaDaXuLy;
DELETE FROM dbo.KetQuaCanLamSang;
DELETE FROM dbo.ToaThuoc;
DELETE FROM dbo.LuotKham;
DELETE FROM dbo.BenhNhan;

-- 2. Reset các cột IDENTITY về 0 (dòng kế tiếp sẽ là 1)
DBCC CHECKIDENT (N'dbo.NhatKy', RESEED, 0);
DBCC CHECKIDENT (N'dbo.KetQuaCanLamSang', RESEED, 0);
DBCC CHECKIDENT (N'dbo.ToaThuoc', RESEED, 0);
DBCC CHECKIDENT (N'dbo.LuotKham', RESEED, 0);
DBCC CHECKIDENT (N'dbo.BenhNhan', RESEED, 0);

-- 3. Reset bộ đếm dbo.BoDemSo
UPDATE dbo.BoDemSo SET GiaTri = 0 WHERE TenBoDem = N'GLOBAL_SEQ';
UPDATE dbo.BoDemSo SET GiaTri = 0 WHERE TenBoDem = N'APPT_SEQ';
UPDATE dbo.BoDemSo SET GiaTri = 0 WHERE TenBoDem = N'WALKIN_SEQ';
UPDATE dbo.BoDemSo SET GiaTri = 0 WHERE TenBoDem = N'SUBQUEUE_SEQ';
UPDATE dbo.BoDemSo SET GiaTri = 0 WHERE TenBoDem = N'CYCLE_IDX';
UPDATE dbo.BoDemSo SET GiaTri = 3 WHERE TenBoDem = N'PATIENT_SEQ';

IF NOT EXISTS (SELECT 1 FROM dbo.BoDemSo WHERE TenBoDem = N'GLOBAL_SEQ')
    INSERT INTO dbo.BoDemSo (TenBoDem, GiaTri) VALUES (N'GLOBAL_SEQ', 0);
IF NOT EXISTS (SELECT 1 FROM dbo.BoDemSo WHERE TenBoDem = N'APPT_SEQ')
    INSERT INTO dbo.BoDemSo (TenBoDem, GiaTri) VALUES (N'APPT_SEQ', 0);
IF NOT EXISTS (SELECT 1 FROM dbo.BoDemSo WHERE TenBoDem = N'WALKIN_SEQ')
    INSERT INTO dbo.BoDemSo (TenBoDem, GiaTri) VALUES (N'WALKIN_SEQ', 0);
IF NOT EXISTS (SELECT 1 FROM dbo.BoDemSo WHERE TenBoDem = N'SUBQUEUE_SEQ')
    INSERT INTO dbo.BoDemSo (TenBoDem, GiaTri) VALUES (N'SUBQUEUE_SEQ', 0);
IF NOT EXISTS (SELECT 1 FROM dbo.BoDemSo WHERE TenBoDem = N'CYCLE_IDX')
    INSERT INTO dbo.BoDemSo (TenBoDem, GiaTri) VALUES (N'CYCLE_IDX', 0);
IF NOT EXISTS (SELECT 1 FROM dbo.BoDemSo WHERE TenBoDem = N'PATIENT_SEQ')
    INSERT INTO dbo.BoDemSo (TenBoDem, GiaTri) VALUES (N'PATIENT_SEQ', 3);

-- 4. Nạp lại 3 bệnh nhân mẫu (phục vụ D3 & D6)
INSERT INTO dbo.BenhNhan (MaBenhNhan, HoTen, SoDienThoai, NamSinh)
VALUES
    (N'BN-0001', N'Lê Văn A',     N'0901000001', 1995),
    (N'BN-0002', N'Nguyễn Thị B', N'0901000002', 1992),
    (N'BN-0003', N'Trần Văn C',   N'0901000003', 1988);

DECLARE @Bn2Id INT = (SELECT BenhNhanId FROM dbo.BenhNhan WHERE MaBenhNhan = N'BN-0002');
DECLARE @Bn3Id INT = (SELECT BenhNhanId FROM dbo.BenhNhan WHERE MaBenhNhan = N'BN-0003');
DECLARE @OldVisitB INT;
DECLARE @OldVisitC INT;

-- Lượt khám mẫu cũ của BN-0002 (SoThuTuToanCuc = -1)
INSERT INTO dbo.LuotKham
(
    BenhNhanId, MaSoThuTu, SoThuTuToanCuc, CoLichHen, LoaiHang,
    ThuTuTrongNhom, TrangThai, DaDoThinhLuc, DaNoiSoi, TuChiDinhCu,
    DangKyLuc, CapNhatLuc, KetThucLuc
)
VALUES
(
    @Bn2Id, N'H-901', -1, 1, N'APPT',
    -1, N'HOAN_TAT', 1, 1, NULL,
    DATEADD(DAY, -14, SYSUTCDATETIME()),
    DATEADD(DAY, -14, SYSUTCDATETIME()),
    DATEADD(DAY, -14, SYSUTCDATETIME())
);
SET @OldVisitB = SCOPE_IDENTITY();

INSERT INTO dbo.ToaThuoc
(
    LuotKhamId, NoiDungToa, ChiDinhTaiKham, DaThucHienTaiKham,
    NgayTaiKham, DaPhatThuoc, PhatThuocLuc, TaoLuc
)
VALUES
(
    @OldVisitB,
    N'Kháng sinh Cefuroxime 500mg (10 viên, sáng/tối) + Xịt mũi nước muối biển. Tái khám nội soi kiểm tra lại niêm mạc mũi họng.',
    N'P3',
    0,
    CAST(GETDATE() AS DATE),
    1,
    DATEADD(DAY, -14, SYSUTCDATETIME()),
    DATEADD(DAY, -14, SYSUTCDATETIME())
);

INSERT INTO dbo.KetQuaCanLamSang
(
    LuotKhamId, LoaiKetQua, MoTa, TenFileGoc, DuongDanServer,
    Sha256, KichThuocBytes, TaoLuc
)
VALUES
(
    @OldVisitB,
    N'ENDOSCOPY',
    N'[Mẫu lịch sử] Nội soi mũi họng lần trước (cách đây 14 ngày): niêm mạc họng sung huyết nhẹ, không có polyp.',
    NULL, NULL, NULL, NULL,
    DATEADD(DAY, -14, SYSUTCDATETIME())
),
(
    @OldVisitB,
    N'AUDIOMETRY',
    N'[Mẫu lịch sử] Đo thính lực lần trước (cách đây 14 ngày): thính lực đồ hai tai trong giới hạn bình thường (PTA trái 15dB, phải 15dB).',
    NULL, NULL, NULL, NULL,
    DATEADD(DAY, -14, SYSUTCDATETIME())
);

-- Lượt khám mẫu cũ của BN-0003 (SoThuTuToanCuc = -2)
INSERT INTO dbo.LuotKham
(
    BenhNhanId, MaSoThuTu, SoThuTuToanCuc, CoLichHen, LoaiHang,
    ThuTuTrongNhom, TrangThai, DaDoThinhLuc, DaNoiSoi, TuChiDinhCu,
    DangKyLuc, CapNhatLuc, KetThucLuc
)
VALUES
(
    @Bn3Id, N'V-902', -2, 0, N'WALKIN',
    -2, N'HOAN_TAT', 0, 0, NULL,
    DATEADD(DAY, -30, SYSUTCDATETIME()),
    DATEADD(DAY, -30, SYSUTCDATETIME()),
    DATEADD(DAY, -30, SYSUTCDATETIME())
);
SET @OldVisitC = SCOPE_IDENTITY();

INSERT INTO dbo.ToaThuoc
(
    LuotKhamId, NoiDungToa, ChiDinhTaiKham, DaThucHienTaiKham,
    NgayTaiKham, DaPhatThuoc, PhatThuocLuc, TaoLuc
)
VALUES
(
    @OldVisitC,
    N'Paracetamol 500mg khi đau/sốt + Vitamin C 500mg (1 viên/ngày). Không có chỉ định tái khám P2/P3.',
    NULL,
    0,
    NULL,
    1,
    DATEADD(DAY, -30, SYSUTCDATETIME()),
    DATEADD(DAY, -30, SYSUTCDATETIME())
);

COMMIT TRANSACTION;
GO

-- Hiển thị kiểm tra sau khi reset
SELECT N'BoDemSo' AS Bang, TenBoDem, GiaTri FROM dbo.BoDemSo ORDER BY TenBoDem;
SELECT N'BenhNhan' AS Bang, BenhNhanId, MaBenhNhan, HoTen FROM dbo.BenhNhan ORDER BY BenhNhanId;
SELECT N'LuotKham' AS Bang, LuotKhamId, BenhNhanId, MaSoThuTu, SoThuTuToanCuc, TrangThai FROM dbo.LuotKham ORDER BY SoThuTuToanCuc;
GO
