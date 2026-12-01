using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using QL_DatVeMayBay.Data;
using QL_DatVeMayBay.Security;
using QL_DatVeMayBay.Services;
using System.Data;
using System.Text;

namespace QL_DatVeMayBay.Controllers
{
    public class TaiKhoanController : Controller
    {
        private readonly IAuditService _audit;
        private readonly IBookingService _bookingService;

        public TaiKhoanController(IAuditService audit, IBookingService bookingService)
        {
            _audit = audit;
            _bookingService = bookingService;
        }

        private string ClientIp() => HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";

        [Authorize(Policy = AuthPolicies.KhachHang)]
        [HttpGet("/TaiKhoan")]
        public IActionResult Index(string tab = "hoso")
        {
            string maKH = User.GetUserId()!;
            ViewBag.Tab = tab;

            var dtKh = DatabaseHelper.ExecuteQuery("SELECT * FROM dbo.KhachHang WHERE MaKH = @KH;",
                CommandType.Text, new SqlParameter("@KH", maKH));
            if (dtKh.Rows.Count == 0) return NotFound();
            ViewBag.KhachHang = dtKh.Rows[0];

            ViewBag.SavedPassengers = DatabaseHelper.ExecuteQuery(
                "SELECT * FROM dbo.HanhKhachLuuSan WHERE MaKH = @KH ORDER BY NgayTao DESC;",
                CommandType.Text, new SqlParameter("@KH", maKH));

            ViewBag.MyRequests = DatabaseHelper.ExecuteQuery(@"
                SELECT yc.*, v.MaDatCho, v.MaChuyenBay, v.TenHanhKhach, ISNULL(nv.TenNV, N'Đang phân công') AS TenNVXuLy
                FROM dbo.YeuCauHuyDoiVe yc
                JOIN dbo.VeMayBay v ON yc.MaVe = v.MaVe
                JOIN dbo.PhieuDatCho pdc ON v.MaDatCho = pdc.MaDatCho
                LEFT JOIN dbo.NhanVien nv ON yc.MaNVXuLy = nv.MaNV
                WHERE pdc.MaKH = @KH
                ORDER BY yc.NgayYeuCau DESC;",
                CommandType.Text, new SqlParameter("@KH", maKH));

            ViewBag.MyEditRequests = DatabaseHelper.ExecuteQuery(
                "SELECT * FROM dbo.YeuCauSuaThongTin WHERE MaKH = @KH ORDER BY NgayYeuCau DESC;",
                CommandType.Text, new SqlParameter("@KH", maKH));

            ViewBag.MyIncidents = DatabaseHelper.ExecuteQuery(@"
                SELECT k.*, s.MaChuyenBay, s.LoaiSuCo, s.GioBayCu, s.GioBayMoi, s.LyDo
                FROM dbo.KhachBiAnhHuong k
                JOIN dbo.SuCoChuyenBay s ON k.MaSuCo = s.MaSuCo
                WHERE k.MaKH = @KH
                ORDER BY k.MaAnhHuong DESC;",
                CommandType.Text, new SqlParameter("@KH", maKH));

            ViewBag.PriceAlerts = DatabaseHelper.ExecuteQuery(
                "SELECT * FROM dbo.TheoDoiGia WHERE MaKH = @KH ORDER BY NgayTao DESC;",
                CommandType.Text, new SqlParameter("@KH", maKH));

            ViewBag.PointHistory = DatabaseHelper.ExecuteQuery(
                "SELECT TOP 20 * FROM dbo.DiemThuong WHERE MaKH = @KH ORDER BY NgayTao DESC;",
                CommandType.Text, new SqlParameter("@KH", maKH));

            ViewBag.SanBays = DatabaseHelper.ExecuteQuery("SELECT MaSanBay, ThanhPho FROM dbo.SanBay WHERE TrangThai = 1 ORDER BY ThanhPho;");
            return View();
        }

        [Authorize(Policy = AuthPolicies.KhachHang)]
        [HttpPost("/TaiKhoan/UpdateProfile")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> UpdateProfile(string tenKH, string? diaChi, string? cccd, string? hoChieu, DateTime? hanHoChieu, string? quocTich)
        {
            string maKH = User.GetUserId()!;
            DatabaseHelper.ExecuteNonQuery(@"
                UPDATE dbo.KhachHang
                SET TenKH = @Ten, DiaChi = @DC,
                    CCCD = COALESCE(NULLIF(@CCCD, ''), CCCD),
                    HoChieu = COALESCE(NULLIF(@HC, ''), HoChieu),
                    HanHoChieu = COALESCE(@HanHC, HanHoChieu),
                    QuocTich = COALESCE(NULLIF(@QT, N''), QuocTich)
                WHERE MaKH = @KH;",
                CommandType.Text,
                new SqlParameter("@Ten", tenKH.Trim()),
                new SqlParameter("@DC", string.IsNullOrWhiteSpace(diaChi) ? DBNull.Value : diaChi.Trim()),
                new SqlParameter("@CCCD", string.IsNullOrWhiteSpace(cccd) ? DBNull.Value : cccd.Trim()),
                new SqlParameter("@HC", string.IsNullOrWhiteSpace(hoChieu) ? DBNull.Value : hoChieu.Trim().ToUpperInvariant()),
                new SqlParameter("@HanHC", hanHoChieu.HasValue ? hanHoChieu.Value.Date : DBNull.Value),
                new SqlParameter("@QT", string.IsNullOrWhiteSpace(quocTich) ? DBNull.Value : quocTich.Trim()),
                new SqlParameter("@KH", maKH));

            await _audit.LogAsync("KH", maKH, tenKH.Trim(), "UPDATE_PROFILE", "KhachHang", maKH, null, new { tenKH, diaChi }, ClientIp());
            TempData["Success"] = "Đã cập nhật hồ sơ cá nhân thành công!";
            return RedirectToAction("Index", new { tab = "hoso" });
        }

        [Authorize(Policy = AuthPolicies.KhachHang)]
        [HttpPost("/TaiKhoan/AddSavedPassenger")]
        [ValidateAntiForgeryToken]
        public IActionResult AddSavedPassenger(string gioiTinh, string tenHanhKhach, string loaiHanhKhach, DateTime ngaySinh, string loaiGiayTo, string soGiayTo, DateTime? hanHoChieu, string? quocTich)
        {
            DatabaseHelper.ExecuteNonQuery(@"
                INSERT INTO dbo.HanhKhachLuuSan (MaKH, GioiTinh, TenHanhKhach, LoaiHanhKhach, NgaySinh, LoaiGiayTo, SoGiayTo, HanHoChieu, QuocTich)
                VALUES (@KH, @GT, @Ten, @Loai, @NS, @LGT, @SGT, @Han, @QT);",
                CommandType.Text,
                new SqlParameter("@KH", User.GetUserId()!),
                new SqlParameter("@GT", gioiTinh),
                new SqlParameter("@Ten", tenHanhKhach.Trim().ToUpperInvariant()),
                new SqlParameter("@Loai", loaiHanhKhach),
                new SqlParameter("@NS", ngaySinh.Date),
                new SqlParameter("@LGT", loaiGiayTo),
                new SqlParameter("@SGT", soGiayTo.Trim().ToUpperInvariant()),
                new SqlParameter("@Han", hanHoChieu.HasValue ? hanHoChieu.Value.Date : DBNull.Value),
                new SqlParameter("@QT", string.IsNullOrWhiteSpace(quocTich) ? "Việt Nam" : quocTich.Trim()));
            TempData["Success"] = "Đã lưu hành khách thường đi!";
            return RedirectToAction("Index", new { tab = "hanhkhach" });
        }

        [Authorize(Policy = AuthPolicies.KhachHang)]
        [HttpPost("/TaiKhoan/DeleteSavedPassenger")]
        [ValidateAntiForgeryToken]
        public IActionResult DeleteSavedPassenger(int id)
        {
            DatabaseHelper.ExecuteNonQuery("DELETE FROM dbo.HanhKhachLuuSan WHERE MaHKLuu = @Id AND MaKH = @KH;",
                CommandType.Text, new SqlParameter("@Id", id), new SqlParameter("@KH", User.GetUserId()!));
            TempData["Success"] = "Đã xóa hành khách lưu sẵn.";
            return RedirectToAction("Index", new { tab = "hanhkhach" });
        }

        [Authorize(Policy = AuthPolicies.KhachHang)]
        [HttpGet("/TaiKhoan/HanhKhachLuuSanJson")]
        public IActionResult SavedPassengersJson()
        {
            var dt = DatabaseHelper.ExecuteQuery("SELECT * FROM dbo.HanhKhachLuuSan WHERE MaKH = @KH ORDER BY TenHanhKhach;",
                CommandType.Text, new SqlParameter("@KH", User.GetUserId()!));
            var list = dt.AsEnumerable().Select(r => new
            {
                gioiTinh = r["GioiTinh"].ToString(),
                tenHanhKhach = r["TenHanhKhach"].ToString(),
                loaiHanhKhach = r["LoaiHanhKhach"].ToString(),
                ngaySinh = Convert.ToDateTime(r["NgaySinh"]).ToString("yyyy-MM-dd"),
                loaiGiayTo = r["LoaiGiayTo"].ToString(),
                soGiayTo = r["SoGiayTo"].ToString(),
                hanHoChieu = r["HanHoChieu"] == DBNull.Value ? "" : Convert.ToDateTime(r["HanHoChieu"]).ToString("yyyy-MM-dd"),
                quocTich = r["QuocTich"].ToString()
            }).ToList();
            return Json(list);
        }

        [Authorize(Policy = AuthPolicies.KhachHang)]
        [HttpPost("/TaiKhoan/AddPriceAlert")]
        [ValidateAntiForgeryToken]
        public IActionResult AddPriceAlert(string maSanBayDi, string maSanBayDen, DateTime ngayBay, decimal giaMucTieu)
        {
            if (maSanBayDi == maSanBayDen)
            {
                TempData["Error"] = "Sân bay đi và đến phải khác nhau.";
                return RedirectToAction("Index", new { tab = "giare" });
            }
            DatabaseHelper.ExecuteNonQuery(@"
                INSERT INTO dbo.TheoDoiGia (MaKH, MaSanBayDi, MaSanBayDen, NgayBay, GiaMucTieu)
                VALUES (@KH, @Di, @Den, @Ngay, @Gia);",
                CommandType.Text,
                new SqlParameter("@KH", User.GetUserId()!),
                new SqlParameter("@Di", maSanBayDi.Trim().ToUpperInvariant()),
                new SqlParameter("@Den", maSanBayDen.Trim().ToUpperInvariant()),
                new SqlParameter("@Ngay", ngayBay.Date),
                new SqlParameter("@Gia", giaMucTieu));
            TempData["Success"] = $"Đã bật cảnh báo giá tuyến {maSanBayDi} → {maSanBayDen} ngày {ngayBay:dd/MM/yyyy} khi giá ≤ {giaMucTieu:N0}đ!";
            return RedirectToAction("Index", new { tab = "giare" });
        }

        // Xuất file lịch .ics (Thêm vào Google Calendar / Outlook / Apple Calendar)
        [Authorize]
        [HttpGet("/TaiKhoan/ExportIcs")]
        public async Task<IActionResult> ExportIcs(string maDatCho)
        {
            if (!await _bookingService.CanAccessBookingAsync(User, maDatCho, ClientIp())) return Forbid();

            var dt = DatabaseHelper.ExecuteQuery(@"
                SELECT DISTINCT MaChuyenBay, MaSanBayDi, ThanhPhoDi, MaSanBayDen, ThanhPhoDen, NgayGioBay, NgayGioDenDK
                FROM dbo.vw_ChiTietVeVaHanhKhach
                WHERE MaDatCho = @PNR AND TrangThaiVe NOT IN (N'Đã hủy', N'Đã đổi');",
                CommandType.Text, new SqlParameter("@PNR", maDatCho.Trim().ToUpperInvariant()));
            if (dt.Rows.Count == 0) return NotFound();

            var sb = new StringBuilder();
            sb.AppendLine("BEGIN:VCALENDAR");
            sb.AppendLine("VERSION:2.0");
            sb.AppendLine("PRODID:-//SkyVN Air//Flight Itinerary//VI");
            foreach (DataRow r in dt.Rows)
            {
                DateTime startUtc = Convert.ToDateTime(r["NgayGioBay"]).AddHours(-7);
                DateTime endUtc = Convert.ToDateTime(r["NgayGioDenDK"]).AddHours(-7);
                sb.AppendLine("BEGIN:VEVENT");
                sb.AppendLine($"UID:{maDatCho}-{r["MaChuyenBay"]}@skyvn.vn");
                sb.AppendLine($"DTSTAMP:{DateTime.UtcNow:yyyyMMddTHHmmssZ}");
                sb.AppendLine($"DTSTART:{startUtc:yyyyMMddTHHmmssZ}");
                sb.AppendLine($"DTEND:{endUtc:yyyyMMddTHHmmssZ}");
                sb.AppendLine($"SUMMARY:Chuyến bay {r["MaChuyenBay"]}: {r["ThanhPhoDi"]} ({r["MaSanBayDi"]}) -> {r["ThanhPhoDen"]} ({r["MaSanBayDen"]})");
                sb.AppendLine($"DESCRIPTION:Mã đặt chỗ PNR: {maDatCho} - SkyVN Air. Vui lòng có mặt tại sân bay trước giờ bay 90 phút.");
                sb.AppendLine($"LOCATION:{r["MaSanBayDi"]}");
                sb.AppendLine("END:VEVENT");
            }
            sb.AppendLine("END:VCALENDAR");
            return File(Encoding.UTF8.GetBytes(sb.ToString()), "text/calendar", $"SkyVN_{maDatCho}.ics");
        }

        // Trang Điều khoản & Chính sách tĩnh
        [HttpGet("/ChinhSach/{slug?}")]
        public IActionResult ChinhSach(string slug = "DieuKienVanChuyen")
        {
            ViewBag.Slug = slug;
            return View();
        }
    }
}
