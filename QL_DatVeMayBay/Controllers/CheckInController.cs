using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using QL_DatVeMayBay.Data;
using QL_DatVeMayBay.Security;
using QL_DatVeMayBay.Services;
using System.Data;

namespace QL_DatVeMayBay.Controllers
{
    public class CheckInController : Controller
    {
        private readonly IBookingService _bookingService;
        private readonly IPdfDocumentService _pdfService;
        private readonly IAuditService _audit;
        private readonly INotificationService _notification;

        public CheckInController(
            IBookingService bookingService,
            IPdfDocumentService pdfService,
            IAuditService audit,
            INotificationService notification)
        {
            _bookingService = bookingService;
            _pdfService = pdfService;
            _audit = audit;
            _notification = notification;
        }

        private string ClientIp() => HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";

        [HttpGet]
        public async Task<IActionResult> Index(string? maDatCho, string? tenHanhKhach, string? soGiayTo)
        {
            if (!string.IsNullOrWhiteSpace(maDatCho))
            {
                string pnr = maDatCho.Trim().ToUpperInvariant();
                bool isOwnerOrStaff = await _bookingService.CanAccessBookingAsync(User, pnr, ClientIp());

                // Khách vãng lai bắt buộc nhập đúng Họ tên hành khách + Số giấy tờ (CCCD/Hộ chiếu) để chống tra cứu trái phép
                if (!isOwnerOrStaff && (string.IsNullOrWhiteSpace(tenHanhKhach) || string.IsNullOrWhiteSpace(soGiayTo)))
                {
                    ViewBag.Error = "Vui lòng đăng nhập tài khoản đặt vé, hoặc nhập chính xác cả Họ tên hành khách và Số giấy tờ (CCCD/Hộ chiếu) để làm thủ tục Check-in.";
                    return View();
                }

                string query = isOwnerOrStaff
                    ? @"SELECT * FROM vw_ChiTietVeVaHanhKhach
                        WHERE MaDatCho = @PNR
                          AND (@TenHK IS NULL OR UPPER(TenHanhKhach) LIKE N'%' + UPPER(@TenHK) + N'%')
                        ORDER BY HuongBay ASC, ThuTuChang ASC;"
                    : @"SELECT * FROM vw_ChiTietVeVaHanhKhach
                        WHERE MaDatCho = @PNR
                          AND UPPER(LTRIM(RTRIM(TenHanhKhach))) = UPPER(LTRIM(RTRIM(@TenHK)))
                          AND UPPER(LTRIM(RTRIM(SoGiayTo))) = UPPER(LTRIM(RTRIM(@SoGT)))
                        ORDER BY HuongBay ASC, ThuTuChang ASC;";

                DataTable dt = DatabaseHelper.ExecuteQuery(
                    query,
                    CommandType.Text,
                    new SqlParameter("@PNR", pnr),
                    new SqlParameter("@TenHK", string.IsNullOrWhiteSpace(tenHanhKhach) ? DBNull.Value : tenHanhKhach.Trim()),
                    new SqlParameter("@SoGT", string.IsNullOrWhiteSpace(soGiayTo) ? DBNull.Value : soGiayTo.Trim())
                );

                if (dt.Rows.Count > 0)
                    ViewBag.DanhSachVe = dt;
                else
                    ViewBag.Error = "Không tìm thấy vé phù hợp với mã PNR và thông tin hành khách đã xác thực!";
            }
            return View();
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ConfirmCheckIn(string maVe, string maDatCho, string? tenHanhKhach, string? soGiayTo)
        {
            try
            {
                string pnr = maDatCho.Trim().ToUpperInvariant();
                bool isOwnerOrStaff = await _bookingService.CanAccessTicketAsync(User, maVe, ClientIp());

                DataTable dt = DatabaseHelper.ExecuteQuery(
                    "SELECT v.*, pdc.MaKH FROM vw_ChiTietVeVaHanhKhach v JOIN PhieuDatCho pdc ON v.MaDatCho = pdc.MaDatCho WHERE v.MaVe = @MaVe AND v.MaDatCho = @PNR",
                    CommandType.Text,
                    new SqlParameter("@MaVe", maVe),
                    new SqlParameter("@PNR", pnr));

                if (dt.Rows.Count == 0)
                    throw new Exception("Không tìm thấy thông tin vé hợp lệ!");

                DataRow row = dt.Rows[0];
                if (!isOwnerOrStaff)
                {
                    bool docMatch = !string.IsNullOrWhiteSpace(soGiayTo) &&
                                    string.Equals(row["SoGiayTo"]?.ToString()?.Trim(), soGiayTo.Trim(), StringComparison.OrdinalIgnoreCase) &&
                                    !string.IsNullOrWhiteSpace(tenHanhKhach) &&
                                    string.Equals(row["TenHanhKhach"]?.ToString()?.Trim(), tenHanhKhach.Trim(), StringComparison.OrdinalIgnoreCase);
                    if (!docMatch)
                        return Forbid();
                }

                string trangThai = row["TrangThaiVe"].ToString()!;
                if (trangThai != "Đã xuất vé")
                    throw new Exception($"Vé đang ở trạng thái '{trangThai}', không thể thực hiện Check-in!");

                DateTime gioBay = Convert.ToDateTime(row["NgayGioBay"]);
                double gioConLai = (gioBay - DateTime.Now).TotalHours;
                if (gioConLai < 1.0)
                    throw new Exception("Quầy làm thủ tục trực tuyến đã đóng (trước giờ cất cánh dưới 60 phút). Vui lòng làm thủ tục trực tiếp tại sân bay!");
                if (gioConLai > 24.0)
                    throw new Exception($"Check-in trực tuyến chỉ mở trong vòng 24 giờ đến 1 giờ trước giờ bay (hiện còn {gioConLai:0.0} giờ). Vui lòng quay lại sau!");

                DatabaseHelper.ExecuteNonQuery(
                    "UPDATE VeMayBay SET TrangThai = N'Đã Check-in' WHERE MaVe = @MaVe AND TrangThai = N'Đã xuất vé'",
                    CommandType.Text,
                    new SqlParameter("@MaVe", maVe));

                string actorType = User.GetUserType() ?? "KH";
                string actorId = User.GetUserId() ?? row["MaKH"].ToString()!;
                string actorName = User.Identity?.IsAuthenticated == true ? User.GetDisplayName() : row["TenHanhKhach"].ToString()!;

                await _audit.LogAsync(actorType, actorId, actorName, "ONLINE_CHECKIN", "VeMayBay", maVe,
                    new { TrangThai = "Đã xuất vé" }, new { TrangThai = "Đã Check-in" }, ClientIp());

                await _notification.GuiAsync("KH", row["MaKH"].ToString()!, "CHECKIN_THANH_CONG",
                    $"Check-in thành công vé {maVe}",
                    $"Hành khách {row["TenHanhKhach"]} đã làm thủ tục chuyến {row["MaChuyenBay"]}, ghế {row["SoGhe"]}. Bạn có thể tải Thẻ lên tàu (Boarding Pass) ngay bây giờ.",
                    $"/CheckIn/BoardingPassPdf?maVe={maVe}",
                    maVe);

                TempData["Success"] = $"Check-in thành công cho vé {maVe}! Thẻ lên máy bay điện tử (Boarding Pass) đã sẵn sàng tải xuống.";
            }
            catch (Exception ex)
            {
                TempData["Error"] = ex.Message;
            }

            return RedirectToAction("Index", new { maDatCho, tenHanhKhach, soGiayTo });
        }

        [Authorize]
        [HttpGet]
        public async Task<IActionResult> BoardingPassPdf(string maVe)
        {
            if (string.IsNullOrWhiteSpace(maVe)) return NotFound();
            if (!await _bookingService.CanAccessTicketAsync(User, maVe, ClientIp()))
                return Forbid();

            DataTable dt = DatabaseHelper.ExecuteQuery(
                "SELECT * FROM vw_ChiTietVeVaHanhKhach WHERE MaVe = @MaVe;",
                CommandType.Text,
                new SqlParameter("@MaVe", maVe.Trim()));

            if (dt.Rows.Count == 0) return NotFound();
            DataRow v = dt.Rows[0];
            if (v["TrangThaiVe"].ToString() != "Đã Check-in")
            {
                TempData["Error"] = "Chỉ xuất Thẻ lên máy bay (Boarding Pass) sau khi vé đã Check-in.";
                return RedirectToAction("Index", new { maDatCho = v["MaDatCho"] });
            }

            DateTime gioBay = Convert.ToDateTime(v["NgayGioBay"]);
            string issuer = User.IsStaff() ? $"{User.GetDisplayName()} ({User.GetUserId()})" : "Online Check-in (Khách tự làm thủ tục)";

            var pdfModel = new PdfDocumentModel
            {
                LoaiChungTu = "BOARDING_PASS",
                MaThamChieu = maVe,
                TieuDe = "THẺ LÊN MÁY BAY (BOARDING PASS)",
                PhuDe = $"Chuyến bay {v["MaChuyenBay"]} • {v["MaSanBayDi"]} → {v["MaSanBayDen"]}",
                NguoiLap = issuer,
                NguoiDuyet = "Bộ phận Kiểm soát An ninh & Cổng lên tàu",
                NguoiNhan = v["TenHanhKhach"].ToString(),
                BaseVerifyUrl = $"{Request.Scheme}://{Request.Host}",
                ThongTinChung = new()
                {
                    ("Mã đặt chỗ (PNR)", v["MaDatCho"].ToString()!),
                    ("Mã vé điện tử", maVe),
                    ("Hành khách", $"{v["TenHanhKhach"]} ({v["LoaiHanhKhach"]})"),
                    ("Giấy tờ tùy thân", $"{v["LoaiGiayTo"]}: {v["SoGiayTo"]}"),
                    ("Chuyến bay / Hãng", $"{v["MaChuyenBay"]} — {v["HangBay"]}"),
                    ("Hành trình", $"{v["ThanhPhoDi"]} ({v["MaSanBayDi"]}) → {v["ThanhPhoDen"]} ({v["MaSanBayDen"]})"),
                    ("Giờ khởi hành", gioBay.ToString("HH:mm dd/MM/yyyy")),
                    ("Giờ lên tàu (Boarding)", gioBay.AddMinutes(-35).ToString("HH:mm dd/MM/yyyy")),
                    ("Số ghế / Hạng", $"{v["SoGhe"]} ({v["TenHangGhe"]})")
                },
                GhiChuChanTrang = new()
                {
                    "Vui lòng có mặt tại cửa khởi hành tối thiểu 35 phút trước giờ bay.",
                    "Cửa khởi hành đóng trước giờ bay 15 phút. Hành khách mang theo bản gốc CCCD/Hộ chiếu khớp thông tin trên thẻ."
                }
            };

            var (bytes, _) = await _pdfService.GenerateAsync(pdfModel);
            return File(bytes, "application/pdf", $"BoardingPass_{maVe}.pdf");
        }
    }
}
