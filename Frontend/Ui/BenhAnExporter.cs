#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Frontend.Api;

namespace Frontend.Ui
{
    public sealed class BenhAnExportResult
    {
        public string HtmlPath { get; init; } = string.Empty;
        public string TxtPath { get; init; } = string.Empty;
        public string ExportDirectory { get; init; } = string.Empty;
        public int EmbeddedFilesCount { get; init; }
        public int NoAttachmentCount { get; init; }
    }

    public static class BenhAnExporter
    {
        public static string GetExportDirectory()
        {
            string baseRoot = ResolveExportRoot();
            string exportDir = Path.Combine(baseRoot, "BenhAn_Exports");
            Directory.CreateDirectory(exportDir);
            return exportDir;
        }

        private static string ResolveExportRoot()
        {
            string? dir = AppContext.BaseDirectory;
            for (int i = 0; i < 6 && !string.IsNullOrEmpty(dir); i++)
            {
                if (File.Exists(Path.Combine(dir, "Lab66_PhongKham.sln"))
                    || (Directory.Exists(Path.Combine(dir, "Backend"))
                        && Directory.Exists(Path.Combine(dir, "Frontend"))))
                {
                    return dir;
                }

                dir = Directory.GetParent(dir)?.FullName;
            }

            string cwd = Directory.GetCurrentDirectory();
            if (Directory.Exists(Path.Combine(cwd, "Backend"))
                && Directory.Exists(Path.Combine(cwd, "Frontend")))
            {
                return cwd;
            }

            return AppContext.BaseDirectory;
        }

        public static async Task<BenhAnExportResult> ExportAsync(
            ClinicApiClient client,
            int? benhNhanId,
            string? maBenhNhan,
            VisitDto? currentVisit,
            CancellationToken ct = default)
        {
            ArgumentNullException.ThrowIfNull(client);

            int? effectiveBnId = benhNhanId ?? currentVisit?.BenhNhanId;
            string? effectiveMaBn = string.IsNullOrWhiteSpace(maBenhNhan)
                ? currentVisit?.MaBenhNhan
                : maBenhNhan.Trim();

            var histRes = await client
                .GetPatientHistoryAsync(effectiveBnId, effectiveMaBn, ct)
                .ConfigureAwait(false);

            if (!histRes.Ok || histRes.Data?.Patient == null)
            {
                throw new InvalidOperationException(
                    $"Không tải được hồ sơ bệnh nhân để xuất bệnh án: [{histRes.ErrorCode}] {histRes.Error}");
            }

            PatientHistoryDto history = histRes.Data;
            PatientDto patient = history.Patient;
            List<HistoryVisitDto> visits = history.Visits ?? new List<HistoryVisitDto>();

            HistoryVisitDto? targetHistoryVisit = null;
            if (currentVisit != null)
            {
                targetHistoryVisit = visits.FirstOrDefault(v => v.LuotKhamId == currentVisit.LuotKhamId);
            }
            targetHistoryVisit ??= visits.FirstOrDefault();

            int? targetLuotKhamId = currentVisit?.LuotKhamId ?? targetHistoryVisit?.LuotKhamId;
            string maSoThuTu = currentVisit?.MaSoThuTu
                ?? targetHistoryVisit?.MaSoThuTu
                ?? "CHUA_CO_SO";
            string trangThai = currentVisit?.TrangThai
                ?? targetHistoryVisit?.TrangThai
                ?? "CHUA_XAC_DINH";

            var downloadedFiles = new Dictionary<int, ResultFileDto>();
            var fileNotes = new Dictionary<int, string>();
            int embeddedCount = 0;
            int noAttachmentCount = 0;

            foreach (HistoryVisitDto hv in visits)
            {
                if (hv.Results == null)
                {
                    continue;
                }

                foreach (ClinicalResultDto r in hv.Results)
                {
                    if (string.IsNullOrWhiteSpace(r.DuongDanServer))
                    {
                        fileNotes[r.KetQuaId] = "(Không có tệp đính kèm)";
                        noAttachmentCount++;
                        continue;
                    }

                    ApiResult<ResultFileDto> fileRes = await client
                        .GetResultFileAsync(r.KetQuaId, ct)
                        .ConfigureAwait(false);

                    if (fileRes.Ok && fileRes.Data != null && !string.IsNullOrEmpty(fileRes.Data.ContentBase64))
                    {
                        downloadedFiles[r.KetQuaId] = fileRes.Data;
                        embeddedCount++;
                    }
                    else
                    {
                        fileNotes[r.KetQuaId] =
                            $"(Không tải được tệp từ server: [{fileRes.ErrorCode}] {fileRes.Error})";
                    }
                }
            }

            string exportDir = GetExportDirectory();
            DateTime nowLocal = DateTime.Now;
            string safeMaBn = SanitizeFileSegment(patient.MaBenhNhan, "BN");
            string safeMaSo = SanitizeFileSegment(maSoThuTu, "STT");
            string safeTrangThai = SanitizeFileSegment(trangThai, "TRANGTHAI");
            string stamp = nowLocal.ToString("yyyyMMdd_HHmmss");

            string baseName = $"BenhAn_{safeMaBn}_{safeMaSo}_{safeTrangThai}_{stamp}";
            string htmlPath = Path.Combine(exportDir, baseName + ".html");
            string txtPath = Path.Combine(exportDir, baseName + ".txt");

            string htmlContent = BuildHtml(
                patient,
                currentVisit,
                targetHistoryVisit,
                targetLuotKhamId,
                visits,
                downloadedFiles,
                fileNotes,
                nowLocal);

            string txtContent = BuildTextSummary(
                patient,
                currentVisit,
                targetHistoryVisit,
                targetLuotKhamId,
                visits,
                downloadedFiles,
                fileNotes,
                nowLocal);

            var utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
            await File.WriteAllTextAsync(htmlPath, htmlContent, utf8NoBom, ct).ConfigureAwait(false);
            await File.WriteAllTextAsync(txtPath, txtContent, utf8NoBom, ct).ConfigureAwait(false);

            return new BenhAnExportResult
            {
                HtmlPath = htmlPath,
                TxtPath = txtPath,
                ExportDirectory = exportDir,
                EmbeddedFilesCount = embeddedCount,
                NoAttachmentCount = noAttachmentCount
            };
        }

        private static string BuildHtml(
            PatientDto patient,
            VisitDto? currentVisit,
            HistoryVisitDto? targetHistoryVisit,
            int? targetLuotKhamId,
            List<HistoryVisitDto> visits,
            Dictionary<int, ResultFileDto> downloadedFiles,
            Dictionary<int, string> fileNotes,
            DateTime exportedAtLocal)
        {
            var sb = new StringBuilder(16384);
            string maSo = currentVisit?.MaSoThuTu ?? targetHistoryVisit?.MaSoThuTu ?? "-";
            string soToanCuc = currentVisit?.SoThuTuToanCuc.ToString()
                ?? targetHistoryVisit?.SoThuTuToanCuc.ToString()
                ?? "-";
            string trangThai = currentVisit?.TrangThai ?? targetHistoryVisit?.TrangThai ?? "-";
            string dangKyLuc = currentVisit?.DangKyLuc ?? targetHistoryVisit?.DangKyLuc ?? "-";
            string capNhatLuc = currentVisit?.CapNhatLuc ?? "-";
            PrescriptionDto? currentRx = targetHistoryVisit?.Prescription;

            sb.AppendLine("<!DOCTYPE html>");
            sb.AppendLine("<html lang=\"vi\">");
            sb.AppendLine("<head>");
            sb.AppendLine("<meta charset=\"utf-8\" />");
            sb.AppendLine("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1.0\" />");
            sb.AppendLine($"<title>Bệnh án {Esc(patient.MaBenhNhan)} - {Esc(maSo)}</title>");
            sb.AppendLine("<style>");
            sb.AppendLine("body{font-family:'Segoe UI',Arial,sans-serif;margin:24px auto;max-width:960px;color:#1f2937;line-height:1.5;background:#fff;}");
            sb.AppendLine("header{border-bottom:2px solid #0f4c81;padding-bottom:12px;margin-bottom:20px;display:flex;justify-content:space-between;align-items:flex-end;gap:12px;flex-wrap:wrap;}");
            sb.AppendLine("h1{margin:0;color:#0f4c81;font-size:22px;}");
            sb.AppendLine("h2{margin:22px 0 10px;color:#0f4c81;font-size:17px;border-left:4px solid #0f4c81;padding-left:10px;}");
            sb.AppendLine("h3{margin:14px 0 6px;font-size:15px;color:#111827;}");
            sb.AppendLine(".meta{font-size:13px;color:#4b5563;}");
            sb.AppendLine(".grid{display:grid;grid-template-columns:repeat(auto-fit,minmax(220px,1fr));gap:10px;background:#f8fafc;border:1px solid #cbd5e1;border-radius:6px;padding:12px;}");
            sb.AppendLine(".box{border:1px solid #cbd5e1;border-radius:6px;padding:12px;margin-bottom:12px;background:#fff;}");
            sb.AppendLine(".badge{display:inline-block;padding:2px 8px;border-radius:4px;font-weight:600;font-size:12px;background:#e0f2fe;color:#075985;}");
            sb.AppendLine(".badge-ok{background:#dcfce7;color:#166534;}");
            sb.AppendLine("table{width:100%;border-collapse:collapse;margin-top:8px;font-size:13px;}");
            sb.AppendLine("th,td{border:1px solid #cbd5e1;padding:7px 9px;text-align:left;vertical-align:top;word-break:break-word;}");
            sb.AppendLine("th{background:#f1f5f9;}");
            sb.AppendLine(".img-wrap{margin-top:8px;padding:8px;background:#f8fafc;border:1px dashed #94a3b8;border-radius:4px;}");
            sb.AppendLine(".img-wrap img{max-width:100%;max-height:420px;display:block;margin-top:6px;border:1px solid #cbd5e1;}");
            sb.AppendLine(".mono{font-family:Consolas,'Courier New',monospace;font-size:12px;}");
            sb.AppendLine(".note{color:#6b7280;font-style:italic;}");
            sb.AppendLine("@media print{body{margin:10mm;max-width:none;} .box,.img-wrap{break-inside:avoid;}}");
            sb.AppendLine("</style>");
            sb.AppendLine("</head>");
            sb.AppendLine("<body>");

            sb.AppendLine("<header>");
            sb.AppendLine("<div>");
            sb.AppendLine("<h1>PHÒNG KHÁM TAI MŨI HỌNG — HỒ SƠ BỆNH ÁN</h1>");
            sb.AppendLine($"<div class=\"meta\">Xuất lúc: {Esc(exportedAtLocal.ToString("yyyy-MM-dd HH:mm:ss"))}</div>");
            sb.AppendLine("</div>");
            string statusClass = trangThai == "HOAN_TAT" ? "badge badge-ok" : "badge";
            sb.AppendLine($"<div><span class=\"{statusClass}\">Trạng thái: {Esc(trangThai)}</span></div>");
            sb.AppendLine("</header>");

            sb.AppendLine("<h2>1. Thông tin bệnh nhân</h2>");
            sb.AppendLine("<div class=\"grid\">");
            sb.AppendLine($"<div><strong>Mã bệnh nhân:</strong> {Esc(patient.MaBenhNhan)}</div>");
            sb.AppendLine($"<div><strong>Họ tên:</strong> {Esc(patient.HoTen)}</div>");
            sb.AppendLine($"<div><strong>Số điện thoại:</strong> {Esc(patient.SoDienThoai ?? "-")}</div>");
            sb.AppendLine($"<div><strong>Năm sinh:</strong> {Esc(patient.NamSinh?.ToString() ?? "-")}</div>");
            sb.AppendLine("</div>");

            sb.AppendLine("<h2>2. Thông tin lượt khám hiện tại</h2>");
            sb.AppendLine("<div class=\"grid\">");
            sb.AppendLine($"<div><strong>Mã số thứ tự:</strong> {Esc(maSo)}</div>");
            sb.AppendLine($"<div><strong>STT toàn cục:</strong> {Esc(soToanCuc)}</div>");
            sb.AppendLine($"<div><strong>Trạng thái:</strong> {Esc(trangThai)}</div>");
            sb.AppendLine($"<div><strong>Đăng ký lúc:</strong> {Esc(dangKyLuc)}</div>");
            sb.AppendLine($"<div><strong>Cập nhật lúc:</strong> {Esc(capNhatLuc)}</div>");
            if (currentVisit != null)
            {
                sb.AppendLine($"<div><strong>Đo thính lực (P2):</strong> {(currentVisit.DaDoThinhLuc ? "Đã làm" : "Chưa")}</div>");
                sb.AppendLine($"<div><strong>Nội soi (P3):</strong> {(currentVisit.DaNoiSoi ? "Đã làm" : "Chưa")}</div>");
                sb.AppendLine($"<div><strong>Chỉ định cũ:</strong> {Esc(currentVisit.TuChiDinhCu ?? "Không")}</div>");
            }
            sb.AppendLine("</div>");

            sb.AppendLine("<h2>3. Chi tiết toa thuốc</h2>");
            sb.AppendLine("<div class=\"box\">");
            if (currentRx == null)
            {
                sb.AppendLine("<div class=\"note\">Chưa có toa thuốc cho lượt khám này.</div>");
            }
            else
            {
                string dispenseStatus = currentRx.DaPhatThuoc
                    ? $"Đã phát thuốc (lúc {(trangThai == "HOAN_TAT" && capNhatLuc != "-" ? capNhatLuc : exportedAtLocal.ToString("yyyy-MM-dd HH:mm:ss"))})"
                    : "Chưa phát thuốc";
                sb.AppendLine($"<p><strong>Nội dung toa:</strong><br/>{Esc(currentRx.NoiDungToa).Replace("\n", "<br/>")}</p>");
                sb.AppendLine($"<p><strong>Chỉ định tái khám:</strong> {Esc(currentRx.ChiDinhTaiKham ?? "Không")} | <strong>Ngày tái khám:</strong> {Esc(currentRx.NgayTaiKham ?? "-")}</p>");
                sb.AppendLine($"<p><strong>Trạng thái phát thuốc:</strong> {Esc(dispenseStatus)} | <strong>Kê toa lúc:</strong> {Esc(currentRx.TaoLuc)}</p>");
            }
            sb.AppendLine("</div>");

            sb.AppendLine("<h2>4. Kết quả đo thính lực &amp; nội soi (lần này và các lần trước)</h2>");
            if (visits.Count == 0)
            {
                sb.AppendLine("<div class=\"box note\">Chưa có dữ liệu lượt khám.</div>");
            }
            else
            {
                foreach (HistoryVisitDto hv in visits)
                {
                    bool isCurrent = targetLuotKhamId.HasValue && hv.LuotKhamId == targetLuotKhamId.Value;
                    string tag = isCurrent ? "Lượt khám hiện tại" : "Lần khám trước";
                    sb.AppendLine("<div class=\"box\">");
                    sb.AppendLine($"<h3>[{Esc(tag)}] {Esc(hv.MaSoThuTu)} (STT #{hv.SoThuTuToanCuc}) — {Esc(hv.TrangThai)} | Đăng ký: {Esc(hv.DangKyLuc)}</h3>");
                    if (hv.Prescription != null && !isCurrent)
                    {
                        string oldDisp = hv.Prescription.DaPhatThuoc ? "Đã phát thuốc" : "Chưa phát thuốc";
                        sb.AppendLine($"<div class=\"meta\">Toa thuốc: {Esc(hv.Prescription.NoiDungToa)} (Tái khám: {Esc(hv.Prescription.ChiDinhTaiKham ?? "Không")}, {Esc(oldDisp)})</div>");
                    }

                    if (hv.Results == null || hv.Results.Count == 0)
                    {
                        sb.AppendLine("<div class=\"note\">Không có kết quả cận lâm sàng trong lượt này.</div>");
                    }
                    else
                    {
                        sb.AppendLine("<table><thead><tr><th>Loại</th><th>Mô tả</th><th>Thời gian</th><th>Tệp &amp; SHA-256</th></tr></thead><tbody>");
                        foreach (ClinicalResultDto r in hv.Results)
                        {
                            sb.AppendLine("<tr>");
                            sb.AppendLine($"<td><strong>{Esc(r.LoaiKetQua)}</strong><br/><span class=\"meta\">ID #{r.KetQuaId}</span></td>");
                            sb.AppendLine($"<td>{Esc(r.MoTa ?? "-")}</td>");
                            sb.AppendLine($"<td>{Esc(r.TaoLuc)}</td>");
                            sb.AppendLine("<td>");
                            if (string.IsNullOrWhiteSpace(r.DuongDanServer))
                            {
                                sb.AppendLine("<span class=\"note\">(Không có tệp đính kèm)</span>");
                            }
                            else
                            {
                                sb.AppendLine($"<div><strong>{Esc(r.TenFileGoc ?? "-")}</strong> ({r.KichThuocBytes?.ToString("N0") ?? "-"} bytes)</div>");
                                sb.AppendLine($"<div class=\"mono\">SHA-256: {Esc(r.Sha256 ?? "-")}</div>");
                            }
                            sb.AppendLine("</td>");
                            sb.AppendLine("</tr>");
                        }
                        sb.AppendLine("</tbody></table>");

                        foreach (ClinicalResultDto r in hv.Results)
                        {
                            if (downloadedFiles.TryGetValue(r.KetQuaId, out ResultFileDto? fileDto))
                            {
                                string? mime = DetectImageMimeType(fileDto.FileName, fileDto.ContentBase64);
                                sb.AppendLine("<div class=\"img-wrap\">");
                                sb.AppendLine($"<div><strong>Ảnh/Tệp #{r.KetQuaId} ({Esc(r.LoaiKetQua)}):</strong> {Esc(fileDto.FileName)} — {fileDto.FileSize:N0} bytes</div>");
                                sb.AppendLine($"<div class=\"mono\">SHA-256: {Esc(fileDto.Sha256)}</div>");
                                if (mime != null)
                                {
                                    sb.AppendLine($"<img src=\"data:{mime};base64,{fileDto.ContentBase64}\" alt=\"{Esc(fileDto.FileName)}\" />");
                                }
                                else
                                {
                                    sb.AppendLine("<div class=\"note\">(Tệp nhị phân không phải định dạng ảnh xem trực tiếp trên trình duyệt; đã lưu đầy đủ kích thước và mã SHA-256 ở trên.)</div>");
                                }
                                sb.AppendLine("</div>");
                            }
                            else if (fileNotes.TryGetValue(r.KetQuaId, out string? note))
                            {
                                sb.AppendLine($"<div class=\"meta\" style=\"margin-top:6px;\">Kết quả #{r.KetQuaId} ({Esc(r.LoaiKetQua)}): {Esc(note)}</div>");
                            }
                        }
                    }

                    sb.AppendLine("</div>");
                }
            }

            sb.AppendLine("</body>");
            sb.AppendLine("</html>");
            return sb.ToString();
        }

        private static string BuildTextSummary(
            PatientDto patient,
            VisitDto? currentVisit,
            HistoryVisitDto? targetHistoryVisit,
            int? targetLuotKhamId,
            List<HistoryVisitDto> visits,
            Dictionary<int, ResultFileDto> downloadedFiles,
            Dictionary<int, string> fileNotes,
            DateTime exportedAtLocal)
        {
            var sb = new StringBuilder(4096);
            string maSo = currentVisit?.MaSoThuTu ?? targetHistoryVisit?.MaSoThuTu ?? "-";
            string soToanCuc = currentVisit?.SoThuTuToanCuc.ToString()
                ?? targetHistoryVisit?.SoThuTuToanCuc.ToString()
                ?? "-";
            string trangThai = currentVisit?.TrangThai ?? targetHistoryVisit?.TrangThai ?? "-";
            string dangKyLuc = currentVisit?.DangKyLuc ?? targetHistoryVisit?.DangKyLuc ?? "-";
            string capNhatLuc = currentVisit?.CapNhatLuc ?? "-";
            PrescriptionDto? currentRx = targetHistoryVisit?.Prescription;

            sb.AppendLine("=================================================================");
            sb.AppendLine("PHONG KHAM TAI MUI HONG - BENH AN DIEN TU (BAN RUT GON)");
            sb.AppendLine($"Xuat luc: {exportedAtLocal:yyyy-MM-dd HH:mm:ss}");
            sb.AppendLine("=================================================================");
            sb.AppendLine($"Benh nhan : {patient.MaBenhNhan} - {patient.HoTen}");
            sb.AppendLine($"SDT       : {patient.SoDienThoai ?? "-"} | Nam sinh: {patient.NamSinh?.ToString() ?? "-"}");
            sb.AppendLine($"Luot kham : {maSo} (STT toan cuc: #{soToanCuc}) | Trang thai: {trangThai}");
            sb.AppendLine($"Dang ky   : {dangKyLuc} | Cap nhat: {capNhatLuc}");
            sb.AppendLine();
            sb.AppendLine("--- TOA THUOC LUOT HIEN TAI ---");
            if (currentRx == null)
            {
                sb.AppendLine("(Chua co toa thuoc)");
            }
            else
            {
                string disp = currentRx.DaPhatThuoc
                    ? $"Da phat thuoc (luc {(trangThai == "HOAN_TAT" && capNhatLuc != "-" ? capNhatLuc : exportedAtLocal.ToString("yyyy-MM-dd HH:mm:ss"))})"
                    : "Chua phat thuoc";
                sb.AppendLine($"Noi dung       : {currentRx.NoiDungToa}");
                sb.AppendLine($"Tai kham       : {currentRx.ChiDinhTaiKham ?? "Khong"} | Ngay: {currentRx.NgayTaiKham ?? "-"}");
                sb.AppendLine($"Phat thuoc     : {disp} | Ke toa luc: {currentRx.TaoLuc}");
            }

            sb.AppendLine();
            sb.AppendLine("--- LICH SU KHAM & KET QUA CAN LAM SANG ---");
            foreach (HistoryVisitDto hv in visits)
            {
                bool isCurrent = targetLuotKhamId.HasValue && hv.LuotKhamId == targetLuotKhamId.Value;
                sb.AppendLine($"[{(isCurrent ? "HIEN TAI" : "LICH SU")}] {hv.MaSoThuTu} (#{hv.SoThuTuToanCuc}) | {hv.TrangThai} | Dang ky: {hv.DangKyLuc}");
                if (hv.Prescription != null && !isCurrent)
                {
                    sb.AppendLine($"  Toa cu: {hv.Prescription.NoiDungToa}");
                }
                if (hv.Results == null || hv.Results.Count == 0)
                {
                    sb.AppendLine("  Ket qua CLS: (Khong co)");
                }
                else
                {
                    foreach (ClinicalResultDto r in hv.Results)
                    {
                        sb.AppendLine($"  - #{r.KetQuaId} [{r.LoaiKetQua}] ({r.TaoLuc}): {r.MoTa ?? "-"}");
                        if (string.IsNullOrWhiteSpace(r.DuongDanServer))
                        {
                            sb.AppendLine("    Tep: (Khong co tep dinh kem)");
                        }
                        else if (downloadedFiles.TryGetValue(r.KetQuaId, out ResultFileDto? f))
                        {
                            sb.AppendLine($"    Tep: {f.FileName} ({f.FileSize:N0} bytes) | SHA-256: {f.Sha256}");
                        }
                        else if (fileNotes.TryGetValue(r.KetQuaId, out string? note))
                        {
                            sb.AppendLine($"    Tep: {r.TenFileGoc ?? "-"} | {note}");
                        }
                    }
                }
            }

            return sb.ToString();
        }

        private static string? DetectImageMimeType(string? fileName, string contentBase64)
        {
            string ext = Path.GetExtension(fileName ?? string.Empty).ToLowerInvariant();
            switch (ext)
            {
                case ".png": return "image/png";
                case ".jpg":
                case ".jpeg": return "image/jpeg";
                case ".bmp": return "image/bmp";
                case ".gif": return "image/gif";
                case ".webp": return "image/webp";
            }

            try
            {
                byte[] sample = Convert.FromBase64String(contentBase64.Length > 64 ? contentBase64[..64] : contentBase64);
                if (sample.Length >= 8 && sample[0] == 0x89 && sample[1] == 0x50 && sample[2] == 0x4E && sample[3] == 0x47)
                {
                    return "image/png";
                }
                if (sample.Length >= 3 && sample[0] == 0xFF && sample[1] == 0xD8 && sample[2] == 0xFF)
                {
                    return "image/jpeg";
                }
                if (sample.Length >= 2 && sample[0] == 0x42 && sample[1] == 0x4D)
                {
                    return "image/bmp";
                }
                if (sample.Length >= 6 && sample[0] == 0x47 && sample[1] == 0x49 && sample[2] == 0x46)
                {
                    return "image/gif";
                }
            }
            catch (FormatException)
            {
                return null;
            }

            return null;
        }

        private static string SanitizeFileSegment(string? raw, string fallback)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                return fallback;
            }

            char[] invalid = Path.GetInvalidFileNameChars();
            var sb = new StringBuilder(raw.Length);
            foreach (char ch in raw.Trim())
            {
                if (Array.IndexOf(invalid, ch) >= 0 || char.IsWhiteSpace(ch) || ch == '/' || ch == '\\')
                {
                    sb.Append('_');
                }
                else
                {
                    sb.Append(ch);
                }
            }

            string cleaned = sb.ToString().Trim('_');
            return string.IsNullOrEmpty(cleaned) ? fallback : cleaned;
        }

        private static string Esc(string? value)
        {
            return WebUtility.HtmlEncode(value ?? string.Empty);
        }
    }
}
