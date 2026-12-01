using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Data.SqlClient;
using QL_DatVeMayBay.Data;
using QL_DatVeMayBay.Hubs;
using QL_DatVeMayBay.Security;
using QL_DatVeMayBay.Services;
using System.Data;

namespace QL_DatVeMayBay.Controllers
{
    [Authorize(Policy = AuthPolicies.NhanVien)]
    public class AdminController : Controller
    {
        private readonly IHubContext<SeatHub> _hubContext;
        private readonly string _connStr;
        private readonly IAuditService _audit;
        private readonly INotificationService _notification;
        private readonly IAssignmentService _assignment;
        private readonly ISeatService _seatService;

        public AdminController(
            IHubContext<SeatHub> hubContext,
            IConfiguration config,
            IAuditService audit,
            INotificationService notification,
            IAssignmentService assignment,
            ISeatService seatService)
        {
            _hubContext = hubContext;
            _connStr = config.GetConnectionString("DefaultConnection")!;
            _audit = audit;
            _notification = notification;
            _assignment = assignment;
            _seatService = seatService;
        }

        private string ClientIp() => HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";

        [Authorize(Policy = AuthPolicies.QuanTri)]
        public IActionResult Dashboard()
        {
            ViewBag.TongDoanhThu = Convert.ToDecimal(DatabaseHelper.ExecuteScalar(
                "SELECT ISNULL(SUM(TongTien), 0) FROM HoaDon WHERE TrangThai = N'Đã thanh toán'"));
            ViewBag.TongVeDaBan = Convert.ToInt32(DatabaseHelper.ExecuteScalar(
                "SELECT COUNT(*) FROM VeMayBay WHERE TrangThai IN (N'Đã xuất vé', N'Đã Check-in')"));
            ViewBag.SoChuyenMoBan = Convert.ToInt32(DatabaseHelper.ExecuteScalar(
                "SELECT COUNT(*) FROM ChuyenBay WHERE TrangThai = N'Đang mở bán' AND NgayGioBay > GETDATE()"));
            ViewBag.TongKhachHang = Convert.ToInt32(DatabaseHelper.ExecuteScalar(
                "SELECT COUNT(*) FROM KhachHang"));
            ViewBag.PendingPaymentsCount = Convert.ToInt32(DatabaseHelper.ExecuteScalar(
                "SELECT COUNT(*) FROM GiaoDichThanhToan WHERE TrangThai = N'Chờ duyệt'"));
            ViewBag.OverdueSlaCount = Convert.ToInt32(DatabaseHelper.ExecuteScalar(
                "SELECT COUNT(*) FROM dbo.PhanCongXuLy WHERE TrangThai = N'Quá hạn'"));
            ViewBag.MyOpenTasksCount = Convert.ToInt32(DatabaseHelper.ExecuteScalar(
                "SELECT COUNT(*) FROM dbo.PhanCongXuLy WHERE MaNVDuocGiao = @NV AND TrangThai IN (N'Đã giao', N'Đã tiếp nhận', N'Đang xử lý', N'Quá hạn')",
                CommandType.Text, new SqlParameter("@NV", User.GetUserId() ?? "")));

            ViewBag.DoanhThuTheoHang = DatabaseHelper.ExecuteQuery("SELECT * FROM vw_BaoCaoDoanhThuTheoHang ORDER BY TongDoanhThuVe DESC");
            ViewBag.TopTuyenBay = DatabaseHelper.ExecuteQuery("SELECT * FROM vw_TopTuyenBayDatNhieuNhat");
            ViewBag.DanhSachChuyenBay = DatabaseHelper.ExecuteQuery("SELECT TOP 100 * FROM vw_DanhSachChuyenBayChiTiet WHERE NgayGioBay >= DATEADD(DAY, -1, GETDATE()) ORDER BY NgayGioBay ASC");
            ViewBag.DanhSachDonHang = DatabaseHelper.ExecuteQuery("SELECT TOP 40 * FROM vw_LichSuDatVeKhachHang ORDER BY NgayDat DESC");
            ViewBag.DanhSachGiaoDichCK = DatabaseHelper.ExecuteQuery(@"
                SELECT TOP 40 g.MaGiaoDich, g.MaDatCho, g.LoaiGiaoDich, g.SoTien, g.NoiDungCK, g.TrangThai,
                       g.AnhChuyenKhoanUrl, g.NgayGuiMinhChung, g.NgayDuyet, g.LyDoTuChoi, g.GhiChu, g.NgayTao,
                       pdc.NguoiLienHe, kh.TenKH, kh.SDT, ISNULL(nv.TenNV, N'') AS TenNVDuyet
                FROM GiaoDichThanhToan g
                JOIN PhieuDatCho pdc ON g.MaDatCho = pdc.MaDatCho
                JOIN KhachHang kh ON pdc.MaKH = kh.MaKH
                LEFT JOIN NhanVien nv ON g.MaNV_Duyet = nv.MaNV
                WHERE g.AnhChuyenKhoanUrl IS NOT NULL OR g.TrangThai IN (N'Chờ duyệt', N'Chờ thanh toán')
                ORDER BY CASE WHEN g.TrangThai = N'Chờ duyệt' THEN 0 WHEN g.TrangThai = N'Chờ thanh toán' THEN 1 ELSE 2 END,
                         ISNULL(g.NgayGuiMinhChung, g.NgayTao) DESC;");
            ViewBag.DanhSachHuyDoi = DatabaseHelper.ExecuteQuery("SELECT TOP 30 * FROM YeuCauHuyDoiVe ORDER BY NgayYeuCau DESC");
            ViewBag.DanhSachKhuyenMai = DatabaseHelper.ExecuteQuery("SELECT * FROM KhuyenMai ORDER BY NgayKetThuc DESC");
            ViewBag.DanhSachNhanVien = DatabaseHelper.ExecuteQuery("SELECT nv.*, vt.TenRole FROM NhanVien nv JOIN VaiTro vt ON nv.RoleID = vt.RoleID");
            ViewBag.DanhSachDanhGia = DatabaseHelper.ExecuteQuery("SELECT dg.*, kh.TenKH FROM DanhGiaChuyenBay dg JOIN KhachHang kh ON dg.MaKH = kh.MaKH ORDER BY dg.NgayDanhGia DESC");

            ViewBag.TuyenBays = DatabaseHelper.ExecuteQuery("SELECT MaTuyenBay FROM TuyenBay ORDER BY MaTuyenBay");
            ViewBag.MayBays = DatabaseHelper.ExecuteQuery("SELECT MaMayBay, TenMayBay, MaHang FROM MayBay WHERE TrangThai = N'Sẵn sàng' ORDER BY MaHang, MaMayBay");

            return View();
        }

        [Authorize(Policy = AuthPolicies.QuanTri)]
        [HttpGet]
        public IActionResult AuditLog(string? hanhDong = null, string? bang = null, string? tuKhoa = null)
        {
            var dt = DatabaseHelper.ExecuteQuery(@"
                SELECT TOP 200 *
                FROM dbo.NhatKyHeThong
                WHERE (@HD IS NULL OR @HD = '' OR HanhDong LIKE '%' + @HD + '%')
                  AND (@Bang IS NULL OR @Bang = '' OR BangTacDong = @Bang)
                  AND (@TK IS NULL OR @TK = '' OR MaNguoiThucHien LIKE '%' + @TK + '%' OR KhoaBanGhi LIKE '%' + @TK + '%' OR TenNguoiThucHien LIKE N'%' + @TK + N'%')
                ORDER BY NgayTao DESC;",
                CommandType.Text,
                new SqlParameter("@HD", string.IsNullOrWhiteSpace(hanhDong) ? DBNull.Value : hanhDong.Trim()),
                new SqlParameter("@Bang", string.IsNullOrWhiteSpace(bang) ? DBNull.Value : bang.Trim()),
                new SqlParameter("@TK", string.IsNullOrWhiteSpace(tuKhoa) ? DBNull.Value : tuKhoa.Trim()));
            ViewBag.Logs = dt;
            ViewBag.HanhDong = hanhDong ?? "";
            ViewBag.Bang = bang ?? "";
            ViewBag.TuKhoa = tuKhoa ?? "";
            return View();
        }

        [Authorize(Policy = AuthPolicies.QuanTri)]
        [HttpGet]
        public IActionResult EmailQueue()
        {
            var dt = DatabaseHelper.ExecuteQuery("SELECT TOP 100 * FROM dbo.HangDoiEmail ORDER BY NgayTao DESC;");
            ViewBag.Emails = dt;
            return View();
        }

        [Authorize(Policy = AuthPolicies.VanHanh)]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> AddFlight(string maChuyenBay, string maTuyenBay, string maMayBay, DateTime ngayGioBay, DateTime ngayGioDenDK, decimal giaVeCoBan)
        {
            if (ngayGioDenDK <= ngayGioBay)
            {
                TempData["Error"] = "Thời gian hạ cánh phải sau giờ khởi hành.";
                return RedirectToAction("Dashboard");
            }

            try
            {
                int isIntl = Convert.ToInt32(DatabaseHelper.ExecuteScalar(@"
                    SELECT CASE WHEN sbDi.QuocGia <> N'Việt Nam' OR sbDen.QuocGia <> N'Việt Nam' THEN 1 ELSE 0 END
                    FROM TuyenBay tb
                    JOIN SanBay sbDi ON tb.MaSanBayDi = sbDi.MaSanBay
                    JOIN SanBay sbDen ON tb.MaSanBayDen = sbDen.MaSanBay
                    WHERE tb.MaTuyenBay = @MaTB",
                    CommandType.Text, new SqlParameter("@MaTB", maTuyenBay)));
                decimal minFare = isIntl == 1 ? FlightPricingHelper.InternationalMinBaseFare : FlightPricingHelper.DomesticMinBaseFare;
                if (giaVeCoBan < minFare || giaVeCoBan > FlightPricingHelper.MaxBaseFare)
                {
                    TempData["Error"] = $"Giá vé cơ bản {(isIntl == 1 ? "quốc tế" : "nội địa")} phải nằm trong khung hợp lý {minFare:N0}đ – {FlightPricingHelper.MaxBaseFare:N0}đ.";
                    return RedirectToAction("Dashboard");
                }
                int thoiGianBay = (int)(ngayGioDenDK - ngayGioBay).TotalMinutes;
                int tongGhe = Convert.ToInt32(DatabaseHelper.ExecuteScalar(
                    "SELECT TongSoGhe FROM MayBay WHERE MaMayBay = @MaMB",
                    CommandType.Text,
                    new SqlParameter("@MaMB", maMayBay)));

                string code = maChuyenBay.Trim().ToUpperInvariant();
                DatabaseHelper.ExecuteNonQuery(@"
                    INSERT INTO ChuyenBay (MaChuyenBay, MaTuyenBay, MaMayBay, NgayGioBay, NgayGioDenDK, ThoiGianBay, GiaVeCoBan, SoGheTrong, TrangThai)
                    VALUES (@MaCB, @MaTB, @MaMB, @GioBay, @GioDen, @ThoiGian, @Gia, @SoGhe, N'Đang mở bán')",
                    CommandType.Text,
                    new SqlParameter("@MaCB", code),
                    new SqlParameter("@MaTB", maTuyenBay),
                    new SqlParameter("@MaMB", maMayBay),
                    new SqlParameter("@GioBay", ngayGioBay),
                    new SqlParameter("@GioDen", ngayGioDenDK),
                    new SqlParameter("@ThoiGian", thoiGianBay),
                    new SqlParameter("@Gia", giaVeCoBan),
                    new SqlParameter("@SoGhe", tongGhe));

                await _audit.LogAsync("NV", User.GetUserId(), User.GetDisplayName(), "ADD_FLIGHT", "ChuyenBay", code,
                    null, new { maTuyenBay, maMayBay, ngayGioBay, ngayGioDenDK, giaVeCoBan }, ClientIp());
                TempData["Success"] = $"Đã thêm lịch chuyến bay {code} thành công!";
            }
            catch (Exception ex)
            {
                TempData["Error"] = "Lỗi thêm chuyến bay: " + ex.Message;
            }
            return RedirectToAction("Dashboard");
        }

        [Authorize(Policy = AuthPolicies.VanHanh)]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> UpdateFlightStatus(string maChuyenBay, string trangThai, decimal? giaMoi)
        {
            if (giaMoi.HasValue && giaMoi.Value > 0 && (giaMoi.Value < FlightPricingHelper.DomesticMinBaseFare || giaMoi.Value > FlightPricingHelper.MaxBaseFare))
            {
                TempData["Error"] = $"Giá vé cơ bản điều chỉnh phải từ {FlightPricingHelper.DomesticMinBaseFare:N0}đ đến {FlightPricingHelper.MaxBaseFare:N0}đ.";
                return RedirectToAction("Dashboard");
            }

            try
            {
                DatabaseHelper.ExecuteNonQuery(@"
                    UPDATE ChuyenBay
                    SET TrangThai = @TT,
                        GiaVeCoBan = CASE WHEN @Gia IS NOT NULL AND @Gia > 0 THEN @Gia ELSE GiaVeCoBan END
                    WHERE MaChuyenBay = @MaCB;",
                    CommandType.Text,
                    new SqlParameter("@TT", trangThai),
                    new SqlParameter("@Gia", giaMoi.HasValue ? giaMoi.Value : DBNull.Value),
                    new SqlParameter("@MaCB", maChuyenBay));
                await _audit.LogAsync("NV", User.GetUserId(), User.GetDisplayName(), "UPDATE_FLIGHT_STATUS", "ChuyenBay", maChuyenBay,
                    null, new { trangThai, giaMoi }, ClientIp());
                TempData["Success"] = $"Đã cập nhật chuyến bay {maChuyenBay} -> {trangThai}.";
            }
            catch (Exception ex)
            {
                TempData["Error"] = "Lỗi cập nhật chuyến bay: " + ex.Message;
            }
            return RedirectToAction("Dashboard");
        }

        [Authorize(Policy = AuthPolicies.QuanTri)]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> AddPromo(string maKM, string tenKM, decimal phanTramGiam, decimal giamToiDa, decimal donHangToiThieu, int soLuong, DateTime ngayKetThuc, DateTime? ngayBatDau = null)
        {
            if (phanTramGiam <= 0 || phanTramGiam > 50 || giamToiDa < 50000 || donHangToiThieu < 500000 || soLuong <= 0)
            {
                TempData["Error"] = "Thông số Voucher chưa hợp lý (% giảm 1–50%, giảm tối đa >= 50.000đ, đơn tối thiểu >= 500.000đ).";
                return RedirectToAction("Dashboard");
            }

            try
            {
                string code = maKM.Trim().ToUpperInvariant();
                DateTime startDate = ngayBatDau?.Date ?? DateTime.Today;
                DatabaseHelper.ExecuteNonQuery(@"
                    INSERT INTO KhuyenMai (MaKM, TenKM, PhanTramGiam, GiamToiDa, DonHangToiThieu, SoLuong, NgayBatDau, NgayKetThuc, TrangThai)
                    VALUES (@MaKM, @TenKM, @PT, @Max, @Min, @SL, @Start, @End, 1)",
                    CommandType.Text,
                    new SqlParameter("@MaKM", code),
                    new SqlParameter("@TenKM", tenKM.Trim()),
                    new SqlParameter("@PT", phanTramGiam),
                    new SqlParameter("@Max", giamToiDa),
                    new SqlParameter("@Min", donHangToiThieu),
                    new SqlParameter("@SL", soLuong),
                    new SqlParameter("@Start", startDate),
                    new SqlParameter("@End", ngayKetThuc.Date));

                await _audit.LogAsync("NV", User.GetUserId(), User.GetDisplayName(), "ADD_PROMO", "KhuyenMai", code,
                    null, new { tenKM, phanTramGiam, giamToiDa, startDate, ngayKetThuc }, ClientIp());
                TempData["Success"] = $"Đã phát hành mã khuyến mãi {code}!";
            }
            catch (Exception ex)
            {
                TempData["Error"] = "Lỗi tạo khuyến mãi: " + ex.Message;
            }
            return RedirectToAction("Dashboard");
        }

        [Authorize(Policy = AuthPolicies.QuanTri)]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> TogglePromo(string maKM)
        {
            DatabaseHelper.ExecuteNonQuery("UPDATE KhuyenMai SET TrangThai = CASE WHEN TrangThai = 1 THEN 0 ELSE 1 END WHERE MaKM = @MaKM",
                CommandType.Text, new SqlParameter("@MaKM", maKM));
            await _audit.LogAsync("NV", User.GetUserId(), User.GetDisplayName(), "TOGGLE_PROMO", "KhuyenMai", maKM, null, null, ClientIp());
            TempData["Success"] = $"Đã cập nhật trạng thái mã khuyến mãi {maKM}!";
            return RedirectToAction("Dashboard");
        }

        [Authorize(Policy = AuthPolicies.QuanTri)]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ToggleStaff(string maNV)
        {
            if (maNV == "NV001" || string.Equals(maNV, User.GetUserId(), StringComparison.OrdinalIgnoreCase))
            {
                TempData["Error"] = "Không thể khóa tài khoản quản trị gốc hoặc tự khóa chính mình!";
                return RedirectToAction("Dashboard");
            }

            DatabaseHelper.ExecuteNonQuery("UPDATE NhanVien SET TrangThai = CASE WHEN TrangThai = 1 THEN 0 ELSE 1 END WHERE MaNV = @MaNV",
                CommandType.Text, new SqlParameter("@MaNV", maNV));
            await _audit.LogAsync("NV", User.GetUserId(), User.GetDisplayName(), "TOGGLE_STAFF", "NhanVien", maNV, null, null, ClientIp());
            TempData["Success"] = $"Đã cập nhật trạng thái tài khoản nhân viên {maNV}!";
            return RedirectToAction("Dashboard");
        }

        [Authorize(Policy = AuthPolicies.QuanTri)]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> RunCleanupCursor()
        {
            try
            {
                var dt = DatabaseHelper.ExecuteQuery("sp_TuDongHuyDonGiuChoHetHan_Cursor", CommandType.StoredProcedure);
                await _audit.LogAsync("NV", User.GetUserId(), User.GetDisplayName(), "RUN_CLEANUP_CURSOR", "PhieuDatCho", "BATCH", null, new { ReleasedCount = dt.Rows.Count }, ClientIp());
                TempData["Success"] = $"Đã quét giải phóng {dt.Rows.Count} ghế từ các đơn đặt chỗ quá hạn thanh toán 15 phút!";
            }
            catch (Exception ex)
            {
                TempData["Error"] = ex.Message;
            }
            return RedirectToAction("Dashboard");
        }

        [Authorize(Policy = AuthPolicies.ThuNgan)]
        [HttpGet]
        public IActionResult RevenueReport(int? thang, int? nam)
        {
            DataTable dtHang;
            DataTable dtTuyen;
            if (thang.HasValue && nam.HasValue)
            {
                dtHang = DatabaseHelper.ExecuteQuery(@"
                    SELECT hhk.MaHang, hhk.TenHang,
                           COUNT(v.MaVe) AS TongSoVeDaBan,
                           ISNULL(SUM(v.GiaVe), 0) AS TongDoanhThuVe
                    FROM HangHangKhong hhk
                    LEFT JOIN MayBay mb ON hhk.MaHang = mb.MaHang
                    LEFT JOIN ChuyenBay cb ON mb.MaMayBay = cb.MaMayBay
                    LEFT JOIN VeMayBay v ON cb.MaChuyenBay = v.MaChuyenBay
                        AND v.TrangThai IN (N'Đã xuất vé', N'Đã Check-in')
                        AND EXISTS (
                            SELECT 1 FROM HoaDon hd
                            WHERE hd.MaDatCho = v.MaDatCho AND hd.TrangThai = N'Đã thanh toán'
                              AND MONTH(hd.NgayThanhToan) = @Thang AND YEAR(hd.NgayThanhToan) = @Nam
                        )
                    GROUP BY hhk.MaHang, hhk.TenHang
                    ORDER BY TongDoanhThuVe DESC;",
                    CommandType.Text,
                    new SqlParameter("@Thang", thang.Value),
                    new SqlParameter("@Nam", nam.Value));

                dtTuyen = DatabaseHelper.ExecuteQuery(@"
                    SELECT TOP 10 tb.MaTuyenBay,
                           sbDi.ThanhPho + N' → ' + sbDen.ThanhPho AS ChangBay,
                           COUNT(v.MaVe) AS SoLuongVeBan,
                           ISNULL(SUM(v.GiaVe), 0) AS TongDoanhThu
                    FROM TuyenBay tb
                    JOIN SanBay sbDi ON tb.MaSanBayDi = sbDi.MaSanBay
                    JOIN SanBay sbDen ON tb.MaSanBayDen = sbDen.MaSanBay
                    JOIN ChuyenBay cb ON tb.MaTuyenBay = cb.MaTuyenBay
                    JOIN VeMayBay v ON cb.MaChuyenBay = v.MaChuyenBay
                    JOIN HoaDon hd ON v.MaDatCho = hd.MaDatCho
                    WHERE v.TrangThai IN (N'Đã xuất vé', N'Đã Check-in')
                      AND hd.TrangThai = N'Đã thanh toán'
                      AND MONTH(hd.NgayThanhToan) = @Thang AND YEAR(hd.NgayThanhToan) = @Nam
                    GROUP BY tb.MaTuyenBay, sbDi.ThanhPho, sbDen.ThanhPho
                    ORDER BY TongDoanhThu DESC;",
                    CommandType.Text,
                    new SqlParameter("@Thang", thang.Value),
                    new SqlParameter("@Nam", nam.Value));
            }
            else
            {
                dtHang = DatabaseHelper.ExecuteQuery("SELECT * FROM vw_BaoCaoDoanhThuTheoHang ORDER BY TongDoanhThuVe DESC");
                dtTuyen = DatabaseHelper.ExecuteQuery("SELECT * FROM vw_TopTuyenBayDatNhieuNhat");
            }

            ViewBag.Thang = thang;
            ViewBag.Nam = nam;
            ViewBag.DoanhThuTheoHang = dtHang;
            ViewBag.TopTuyenBay = dtTuyen;
            ViewBag.NguoiLap = $"{User.GetDisplayName()} ({User.GetUserId()})";
            ViewBag.VaiTro = User.GetRoleName();
            return View("RevenueReport");
        }

        [Authorize(Policy = AuthPolicies.ThuNgan)]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ApprovePayment(string maGiaoDich, bool chapNhan, string? lyDoTuChoi, string? returnUrl = null)
        {
            string maNV = User.GetUserId()!;
            string tenNV = User.GetDisplayName();
            string newHd = "HD" + DateTime.Now.ToString("yyMMddHHmm") + Random.Shared.Next(100, 999);
            if (newHd.Length > 15) newHd = newHd[..15];

            using var conn = new SqlConnection(_connStr);
            await conn.OpenAsync();
            try
            {
                string maDatCho = "";
                using (var cmd = new SqlCommand("sp_DuyetThanhToanChuyenKhoan", conn))
                {
                    cmd.CommandType = CommandType.StoredProcedure;
                    cmd.Parameters.AddWithValue("@MaGiaoDich", maGiaoDich);
                    cmd.Parameters.AddWithValue("@MaNV", maNV);
                    cmd.Parameters.AddWithValue("@ChapNhan", chapNhan ? 1 : 0);
                    cmd.Parameters.AddWithValue("@LyDoTuChoi", string.IsNullOrWhiteSpace(lyDoTuChoi) ? DBNull.Value : lyDoTuChoi.Trim());
                    cmd.Parameters.AddWithValue("@MaHDMoi", newHd);
                    using var rd = await cmd.ExecuteReaderAsync();
                    do
                    {
                        if (rd.FieldCount >= 4 && await rd.ReadAsync())
                        {
                            maDatCho = rd.GetString(0);
                            break;
                        }
                    } while (await rd.NextResultAsync());
                }

                if (!string.IsNullOrEmpty(maDatCho))
                {
                    string? maKH = null;
                    using (var qKH = new SqlCommand("SELECT MaKH FROM PhieuDatCho WHERE MaDatCho = @Ma;", conn))
                    {
                        qKH.Parameters.AddWithValue("@Ma", maDatCho);
                        maKH = (await qKH.ExecuteScalarAsync())?.ToString();
                    }

                    await _assignment.CapNhatTrangThaiAsync("DUYET_CHUYEN_KHOAN", maGiaoDich, "Hoàn tất", maNV,
                        chapNhan ? $"Đã duyệt bởi {tenNV}" : $"Từ chối: {lyDoTuChoi}");

                    await _audit.LogAsync("NV", maNV, tenNV, chapNhan ? "APPROVE_PAYMENT" : "REJECT_PAYMENT",
                        "GiaoDichThanhToan", maGiaoDich, null, new { maDatCho, chapNhan, lyDoTuChoi }, ClientIp());

                    if (chapNhan)
                    {
                        var legsSeats = new List<(string MaCB, int MaGhe)>();
                        using (var qSeats = new SqlCommand("SELECT MaChuyenBay, MaGhe FROM VeMayBay WHERE MaDatCho = @Ma AND MaGhe IS NOT NULL", conn))
                        {
                            qSeats.Parameters.AddWithValue("@Ma", maDatCho);
                            using var rd = await qSeats.ExecuteReaderAsync();
                            while (await rd.ReadAsync()) legsSeats.Add((rd.GetString(0), rd.GetInt32(1)));
                        }
                        foreach (var g in legsSeats.GroupBy(x => x.MaCB))
                        {
                            await _seatService.BroadcastSeatChangeAsync(g.Key, g.Select(x => x.MaGhe), true, "sold",
                                $"Vé PNR {maDatCho} đã được Thu ngân {tenNV} duyệt thanh toán.");
                        }

                        await _hubContext.Clients.Group($"PAYMENT_{maDatCho}").SendAsync("PaymentStatusUpdated", new
                        {
                            maDatCho,
                            status = "Thành công",
                            message = $"Thu ngân {tenNV} đã duyệt chuyển khoản và xuất vé điện tử!"
                        });

                        if (!string.IsNullOrEmpty(maKH))
                        {
                            await _notification.GuiAsync("KH", maKH, "DUYET_CHUYEN_KHOAN",
                                $"Chuyển khoản PNR {maDatCho} đã được duyệt",
                                $"Thu ngân {tenNV} ({maNV}) đã xác nhận thanh toán cho đơn {maDatCho}. Vé điện tử và hóa đơn đã sẵn sàng!",
                                $"/Booking/Lookup?maDatCho={maDatCho}",
                                maDatCho,
                                "Thông tin",
                                guiEmail: true);
                        }

                        TempData["Success"] = $"Đã duyệt thanh toán {maGiaoDich} (PNR {maDatCho}) và xuất vé / hóa đơn thành công!";
                    }
                    else
                    {
                        string reasonText = string.IsNullOrWhiteSpace(lyDoTuChoi)
                            ? "Ảnh xác nhận chuyển khoản chưa hợp lệ, vui lòng gửi lại!"
                            : $"Minh chứng bị từ chối: {lyDoTuChoi.Trim()}";

                        await _hubContext.Clients.Group($"PAYMENT_{maDatCho}").SendAsync("PaymentStatusUpdated", new
                        {
                            maDatCho,
                            status = "Từ chối",
                            message = reasonText
                        });

                        if (!string.IsNullOrEmpty(maKH))
                        {
                            await _notification.GuiAsync("KH", maKH, "TU_CHOI_CHUYEN_KHOAN",
                                $"Minh chứng chuyển khoản PNR {maDatCho} bị từ chối",
                                $"{reasonText} (Người kiểm tra: {tenNV}). Vui lòng tải lại ảnh biên lai trong 15 phút.",
                                $"/Booking/Payment?maDatCho={maDatCho}&maGD={maGiaoDich}",
                                maDatCho,
                                "Cảnh báo",
                                guiEmail: true);
                        }

                        TempData["Success"] = $"Đã từ chối minh chứng {maGiaoDich} và thông báo khách tải lại ảnh.";
                    }
                }
            }
            catch (SqlException ex)
            {
                TempData["Error"] = "Lỗi xử lý duyệt chuyển khoản: " + ex.Message;
            }

            if (!string.IsNullOrWhiteSpace(returnUrl) && Url.IsLocalUrl(returnUrl))
                return Redirect(returnUrl);
            return RedirectToAction("Dashboard");
        }
    }
}
