-- =====================================================================
-- init_db.sql — Khởi tạo CSDL SQL Server cục bộ cho Đề B (Phòng khám TMH)
-- Chạy lại nhiều lần không lỗi (idempotent), dùng Windows Authentication.
-- =====================================================================

IF DB_ID(N'LabExam_DB') IS NULL
BEGIN
    CREATE DATABASE [LabExam_DB];
END
GO

USE [LabExam_DB];
GO

-- 1. dbo.BoDemSo: bộ đếm nguyên tử (dùng WITH (UPDLOCK, HOLDLOCK))
IF OBJECT_ID(N'dbo.BoDemSo', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.BoDemSo
    (
        TenBoDem NVARCHAR(32) NOT NULL
            CONSTRAINT PK_BoDemSo PRIMARY KEY,
        GiaTri   BIGINT       NOT NULL
    );
END
GO

-- 2. dbo.BenhNhan
IF OBJECT_ID(N'dbo.BenhNhan', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.BenhNhan
    (
        BenhNhanId  INT           IDENTITY(1,1) NOT NULL
            CONSTRAINT PK_BenhNhan PRIMARY KEY,
        MaBenhNhan  NVARCHAR(30)  NOT NULL
            CONSTRAINT UQ_BenhNhan_MaBenhNhan UNIQUE,
        HoTen       NVARCHAR(100) NOT NULL,
        SoDienThoai NVARCHAR(20)  NULL,
        NamSinh     INT           NULL,
        TaoLuc      DATETIME2     NOT NULL
            CONSTRAINT DF_BenhNhan_TaoLuc DEFAULT (SYSUTCDATETIME())
    );
END
GO

-- 3. dbo.LuotKham
IF OBJECT_ID(N'dbo.LuotKham', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.LuotKham
    (
        LuotKhamId     INT          IDENTITY(1,1) NOT NULL
            CONSTRAINT PK_LuotKham PRIMARY KEY,
        BenhNhanId     INT          NOT NULL
            CONSTRAINT FK_LuotKham_BenhNhan REFERENCES dbo.BenhNhan(BenhNhanId),
        MaSoThuTu      NVARCHAR(20) NOT NULL
            CONSTRAINT UQ_LuotKham_MaSoThuTu UNIQUE,
        SoThuTuToanCuc INT          NOT NULL
            CONSTRAINT UQ_LuotKham_SoThuTuToanCuc UNIQUE,
        CoLichHen      BIT          NOT NULL,
        LoaiHang       NVARCHAR(16) NOT NULL
            CONSTRAINT CK_LuotKham_LoaiHang CHECK (LoaiHang IN (N'APPT', N'WALKIN', N'RETURN')),
        ThuTuTrongNhom BIGINT       NOT NULL,
        TrangThai      NVARCHAR(20) NOT NULL
            CONSTRAINT CK_LuotKham_TrangThai CHECK (
                TrangThai IN (
                    N'CHO_P1', N'DANG_KHAM_P1',
                    N'CHO_P2', N'DANG_KHAM_P2',
                    N'CHO_P3', N'DANG_KHAM_P3',
                    N'QUAY_LAI_P1',
                    N'CHO_THUOC', N'MOI_LAY_THUOC',
                    N'HOAN_TAT'
                )
            ),
        DaDoThinhLuc   BIT          NOT NULL
            CONSTRAINT DF_LuotKham_DaDoThinhLuc DEFAULT (0),
        DaNoiSoi       BIT          NOT NULL
            CONSTRAINT DF_LuotKham_DaNoiSoi DEFAULT (0),
        TuChiDinhCu    NVARCHAR(10) NULL
            CONSTRAINT CK_LuotKham_TuChiDinhCu CHECK (TuChiDinhCu IS NULL OR TuChiDinhCu IN (N'P2', N'P3')),
        DangKyLuc      DATETIME2    NOT NULL
            CONSTRAINT DF_LuotKham_DangKyLuc DEFAULT (SYSUTCDATETIME()),
        CapNhatLuc     DATETIME2    NOT NULL
            CONSTRAINT DF_LuotKham_CapNhatLuc DEFAULT (SYSUTCDATETIME()),
        KetThucLuc     DATETIME2    NULL
    );
END
GO

IF NOT EXISTS (
    SELECT 1 FROM sys.indexes
    WHERE name = N'IX_LuotKham_TrangThai_LoaiHang_ThuTu'
      AND object_id = OBJECT_ID(N'dbo.LuotKham')
)
BEGIN
    CREATE INDEX IX_LuotKham_TrangThai_LoaiHang_ThuTu
        ON dbo.LuotKham (TrangThai, LoaiHang, ThuTuTrongNhom, LuotKhamId);
END
GO

IF NOT EXISTS (
    SELECT 1 FROM sys.indexes
    WHERE name = N'IX_LuotKham_BenhNhanId'
      AND object_id = OBJECT_ID(N'dbo.LuotKham')
)
BEGIN
    CREATE INDEX IX_LuotKham_BenhNhanId
        ON dbo.LuotKham (BenhNhanId);
END
GO

-- 4. dbo.ToaThuoc
IF OBJECT_ID(N'dbo.ToaThuoc', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.ToaThuoc
    (
        ToaThuocId        INT            IDENTITY(1,1) NOT NULL
            CONSTRAINT PK_ToaThuoc PRIMARY KEY,
        LuotKhamId        INT            NOT NULL
            CONSTRAINT UQ_ToaThuoc_LuotKhamId UNIQUE
            CONSTRAINT FK_ToaThuoc_LuotKham REFERENCES dbo.LuotKham(LuotKhamId),
        NoiDungToa        NVARCHAR(1000) NOT NULL,
        ChiDinhTaiKham    NVARCHAR(10)   NULL
            CONSTRAINT CK_ToaThuoc_ChiDinhTaiKham CHECK (ChiDinhTaiKham IS NULL OR ChiDinhTaiKham IN (N'P2', N'P3')),
        DaThucHienTaiKham BIT            NOT NULL
            CONSTRAINT DF_ToaThuoc_DaThucHienTaiKham DEFAULT (0),
        NgayTaiKham       DATE           NULL,
        DaPhatThuoc       BIT            NOT NULL
            CONSTRAINT DF_ToaThuoc_DaPhatThuoc DEFAULT (0),
        PhatThuocLuc      DATETIME2      NULL,
        TaoLuc            DATETIME2      NOT NULL
            CONSTRAINT DF_ToaThuoc_TaoLuc DEFAULT (SYSUTCDATETIME())
    );
END
GO

-- 5. dbo.KetQuaCanLamSang
IF OBJECT_ID(N'dbo.KetQuaCanLamSang', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.KetQuaCanLamSang
    (
        KetQuaId       INT            IDENTITY(1,1) NOT NULL
            CONSTRAINT PK_KetQuaCanLamSang PRIMARY KEY,
        LuotKhamId     INT            NOT NULL
            CONSTRAINT FK_KetQuaCanLamSang_LuotKham REFERENCES dbo.LuotKham(LuotKhamId),
        LoaiKetQua     NVARCHAR(20)   NOT NULL
            CONSTRAINT CK_KetQuaCanLamSang_LoaiKetQua CHECK (LoaiKetQua IN (N'AUDIOMETRY', N'ENDOSCOPY')),
        MoTa           NVARCHAR(1000) NULL,
        TenFileGoc     NVARCHAR(255)  NULL,
        DuongDanServer NVARCHAR(500)  NULL,
        Sha256         CHAR(64)       NULL,
        KichThuocBytes BIGINT         NULL,
        TaoLuc         DATETIME2      NOT NULL
            CONSTRAINT DF_KetQuaCanLamSang_TaoLuc DEFAULT (SYSUTCDATETIME())
    );
END
GO

IF NOT EXISTS (
    SELECT 1 FROM sys.indexes
    WHERE name = N'IX_KetQuaCanLamSang_LuotKhamId'
      AND object_id = OBJECT_ID(N'dbo.KetQuaCanLamSang')
)
BEGIN
    CREATE INDEX IX_KetQuaCanLamSang_LuotKhamId
        ON dbo.KetQuaCanLamSang (LuotKhamId);
END
GO

-- 6. dbo.MaDaXuLy (idempotency chống nhân đôi D5)
IF OBJECT_ID(N'dbo.MaDaXuLy', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.MaDaXuLy
    (
        OpId       NVARCHAR(64)  NOT NULL
            CONSTRAINT PK_MaDaXuLy PRIMARY KEY,
        LoaiLenh   NVARCHAR(40)  NOT NULL,
        KetQuaJson NVARCHAR(MAX) NOT NULL,
        TaoLuc     DATETIME2     NOT NULL
            CONSTRAINT DF_MaDaXuLy_TaoLuc DEFAULT (SYSUTCDATETIME())
    );
END
GO

-- 7. dbo.NhatKy
IF OBJECT_ID(N'dbo.NhatKy', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.NhatKy
    (
        LogId    BIGINT        IDENTITY(1,1) NOT NULL
            CONSTRAINT PK_NhatKy PRIMARY KEY,
        ClientId NVARCHAR(64)  NOT NULL,
        HanhDong NVARCHAR(40)  NOT NULL,
        ChiTiet  NVARCHAR(500) NULL,
        TaoLuc   DATETIME2     NOT NULL
            CONSTRAINT DF_NhatKy_TaoLuc DEFAULT (SYSUTCDATETIME())
    );
END
GO

-- =====================================================================
-- Seed bộ đếm bắt buộc (idempotent)
-- =====================================================================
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
GO

-- =====================================================================
-- Seed 3 bệnh nhân mẫu phục vụ D3 & D6 (idempotent)
-- =====================================================================

-- BN-0001: Lê Văn A (chưa có lượt khám nào)
IF NOT EXISTS (SELECT 1 FROM dbo.BenhNhan WHERE MaBenhNhan = N'BN-0001')
BEGIN
    INSERT INTO dbo.BenhNhan (MaBenhNhan, HoTen, SoDienThoai, NamSinh)
    VALUES (N'BN-0001', N'Lê Văn A', N'0901000001', 1995);
END

-- BN-0002: Nguyễn Thị B (có chỉ định tái khám P3 treo -> D3 vào thẳng P3; có kết quả cũ -> D6)
IF NOT EXISTS (SELECT 1 FROM dbo.BenhNhan WHERE MaBenhNhan = N'BN-0002')
BEGIN
    INSERT INTO dbo.BenhNhan (MaBenhNhan, HoTen, SoDienThoai, NamSinh)
    VALUES (N'BN-0002', N'Nguyễn Thị B', N'0901000002', 1992);
END

-- BN-0003: Trần Văn C (không có chỉ định treo -> D3 vào P1)
IF NOT EXISTS (SELECT 1 FROM dbo.BenhNhan WHERE MaBenhNhan = N'BN-0003')
BEGIN
    INSERT INTO dbo.BenhNhan (MaBenhNhan, HoTen, SoDienThoai, NamSinh)
    VALUES (N'BN-0003', N'Trần Văn C', N'0901000003', 1988);
END
GO

-- Lượt khám mẫu cũ của BN-0002 (SoThuTuToanCuc = -1 để không lệch bộ đếm demo bắt đầu từ 1)
DECLARE @Bn2Id INT = (SELECT BenhNhanId FROM dbo.BenhNhan WHERE MaBenhNhan = N'BN-0002');
DECLARE @OldVisitB INT;

IF @Bn2Id IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.LuotKham WHERE MaSoThuTu = N'H-901')
BEGIN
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
END

SELECT @OldVisitB = LuotKhamId FROM dbo.LuotKham WHERE MaSoThuTu = N'H-901';

IF @OldVisitB IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.ToaThuoc WHERE LuotKhamId = @OldVisitB)
BEGIN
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
END

IF @OldVisitB IS NOT NULL AND NOT EXISTS (
    SELECT 1 FROM dbo.KetQuaCanLamSang
    WHERE LuotKhamId = @OldVisitB AND LoaiKetQua = N'ENDOSCOPY'
)
BEGIN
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
    );
END

IF @OldVisitB IS NOT NULL AND NOT EXISTS (
    SELECT 1 FROM dbo.KetQuaCanLamSang
    WHERE LuotKhamId = @OldVisitB AND LoaiKetQua = N'AUDIOMETRY'
)
BEGIN
    INSERT INTO dbo.KetQuaCanLamSang
    (
        LuotKhamId, LoaiKetQua, MoTa, TenFileGoc, DuongDanServer,
        Sha256, KichThuocBytes, TaoLuc
    )
    VALUES
    (
        @OldVisitB,
        N'AUDIOMETRY',
        N'[Mẫu lịch sử] Đo thính lực lần trước (cách đây 14 ngày): thính lực đồ hai tai trong giới hạn bình thường (PTA trái 15dB, phải 15dB).',
        NULL, NULL, NULL, NULL,
        DATEADD(DAY, -14, SYSUTCDATETIME())
    );
END
GO

-- Lượt khám mẫu cũ của BN-0003 (SoThuTuToanCuc = -2, không có chỉ định treo)
DECLARE @Bn3Id INT = (SELECT BenhNhanId FROM dbo.BenhNhan WHERE MaBenhNhan = N'BN-0003');
DECLARE @OldVisitC INT;

IF @Bn3Id IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.LuotKham WHERE MaSoThuTu = N'V-902')
BEGIN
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
END

SELECT @OldVisitC = LuotKhamId FROM dbo.LuotKham WHERE MaSoThuTu = N'V-902';

IF @OldVisitC IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.ToaThuoc WHERE LuotKhamId = @OldVisitC)
BEGIN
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
END
GO
