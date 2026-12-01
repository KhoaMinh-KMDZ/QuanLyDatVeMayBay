using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Data.SqlClient;
using QL_DatVeMayBay.Hubs;
using QL_DatVeMayBay.Security;
using QL_DatVeMayBay.Services;
using System.Data;

namespace QL_DatVeMayBay.Controllers
{
    public record PaymentWebhookPayload(
        string MaGiaoDich,
        string MaDatCho,
        string LoaiGiaoDich,
        decimal SoTien,
        string? PhuongThuc,
        string KetQua,
        long Timestamp,
        string Signature);

    public class PaymentController : Controller
    {
        private readonly string _connStr;
        private readonly IConfiguration _config;
        private readonly IPaymentGateway _gateway;
        private readonly IPaymentService _paymentService;
        private readonly IBookingService _bookingService;
        private readonly IAssignmentService _assignment;
        private readonly IAuditService _audit;
        private readonly IHubContext<SeatHub> _hubContext;
        private readonly IWebHostEnvironment _env;

        public PaymentController(
            IConfiguration config,
            IPaymentGateway gateway,
            IPaymentService paymentService,
            IBookingService bookingService,
            IAssignmentService assignment,
            IAuditService audit,
            IHubContext<SeatHub> hubContext,
            IWebHostEnvironment env)
        {
            _config = config;
            _connStr = config.GetConnectionString("DefaultConnection")!;
            _gateway = gateway;
            _paymentService = paymentService;
            _bookingService = bookingService;
            _assignment = assignment;
            _audit = audit;
            _hubContext = hubContext;
            _env = env;
        }

        private string ClientIp() => HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";

        [Authorize]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> UploadProof(
            string maGiaoDich,
            string maDatCho,
            string loaiGiaoDich,
            decimal soTien,
            string signature,
            IFormFile? proofImage,
            string? ghiChu)
        {
            if (!await _bookingService.CanAccessBookingAsync(User, maDatCho, ClientIp()))
                return Forbid();

            if (!_gateway.VerifySignature(maGiaoDich, maDatCho, soTien, loaiGiaoDich, signature))
            {
                TempData["Error"] = "Chữ ký xác thực giao dịch (HMAC) không hợp lệ!";
                return RedirectToAction("Payment", "Booking", new { maDatCho, maGD = maGiaoDich });
            }

            if (proofImage == null || proofImage.Length == 0)
            {
                TempData["Error"] = "Vui lòng chọn ảnh chụp màn hình / biên lai xác nhận chuyển khoản!";
                return RedirectToAction("Payment", "Booking", new { maDatCho, maGD = maGiaoDich });
            }

            if (proofImage.Length > 5 * 1024 * 1024)
            {
                TempData["Error"] = "Dung lượng ảnh xác nhận tối đa 5MB.";
                return RedirectToAction("Payment", "Booking", new { maDatCho, maGD = maGiaoDich });
            }

            string ext = Path.GetExtension(proofImage.FileName).ToLowerInvariant();
            if (ext is not (".jpg" or ".jpeg" or ".png" or ".webp"))
            {
                TempData["Error"] = "Chỉ chấp nhận file ảnh JPG, PNG hoặc WEBP.";
                return RedirectToAction("Payment", "Booking", new { maDatCho, maGD = maGiaoDich });
            }

            using var ms = new MemoryStream();
            await proofImage.CopyToAsync(ms);
            byte[] header = ms.ToArray();
            bool validImageBytes =
                (header.Length >= 3 && header[0] == 0xFF && header[1] == 0xD8 && header[2] == 0xFF) ||
                (header.Length >= 4 && header[0] == 0x89 && header[1] == 0x50 && header[2] == 0x4E && header[3] == 0x47) ||
                (header.Length >= 12 && header[0] == 'R' && header[1] == 'I' && header[2] == 'F' && header[3] == 'F'
                    && header[8] == 'W' && header[9] == 'E' && header[10] == 'B' && header[11] == 'P');
            if (!validImageBytes)
            {
                TempData["Error"] = "Tệp tải lên không phải ảnh hợp lệ (JPG/PNG/WEBP).";
                return RedirectToAction("Payment", "Booking", new { maDatCho, maGD = maGiaoDich });
            }

            string folder = Path.Combine(_env.WebRootPath, "uploads", "payment-proofs");
            Directory.CreateDirectory(folder);
            string safePrefix = string.Concat(maDatCho.Where(char.IsLetterOrDigit));
            string fileName = $"{safePrefix}_{DateTime.Now:yyyyMMddHHmmss}_{Guid.NewGuid():N}{ext}";
            string fullPath = Path.Combine(folder, fileName);
            await System.IO.File.WriteAllBytesAsync(fullPath, header);
            string relativeUrl = $"/uploads/payment-proofs/{fileName}";

            using var conn = new SqlConnection(_connStr);
            await conn.OpenAsync();
            try
            {
                using var cmd = new SqlCommand("sp_GuiMinhChungChuyenKhoan", conn);
                cmd.CommandType = CommandType.StoredProcedure;
                cmd.Parameters.AddWithValue("@MaGiaoDich", maGiaoDich);
                cmd.Parameters.AddWithValue("@AnhUrl", relativeUrl);
                cmd.Parameters.AddWithValue("@GhiChu", string.IsNullOrWhiteSpace(ghiChu) ? DBNull.Value : ghiChu.Trim());
                await cmd.ExecuteNonQueryAsync();

                // Tự động phân công giao dịch cho Nhân viên Thu ngân (RoleID = 2) kèm SLA 4 giờ + thông báo realtime
                var assign = await _assignment.PhanCongTuDongAsync(
                    "DUYET_CHUYEN_KHOAN",
                    maGiaoDich,
                    targetRoleId: 2,
                    tieuDeThongBao: $"Duyệt chuyển khoản {maDatCho} ({soTien:N0}đ)",
                    noiDungThongBao: $"Khách {User.GetDisplayName()} vừa tải ảnh minh chứng chuyển khoản cho PNR {maDatCho}, giao dịch {maGiaoDich}.",
                    duongDanXuLy: "/Admin/ThuNgan",
                    slaMinutesOverride: 240);

                await _hubContext.Clients.Group($"PAYMENT_{maDatCho}").SendAsync("PaymentStatusUpdated", new
                {
                    maDatCho,
                    status = "Chờ duyệt",
                    message = $"Đã nhận ảnh xác nhận chuyển khoản, đã phân công Thu ngân {assign.TenNVDuocGiao ?? "trực ca"} kiểm tra!"
                });

                await _audit.LogAsync(User.GetUserType() ?? "KH", User.GetUserId(), User.GetDisplayName(),
                    "UPLOAD_PAYMENT_PROOF", "GiaoDichThanhToan", maGiaoDich, null,
                    new { maDatCho, relativeUrl, assign.MaNVDuocGiao }, ClientIp());

                TempData["Success"] = $"Đã gửi ảnh xác nhận chuyển khoản cho mã PNR {maDatCho}! Giao dịch đã được giao cho Thu ngân {assign.TenNVDuocGiao ?? "trực ca"} kiểm tra và xuất vé.";
            }
            catch (SqlException ex)
            {
                TempData["Error"] = ex.Message;
            }

            return RedirectToAction("Payment", "Booking", new { maDatCho, maGD = maGiaoDich });
        }

        // Interactive Sandbox Callback (có AntiForgeryToken cho nút mô phỏng trên giao diện)
        [Authorize]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Callback(
            string maGiaoDich,
            string maDatCho,
            string loaiGiaoDich,
            decimal soTien,
            string phuongThuc,
            string ketQua,
            string signature)
        {
            if (!await _bookingService.CanAccessBookingAsync(User, maDatCho, ClientIp()))
                return Forbid();

            var res = await _paymentService.ConfirmTransactionAsync(
                maGiaoDich, maDatCho, loaiGiaoDich, soTien, phuongThuc, ketQua, signature, ClientIp());

            if (res.Success)
            {
                TempData["Success"] = res.IdempotentReplay
                    ? $"Giao dịch {maGiaoDich} đã được xử lý trước đó (Idempotent) cho PNR {maDatCho}."
                    : $"Thanh toán {phuongThuc} thành công! Vé/Dịch vụ cho mã đặt chỗ {maDatCho} đã được kích hoạt.";
                return RedirectToAction("Lookup", "Booking", new { maDatCho });
            }

            TempData["Error"] = res.ErrorMessage
                ?? $"Giao dịch {maGiaoDich} kết thúc với trạng thái: {res.FinalState}. Bạn có thể thử thanh toán lại trong thời gian giữ chỗ.";
            return RedirectToAction("Payment", "Booking", new { maDatCho, maGD = maGiaoDich });
        }

        // Endpoint Webhook thực tế cho cổng thanh toán bên ngoài (không dùng AntiForgery, bắt buộc HMAC + chống replay + IP allow-list)
        [AllowAnonymous]
        [IgnoreAntiforgeryToken]
        [HttpPost("/api/payment/webhook")]
        public async Task<IActionResult> Webhook([FromBody] PaymentWebhookPayload payload)
        {
            string ip = ClientIp();
            var allowedIps = _config.GetSection("PaymentGateway:AllowedWebhookIps").Get<string[]>();
            if (allowedIps != null && allowedIps.Length > 0 && !allowedIps.Contains(ip) && !allowedIps.Contains("*"))
            {
                await _audit.LogAsync("ANONYMOUS", null, "Webhook", "WEBHOOK_IP_REJECTED", "GiaoDichThanhToan", payload?.MaGiaoDich, null, new { IP = ip }, ip);
                return StatusCode(StatusCodes.Status403Forbidden, new { ok = false, error = "IP không nằm trong danh sách được phép." });
            }

            if (payload == null || string.IsNullOrWhiteSpace(payload.MaGiaoDich) || string.IsNullOrWhiteSpace(payload.MaDatCho))
                return BadRequest(new { ok = false, error = "Thiếu dữ liệu giao dịch." });

            // Chống replay bằng timestamp (mặc định dung sai ±300 giây)
            int tolerance = _config.GetValue<int>("PaymentGateway:WebhookToleranceSeconds", 300);
            long nowUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            if (Math.Abs(nowUnix - payload.Timestamp) > tolerance)
            {
                await _audit.LogAsync("ANONYMOUS", null, "Webhook", "WEBHOOK_REPLAY_EXPIRED", "GiaoDichThanhToan", payload.MaGiaoDich,
                    null, new { payload.Timestamp, Now = nowUnix }, ip);
                return Unauthorized(new { ok = false, error = "Timestamp webhook đã quá hạn (chống replay)." });
            }

            var res = await _paymentService.ConfirmTransactionAsync(
                payload.MaGiaoDich, payload.MaDatCho, payload.LoaiGiaoDich, payload.SoTien,
                payload.PhuongThuc ?? "VietQR Webhook", payload.KetQua, payload.Signature, ip);

            if (res.FinalState == "INVALID_SIGNATURE")
                return Unauthorized(new { ok = false, error = res.ErrorMessage });

            return Ok(new
            {
                ok = res.Success,
                maGiaoDich = payload.MaGiaoDich,
                maDatCho = payload.MaDatCho,
                trangThai = res.FinalState,
                idempotentReplay = res.IdempotentReplay,
                error = res.ErrorMessage
            });
        }
    }
}
