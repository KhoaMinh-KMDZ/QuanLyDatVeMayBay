using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using QL_DatVeMayBay.Data;
using QL_DatVeMayBay.Security;
using QL_DatVeMayBay.Services;
using System.Data;

namespace QL_DatVeMayBay.Controllers
{
    public class UuDaiController : Controller
    {
        private readonly IPromotionLoyaltyService _promoService;
        private readonly IAuditService _audit;

        public UuDaiController(IPromotionLoyaltyService promoService, IAuditService audit)
        {
            _promoService = promoService;
            _audit = audit;
        }

        private string ClientIp() => HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";

        [HttpGet("/UuDai")]
        public IActionResult Index()
        {
            var dt = DatabaseHelper.ExecuteQuery(@"
                SELECT * FROM dbo.KhuyenMai
                WHERE TrangThai = 1 AND NgayKetThuc >= CAST(GETDATE() AS date)
                ORDER BY CASE WHEN LoaiKM = 'FLASH_SALE' THEN 0 ELSE 1 END, NgayKetThuc ASC;");
            ViewBag.Vouchers = dt;

            if (User.IsCustomer())
            {
                string maKH = User.GetUserId()!;
                var dtKh = DatabaseHelper.ExecuteQuery("SELECT HangThanhVien, TongDiem FROM dbo.KhachHang WHERE MaKH = @KH;",
                    CommandType.Text, new SqlParameter("@KH", maKH));
                if (dtKh.Rows.Count > 0)
                {
                    ViewBag.HangThanhVien = dtKh.Rows[0]["HangThanhVien"].ToString();
                    ViewBag.TongDiem = Convert.ToInt32(dtKh.Rows[0]["TongDiem"]);
                }
                ViewBag.LichSuDiem = DatabaseHelper.ExecuteQuery("SELECT TOP 20 * FROM dbo.DiemThuong WHERE MaKH = @KH ORDER BY NgayTao DESC;",
                    CommandType.Text, new SqlParameter("@KH", maKH));
            }
            return View();
        }

        [Authorize(Policy = AuthPolicies.KhachHang)]
        [HttpPost("/UuDai/DoiDiem")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> DoiDiem(int soDiem)
        {
            var (ok, msg, _) = await _promoService.RedeemPointsForVoucherAsync(User.GetUserId()!, soDiem, ClientIp());
            if (ok) TempData["Success"] = msg; else TempData["Error"] = msg;
            return RedirectToAction("Index");
        }

        [HttpGet("/UuDai/KiemTraMa")]
        public async Task<IActionResult> KiemTraMa(decimal tongTien, string? maTuyenBay = null, string? maHang = null)
        {
            string? maKH = User.IsCustomer() ? User.GetUserId() : null;
            var list = await _promoService.EvaluateVouchersForOrderAsync(maKH, tongTien, maTuyenBay, maHang);
            return Json(list);
        }

        // =========================================================================
        // ADMIN: QUẢN TRỊ KHUYẾN MÃI & BÁO CÁO HIỆU QUẢ (/Admin/KhuyenMai)
        // =========================================================================
        [Authorize(Policy = AuthPolicies.QuanTri)]
        [HttpGet("/Admin/KhuyenMai")]
        public IActionResult AdminIndex()
        {
            ViewBag.Promos = DatabaseHelper.ExecuteQuery(@"
                SELECT km.*,
                       ISNULL((SELECT SUM(ls.SoTienGiam) FROM dbo.LichSuDungKhuyenMai ls WHERE ls.MaKM = km.MaKM AND ls.TrangThai = N'Đã dùng'), 0) AS TongTienDaGiam,
                       ISNULL((SELECT SUM(pdc.TongTienSauGiam) FROM dbo.PhieuDatCho pdc WHERE pdc.MaKM = km.MaKM AND pdc.TrangThai = N'Đã thanh toán'), 0) AS DoanhThuPhatSinh
                FROM dbo.KhuyenMai km
                ORDER BY km.TrangThai DESC, km.NgayKetThuc DESC;");
            return View();
        }

        [Authorize(Policy = AuthPolicies.QuanTri)]
        [HttpPost("/Admin/KhuyenMai/Save")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> SavePromo(
            string maKM, string tenKM, string loaiKM, decimal phanTramGiam, decimal giaTriGiam,
            decimal giamToiDa, decimal donHangToiThieu, int soLuong, int gioiHanMoiKhach,
            DateTime ngayBatDau, DateTime ngayKetThuc, string? apDungChoTuyen, string? apDungChoHang,
            string? doiTuong, string? moTa)
        {
            if (ngayKetThuc < ngayBatDau)
            {
                TempData["Error"] = "Ngày kết thúc phải lớn hơn hoặc bằng ngày bắt đầu.";
                return RedirectToAction("AdminIndex");
            }
            string code = maKM.Trim().ToUpperInvariant();
            DatabaseHelper.ExecuteNonQuery(@"
                MERGE dbo.KhuyenMai AS t USING (SELECT @Ma AS Ma) AS s ON t.MaKM = s.Ma
                WHEN MATCHED THEN UPDATE SET TenKM=@Ten, LoaiKM=@Loai, PhanTramGiam=@PT, GiaTriGiam=@GT, GiamToiDa=@Max, DonHangToiThieu=@Min,
                    SoLuong=@SL, GioiHanMoiKhach=@GH, NgayBatDau=@BD, NgayKetThuc=@KT, ApDungChoTuyen=@Tuyen, ApDungChoHang=@Hang, DoiTuong=@DT, MoTa=@MT
                WHEN NOT MATCHED THEN INSERT (MaKM, TenKM, LoaiKM, PhanTramGiam, GiaTriGiam, GiamToiDa, DonHangToiThieu, SoLuong, GioiHanMoiKhach, NgayBatDau, NgayKetThuc, ApDungChoTuyen, ApDungChoHang, DoiTuong, MoTa, TrangThai)
                VALUES (@Ma, @Ten, @Loai, @PT, @GT, @Max, @Min, @SL, @GH, @BD, @KT, @Tuyen, @Hang, @DT, @MT, 1);",
                CommandType.Text,
                new SqlParameter("@Ma", code), new SqlParameter("@Ten", tenKM.Trim()), new SqlParameter("@Loai", loaiKM),
                new SqlParameter("@PT", phanTramGiam), new SqlParameter("@GT", giaTriGiam), new SqlParameter("@Max", giamToiDa),
                new SqlParameter("@Min", donHangToiThieu), new SqlParameter("@SL", soLuong), new SqlParameter("@GH", Math.Max(1, gioiHanMoiKhach)),
                new SqlParameter("@BD", ngayBatDau.Date), new SqlParameter("@KT", ngayKetThuc.Date),
                new SqlParameter("@Tuyen", string.IsNullOrWhiteSpace(apDungChoTuyen) ? DBNull.Value : apDungChoTuyen.Trim().ToUpperInvariant()),
                new SqlParameter("@Hang", string.IsNullOrWhiteSpace(apDungChoHang) ? DBNull.Value : apDungChoHang.Trim().ToUpperInvariant()),
                new SqlParameter("@DT", string.IsNullOrWhiteSpace(doiTuong) ? "Tất cả" : doiTuong),
                new SqlParameter("@MT", string.IsNullOrWhiteSpace(moTa) ? DBNull.Value : moTa.Trim()));

            await _audit.LogAsync("NV", User.GetUserId(), User.GetDisplayName(), "SAVE_PROMO_V3", "KhuyenMai", code, null,
                new { tenKM, loaiKM, phanTramGiam, giaTriGiam, ngayBatDau, ngayKetThuc }, ClientIp());
            TempData["Success"] = $"Đã lưu chương trình khuyến mãi {code}!";
            return RedirectToAction("AdminIndex");
        }

        [Authorize(Policy = AuthPolicies.QuanTri)]
        [HttpPost("/Admin/KhuyenMai/Toggle")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> TogglePromo(string maKM)
        {
            DatabaseHelper.ExecuteNonQuery("UPDATE dbo.KhuyenMai SET TrangThai = CASE WHEN TrangThai = 1 THEN 0 ELSE 1 END WHERE MaKM = @Ma;",
                CommandType.Text, new SqlParameter("@Ma", maKM));
            await _audit.LogAsync("NV", User.GetUserId(), User.GetDisplayName(), "TOGGLE_PROMO", "KhuyenMai", maKM, null, null, ClientIp());
            TempData["Success"] = $"Đã cập nhật trạng thái mã {maKM}.";
            return RedirectToAction("AdminIndex");
        }
    }
}
