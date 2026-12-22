-- =====================================================================
-- tong_ket_demo.sql — Truy vấn kiểm tra & tổng kết demo (D4, D5, D6, D7)
-- =====================================================================

USE [LabExam_DB];
GO

-- 1. Kiểm tra D5: Tổng số bệnh nhân & lượt khám (chạy trước và sau khi bấm)
SELECT
    (SELECT COUNT(*) FROM dbo.BenhNhan) AS TongBenhNhan,
    (SELECT COUNT(*) FROM dbo.LuotKham WHERE SoThuTuToanCuc > 0) AS TongLuotKhamDemo,
    (SELECT COUNT(*) FROM dbo.LuotKham) AS TongLuotKhamKeCaMau,
    (SELECT GiaTri FROM dbo.BoDemSo WHERE TenBoDem = N'GLOBAL_SEQ') AS GlobalSeqHienTai,
    (SELECT GiaTri FROM dbo.BoDemSo WHERE TenBoDem = N'CYCLE_IDX') AS CycleIdxHienTai;

-- 2. Kiểm tra D5: Phát hiện trùng SoThuTuToanCuc hoặc MaSoThuTu (kỳ vọng 0 dòng)
SELECT SoThuTuToanCuc, COUNT(*) AS SoLanTrung
FROM dbo.LuotKham
GROUP BY SoThuTuToanCuc
HAVING COUNT(*) > 1;

SELECT MaSoThuTu, COUNT(*) AS SoLanTrung
FROM dbo.LuotKham
GROUP BY MaSoThuTu
HAVING COUNT(*) > 1;

-- 3. Kiểm tra D7: Thống kê lượt khám theo trạng thái (không tính dữ liệu mẫu âm nếu cần đối chiếu buổi demo)
SELECT
    TrangThai,
    COUNT(*) AS SoLuong
FROM dbo.LuotKham
WHERE SoThuTuToanCuc > 0
GROUP BY TrangThai
ORDER BY TrangThai;

-- 4. Kiểm tra D7: Đếm số lượt khám không hợp lệ / kẹt trạng thái không có đường ra
SELECT
    COUNT(*) AS SoLuotKhamKhongHopLe
FROM dbo.LuotKham
WHERE TrangThai NOT IN (
    N'CHO_P1', N'DANG_KHAM_P1',
    N'CHO_P2', N'DANG_KHAM_P2',
    N'CHO_P3', N'DANG_KHAM_P3',
    N'QUAY_LAI_P1',
    N'CHO_THUOC', N'MOI_LAY_THUOC',
    N'HOAN_TAT'
)
OR (TrangThai IN (N'CHO_THUOC', N'MOI_LAY_THUOC')
    AND NOT EXISTS (SELECT 1 FROM dbo.ToaThuoc t WHERE t.LuotKhamId = dbo.LuotKham.LuotKhamId))
OR (TrangThai = N'HOAN_TAT'
    AND SoThuTuToanCuc > 0
    AND NOT EXISTS (
        SELECT 1 FROM dbo.ToaThuoc t
        WHERE t.LuotKhamId = dbo.LuotKham.LuotKhamId AND t.DaPhatThuoc = 1
    ));

-- 5. Kiểm tra đối chiếu tổng số lượt đăng ký (D7)
SELECT
    (SELECT COUNT(*) FROM dbo.LuotKham WHERE SoThuTuToanCuc > 0) AS TongTrongBangLuotKham,
    (SELECT GiaTri FROM dbo.BoDemSo WHERE TenBoDem = N'GLOBAL_SEQ') AS TongTheoBoDemGlobalSeq,
    CASE
        WHEN (SELECT COUNT(*) FROM dbo.LuotKham WHERE SoThuTuToanCuc > 0)
           = (SELECT GiaTri FROM dbo.BoDemSo WHERE TenBoDem = N'GLOBAL_SEQ')
        THEN N'KHOP'
        ELSE N'LECH'
    END AS KetLuanDoiChieu;

-- 6. Kiểm tra D6: Danh sách file kết quả cận lâm sàng & mã SHA-256 đã lưu
SELECT
    kq.KetQuaId,
    lk.MaSoThuTu,
    bn.MaBenhNhan,
    kq.LoaiKetQua,
    kq.TenFileGoc,
    kq.DuongDanServer,
    kq.KichThuocBytes,
    kq.Sha256,
    kq.TaoLuc
FROM dbo.KetQuaCanLamSang kq
JOIN dbo.LuotKham lk ON lk.LuotKhamId = kq.LuotKhamId
JOIN dbo.BenhNhan bn ON bn.BenhNhanId = lk.BenhNhanId
ORDER BY kq.KetQuaId DESC;
GO
