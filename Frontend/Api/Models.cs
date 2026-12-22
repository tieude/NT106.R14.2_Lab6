#nullable enable
using System.Collections.Generic;

namespace Frontend.Api;

public class ApiResult<T>
{
    public bool Ok { get; set; }
    public string? ErrorCode { get; set; }
    public string? Error { get; set; }
    public T? Data { get; set; }
    public bool NetworkFailed { get; set; }
}

public class ClinicStateDto
{
    public int CycleIdx { get; set; }
    public List<VisitDto> P1Queue { get; set; } = new();
    public List<VisitDto> ActivePatients { get; set; } = new();
    public List<VisitDto> P2Queue { get; set; } = new();
    public List<VisitDto> P3Queue { get; set; } = new();
    public List<VisitDto> PharmacyQueue { get; set; } = new();
    public List<VisitDto> AllVisits { get; set; } = new();
}

public class VisitDto
{
    public int LuotKhamId { get; set; }
    public int BenhNhanId { get; set; }
    public string MaBenhNhan { get; set; } = string.Empty;
    public string HoTen { get; set; } = string.Empty;
    public string? SoDienThoai { get; set; }
    public int? NamSinh { get; set; }
    public string MaSoThuTu { get; set; } = string.Empty;
    public int SoThuTuToanCuc { get; set; }
    public bool CoLichHen { get; set; }
    public string LoaiHang { get; set; } = string.Empty;
    public string TrangThai { get; set; } = string.Empty;
    public int QueuePos { get; set; }
    public bool DaDoThinhLuc { get; set; }
    public bool DaNoiSoi { get; set; }
    public string? TuChiDinhCu { get; set; }
    public bool HasPrescription { get; set; }
    public string DangKyLuc { get; set; } = string.Empty;
    public string CapNhatLuc { get; set; } = string.Empty;
}

public class RegisterRequestDto
{
    public string? MaBenhNhan { get; set; }
    public string HoTen { get; set; } = string.Empty;
    public string? SoDienThoai { get; set; }
    public int? NamSinh { get; set; }
    public bool CoLichHen { get; set; }
}

public class RegisterResponseDto
{
    public VisitDto? Visit { get; set; }
    public bool IsDuplicateOp { get; set; }
    public string Message { get; set; } = string.Empty;
}

public class UploadResultRequestDto
{
    public int LuotKhamId { get; set; }
    public string ResultType { get; set; } = string.Empty;
    public string? MoTa { get; set; }
    public string? FileName { get; set; }
    public string? ContentBase64 { get; set; }
    public string? Sha256 { get; set; }
}

public class UploadResultResponseDto
{
    public int KetQuaId { get; set; }
    public VisitDto? Visit { get; set; }
    public string? DuongDanServer { get; set; }
    public string? Sha256 { get; set; }
    public long FileSize { get; set; }
}

public class CreatePrescriptionRequestDto
{
    public int LuotKhamId { get; set; }
    public string NoiDungToa { get; set; } = string.Empty;
    public string? ChiDinhTaiKham { get; set; }
    public string? NgayTaiKham { get; set; }
}

public class PatientDto
{
    public int BenhNhanId { get; set; }
    public string MaBenhNhan { get; set; } = string.Empty;
    public string HoTen { get; set; } = string.Empty;
    public string? SoDienThoai { get; set; }
    public int? NamSinh { get; set; }
}

public class PrescriptionDto
{
    public int ToaThuocId { get; set; }
    public string NoiDungToa { get; set; } = string.Empty;
    public string? ChiDinhTaiKham { get; set; }
    public bool DaThucHienTaiKham { get; set; }
    public string? NgayTaiKham { get; set; }
    public bool DaPhatThuoc { get; set; }
    public string TaoLuc { get; set; } = string.Empty;
}

public class ClinicalResultDto
{
    public int KetQuaId { get; set; }
    public string LoaiKetQua { get; set; } = string.Empty;
    public string? MoTa { get; set; }
    public string? TenFileGoc { get; set; }
    public string? DuongDanServer { get; set; }
    public string? Sha256 { get; set; }
    public long? KichThuocBytes { get; set; }
    public string TaoLuc { get; set; } = string.Empty;
}

public class HistoryVisitDto
{
    public int LuotKhamId { get; set; }
    public string MaSoThuTu { get; set; } = string.Empty;
    public int SoThuTuToanCuc { get; set; }
    public string TrangThai { get; set; } = string.Empty;
    public string DangKyLuc { get; set; } = string.Empty;
    public PrescriptionDto? Prescription { get; set; }
    public List<ClinicalResultDto> Results { get; set; } = new();
}

public class PatientHistoryDto
{
    public PatientDto? Patient { get; set; }
    public List<HistoryVisitDto> Visits { get; set; } = new();
}

public class ResultFileDto
{
    public int KetQuaId { get; set; }
    public string FileName { get; set; } = string.Empty;
    public string Sha256 { get; set; } = string.Empty;
    public long FileSize { get; set; }
    public string ContentBase64 { get; set; } = string.Empty;
}

public class SummaryDto
{
    public int TotalVisits { get; set; }
    public Dictionary<string, int> ByStatus { get; set; } = new();
    public int InvalidCount { get; set; }
}
