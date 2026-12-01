using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using QL_DatVeMayBay.Data;
using QL_DatVeMayBay.Security;
using QL_DatVeMayBay.Services;
using System.Data;

namespace QL_DatVeMayBay.Controllers
{
    public class StaffWorkflowController : Controller
    {
        private readonly IRefundService _refund;
        private readonly IStaffWorkflowService _wf;
        private readonly IAssignmentService _assignment;
        private readonly ITimelineService _timeline;
        private readonly IPdfDocumentService _pdf;
        private readonly IAuditService _audit;
        private readonly IFlightOperationService _flightOps;
        private readonly IBookingService _bookingService;

        public StaffWorkflowController(
            IRefundService refund,
            IStaffWorkflowService wf,
            IAssignmentService assignment,
            ITimelineService timeline,
            IPdfDocumentService pdf,
            IAuditService audit,
            IFlightOperationService flightOps,
            IBookingService bookingService)
        {
            _refund = refund;
            _wf = wf;
            _assignment = assignment;
            _timeline = timeline;
            _pdf = pdf;
            _audit = audit;
            _flightOps = flightOps;
            _bookingService = bookingService;
        }

        private string ClientIp() => HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";

        // =========================================================================
        // 4.10. VIỆC CỦA TÔI & VIỆC CỦA NHÓM (/Admin/ViecCuaToi)
        // =========================================================================
        [Authorize(Policy = AuthPolicies.NhanVien)]
        [HttpGet("/Admin/ViecCuaToi")]
        public IActionResult ViecCuaToi(string tab = "mine")
        {
            string maNV = User.GetUserId()!;
            int roleId = User.GetRoleId();
            bool isLead = User.IsTeamLead();

            ViewBag.Tab = tab;
            ViewBag.IsTeamLead = isLead;
            ViewBag.MyTasks = DatabaseHelper.ExecuteQuery(@"
                SELECT TOP 80 pc.*, ISNULL(nvG.TenNV, N'Hệ thống tự động') AS TenNVGiao,
                       DATEDIFF(MINUTE, GETDATE(), pc.HanXuLy) AS PhutConLai
                FROM dbo.PhanCongXuLy pc
                LEFT JOIN dbo.NhanVien nvG ON pc.MaNVPhanCong = nvG.MaNV
                WHERE pc.MaNVDuocGiao = @NV AND pc.TrangThai <> N'Chuyển giao'
                ORDER BY CASE WHEN pc.TrangThai = N'Quá hạn' THEN 0 WHEN pc.TrangThai = N'Đã giao' THEN 1 WHEN pc.TrangThai IN (N'Đã tiếp nhận', N'Đang xử lý') THEN 2 ELSE 3 END,
                         pc.HanXuLy ASC;",
                CommandType.Text, new SqlParameter("@NV", maNV));

            ViewBag.DoneToday = Convert.ToInt32(DatabaseHelper.ExecuteScalar(
                "SELECT COUNT(*) FROM dbo.PhanCongXuLy WHERE MaNVDuocGiao = @NV AND TrangThai = N'Hoàn tất' AND CAST(NgayHoanTat AS date) = CAST(GETDATE() AS date);",
                CommandType.Text, new SqlParameter("@NV", maNV)));
            ViewBag.OverdueMine = Convert.ToInt32(DatabaseHelper.ExecuteScalar(
                "SELECT COUNT(*) FROM dbo.PhanCongXuLy WHERE MaNVDuocGiao = @NV AND TrangThai = N'Quá hạn';",
                CommandType.Text, new SqlParameter("@NV", maNV)));
            object? avgObj = DatabaseHelper.ExecuteScalar(
                "SELECT AVG(CAST(DanhGiaSao AS float)) FROM dbo.YeuCauHuyDoiVe WHERE (MaNVXuLy = @NV OR MaNVDuyet = @NV) AND DanhGiaSao IS NOT NULL;",
                CommandType.Text, new SqlParameter("@NV", maNV));
            ViewBag.AvgRating = (avgObj == null || avgObj == DBNull.Value) ? (double?)null : Convert.ToDouble(avgObj);

            // WS-E: Chỉ số ưu tiên "Hôm nay tôi phải làm gì?" theo từng vai trò (1..6)
            var m = new Dictionary<string, object>();
            ViewBag.RoleId = roleId;
            if (roleId == 1) // Ban Giám Đốc
            {
                m["DoanhThuThang"] = Convert.ToDecimal(DatabaseHelper.ExecuteScalar("SELECT ISNULL(SUM(TongTien), 0) FROM dbo.HoaDon WHERE MONTH(NgayThanhToan)=MONTH(GETDATE()) AND YEAR(NgayThanhToan)=YEAR(GETDATE());"));
                m["QuaHanToanHeThong"] = Convert.ToInt32(DatabaseHelper.ExecuteScalar("SELECT COUNT(*) FROM dbo.PhanCongXuLy WHERE TrangThai = N'Quá hạn';"));
                m["ChoDuyetNgoaiLe"] = Convert.ToInt32(DatabaseHelper.ExecuteScalar("SELECT COUNT(*) FROM dbo.YeuCauHuyDoiVe WHERE TrangThai = N'Chờ duyệt';"));
                m["EmailLoi"] = Convert.ToInt32(DatabaseHelper.ExecuteScalar("SELECT COUNT(*) FROM dbo.HangDoiEmail WHERE TrangThai = N'Lỗi';"));
                m["TaiKhoanKhoa"] = Convert.ToInt32(DatabaseHelper.ExecuteScalar("SELECT COUNT(*) FROM dbo.KhachHang WHERE TrangThaiKhoa = 1 OR (KhoaDenLuc IS NOT NULL AND KhoaDenLuc > GETDATE());"));
                m["DeNghiCapQuyen"] = Convert.ToInt32(DatabaseHelper.ExecuteScalar("SELECT COUNT(*) FROM dbo.ThongBao WHERE LoaiThongBao = 'YEU_CAU_CAP_QUYEN' AND DaDoc = 0;"));
            }
            else if (roleId == 2) // Thu ngân
            {
                m["CKChoDuyet"] = Convert.ToInt32(DatabaseHelper.ExecuteScalar("SELECT COUNT(*) FROM dbo.GiaoDichThanhToan WHERE TrangThai = N'Chờ duyệt';"));
                m["HoanTienChoChi"] = Convert.ToInt32(DatabaseHelper.ExecuteScalar("SELECT COUNT(*) FROM dbo.HoanTien WHERE TrangThai = N'Chờ chi';"));
                object? caMo = DatabaseHelper.ExecuteScalar("SELECT TOP 1 MaKetCa FROM dbo.KetCaThuNgan WHERE MaNV = @NV AND TrangThai = N'Đang mở ca' ORDER BY MaKetCa DESC;", CommandType.Text, new SqlParameter("@NV", maNV));
                m["MaCaDangMo"] = (caMo == null || caMo == DBNull.Value) ? 0 : Convert.ToInt32(caMo);
            }
            else if (roleId == 3) // Bán vé
            {
                m["VeQuayHomNay"] = Convert.ToInt32(DatabaseHelper.ExecuteScalar("SELECT COUNT(*) FROM dbo.PhieuDatCho WHERE KenhDat = N'QUẦY' AND CAST(NgayDat AS date) = CAST(GETDATE() AS date);"));
                m["TongThuQuayHomNay"] = Convert.ToDecimal(DatabaseHelper.ExecuteScalar("SELECT ISNULL(SUM(TongTienSauGiam), 0) FROM dbo.PhieuDatCho WHERE KenhDat = N'QUẦY' AND CAST(NgayDat AS date) = CAST(GETDATE() AS date);"));
                m["PnrQuayGanNhat"] = DatabaseHelper.ExecuteScalar("SELECT TOP 1 MaDatCho FROM dbo.PhieuDatCho WHERE KenhDat = N'QUẦY' ORDER BY NgayDat DESC;")?.ToString() ?? "";
            }
            else if (roleId == 4) // CSKH
            {
                m["YeuCauChoXuLy"] = Convert.ToInt32(DatabaseHelper.ExecuteScalar("SELECT COUNT(*) FROM dbo.YeuCauHuyDoiVe WHERE TrangThai IN (N'Chờ tiếp nhận', N'Đã tiếp nhận', N'Đang thẩm định', N'Chờ duyệt');"));
                m["ChatChuaTraLoi"] = Convert.ToInt32(DatabaseHelper.ExecuteScalar("SELECT COUNT(*) FROM dbo.PhongChat WHERE TrangThai IN (N'Chờ tiếp nhận', N'Đang hỗ trợ');"));
                m["SuaThongTinCho"] = Convert.ToInt32(DatabaseHelper.ExecuteScalar("SELECT COUNT(*) FROM dbo.YeuCauSuaThongTin WHERE TrangThai = N'Chờ duyệt';"));
            }
            else if (roleId == 5) // Quản lý Vận hành
            {
                m["ChuyenBayHomNay"] = Convert.ToInt32(DatabaseHelper.ExecuteScalar("SELECT COUNT(*) FROM dbo.ChuyenBay WHERE CAST(NgayGioBay AS date) = CAST(GETDATE() AS date);"));
                m["SuCoDangMo"] = Convert.ToInt32(DatabaseHelper.ExecuteScalar("SELECT COUNT(*) FROM dbo.SuCoChuyenBay WHERE TrangThai <> N'Đã đóng';"));
                m["ChuyenHoanHuy"] = Convert.ToInt32(DatabaseHelper.ExecuteScalar("SELECT COUNT(*) FROM dbo.ChuyenBay WHERE TrangThai IN (N'Hoãn chuyến', N'Đã hủy');"));
            }
            else if (roleId == 6) // Nhân viên Sân bay
            {
                m["ChuyenSapBay6h"] = Convert.ToInt32(DatabaseHelper.ExecuteScalar("SELECT COUNT(*) FROM dbo.ChuyenBay WHERE NgayGioBay BETWEEN DATEADD(HOUR, -1, GETDATE()) AND DATEADD(HOUR, 6, GETDATE());"));
                m["VeDaCheckInHomNay"] = Convert.ToInt32(DatabaseHelper.ExecuteScalar("SELECT COUNT(*) FROM dbo.VeMayBay WHERE TrangThai = N'Đã Check-in' AND CAST(ISNULL(NgayCheckIn, GETDATE()) AS date) = CAST(GETDATE() AS date);"));
            }
            ViewBag.RoleMetrics = m;

            if (isLead)
            {
                ViewBag.TeamTasks = DatabaseHelper.ExecuteQuery(@"
                    SELECT TOP 100 pc.*, ISNULL(nvN.TenNV, N'Chưa giao') AS TenNVNhan, nvN.RoleID,
                           DATEDIFF(MINUTE, GETDATE(), pc.HanXuLy) AS PhutConLai
                    FROM dbo.PhanCongXuLy pc
                    LEFT JOIN dbo.NhanVien nvN ON pc.MaNVDuocGiao = nvN.MaNV
                    WHERE pc.TrangThai IN (N'Đã giao', N'Đã tiếp nhận', N'Đang xử lý', N'Chờ khách bổ sung', N'Quá hạn')
                      AND (@Role = 1 OR @Role = 5 OR nvN.RoleID = @Role)
                    ORDER BY CASE WHEN pc.TrangThai = N'Quá hạn' THEN 0 ELSE 1 END, pc.HanXuLy ASC;",
                    CommandType.Text, new SqlParameter("@Role", roleId));

                ViewBag.TeamMembers = DatabaseHelper.ExecuteQuery(@"
                    SELECT nv.MaNV, nv.TenNV, vt.TenRole
                    FROM dbo.NhanVien nv JOIN dbo.VaiTro vt ON nv.RoleID = vt.RoleID
                    WHERE nv.TrangThai = 1 AND (@Role = 1 OR @Role = 5 OR nv.RoleID = @Role)
                    ORDER BY nv.RoleID, nv.TenNV;",
                    CommandType.Text, new SqlParameter("@Role", roleId));
            }
            return View();
        }

        [Authorize(Policy = AuthPolicies.TruongNhom)]
        [HttpPost("/Admin/ViecCuaToi/Reassign")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ReassignTask(string loaiDoiTuong, string maDoiTuong, string maNVMoi, string? lyDo)
        {
            string link = loaiDoiTuong switch
            {
                "HUY_DOI_VE" => $"/Admin/YeuCau/ChiTiet/{maDoiTuong}",
                "HOAN_TIEN" or "DUYET_CHUYEN_KHOAN" => "/Admin/ThuNgan",
                "CHAT_HO_TRO" => $"/Admin/HoTro?maPhong={maDoiTuong}",
                "SU_CO_CHUYEN_BAY" => "/Admin/SuCo",
                _ => "/Admin/ViecCuaToi"
            };
            await _assignment.GiaoLaiThuCongAsync(loaiDoiTuong, maDoiTuong, maNVMoi, User.GetUserId()!, User.GetDisplayName(), lyDo, link, ClientIp());
            TempData["Success"] = $"Đã giao lại công việc {loaiDoiTuong} #{maDoiTuong} cho {maNVMoi} và gửi thông báo realtime!";
            return RedirectToAction("ViecCuaToi", new { tab = "team" });
        }

        // =========================================================================
        // 4.1, 4.2, 4.4. HÀNG ĐỢI YÊU CẦU CSKH: HỦY/ĐỔI VÉ & SỬA THÔNG TIN (/Admin/YeuCau)
        // =========================================================================
        [Authorize(Policy = AuthPolicies.CSKH)]
        [HttpGet("/Admin/YeuCau")]
        public IActionResult YeuCau(string tab = "huydoi", string? trangThai = null)
        {
            ViewBag.Tab = tab;
            ViewBag.TrangThai = trangThai ?? "";

            ViewBag.HuyDoiList = DatabaseHelper.ExecuteQuery(@"
                SELECT TOP 80 yc.*, v.MaDatCho, v.TenHanhKhach, v.MaChuyenBay, v.NgayGioBay, v.SoGhe, v.TenHangGhe,
                       ISNULL(nvXL.TenNV, N'Chưa giao') AS TenNVXuLy,
                       ISNULL(nvD.TenNV, N'—') AS TenNVDuyet
                FROM dbo.YeuCauHuyDoiVe yc
                JOIN dbo.vw_ChiTietVeVaHanhKhach v ON yc.MaVe = v.MaVe
                LEFT JOIN dbo.NhanVien nvXL ON yc.MaNVXuLy = nvXL.MaNV
                LEFT JOIN dbo.NhanVien nvD  ON yc.MaNVDuyet = nvD.MaNV
                WHERE (@TT IS NULL OR @TT = '' OR yc.TrangThai = @TT)
                ORDER BY CASE WHEN yc.TrangThai IN (N'Chờ duyệt', N'Chờ tiếp nhận', N'Đang chờ duyệt') THEN 0 ELSE 1 END, yc.NgayYeuCau DESC;",
                CommandType.Text, new SqlParameter("@TT", string.IsNullOrWhiteSpace(trangThai) ? DBNull.Value : trangThai));

            ViewBag.SuaThongTinList = DatabaseHelper.ExecuteQuery(@"
                SELECT TOP 60 s.*, kh.TenKH, ISNULL(nv.TenNV, N'Chưa giao') AS TenNVXuLy
                FROM dbo.YeuCauSuaThongTin s
                JOIN dbo.KhachHang kh ON s.MaKH = kh.MaKH
                LEFT JOIN dbo.NhanVien nv ON s.MaNVXuLy = nv.MaNV
                ORDER BY CASE WHEN s.TrangThai = N'Chờ tiếp nhận' THEN 0 ELSE 1 END, s.NgayYeuCau DESC;");
            return View();
        }

        [Authorize(Policy = AuthPolicies.NhanVien)]
        [HttpGet("/Admin/YeuCau/ChiTiet/{id:int}")]
        public async Task<IActionResult> ChiTietYeuCau(int id)
        {
            var dt = DatabaseHelper.ExecuteQuery(@"
                SELECT yc.*, v.MaDatCho, v.TenHanhKhach, v.SoGiayTo, v.LoaiGiayTo, v.MaChuyenBay, v.NgayGioBay,
                       v.MaSanBayDi, v.MaSanBayDen, v.SoGhe, v.TenHangGhe, v.TrangThaiVe,
                       kh.MaKH, kh.TenKH, kh.SDT, kh.Email, kh.HangThanhVien,
                       ISNULL(nvTN.TenNV, N'—') AS TenNVTiepNhan,
                       ISNULL(nvXL.TenNV, N'Chưa giao') AS TenNVXuLy,
                       ISNULL(nvD.TenNV, N'—') AS TenNVDuyet
                FROM dbo.YeuCauHuyDoiVe yc
                JOIN dbo.vw_ChiTietVeVaHanhKhach v ON yc.MaVe = v.MaVe
                JOIN dbo.PhieuDatCho pdc ON v.MaDatCho = pdc.MaDatCho
                JOIN dbo.KhachHang kh ON pdc.MaKH = kh.MaKH
                LEFT JOIN dbo.NhanVien nvTN ON yc.MaNVTiepNhan = nvTN.MaNV
                LEFT JOIN dbo.NhanVien nvXL ON yc.MaNVXuLy = nvXL.MaNV
                LEFT JOIN dbo.NhanVien nvD  ON yc.MaNVDuyet = nvD.MaNV
                WHERE yc.MaYeuCau = @Id;",
                CommandType.Text, new SqlParameter("@Id", id));
            if (dt.Rows.Count == 0) return NotFound();

            ViewBag.YeuCau = dt.Rows[0];
            ViewBag.Timeline = await _timeline.GetAsync("HUY_DOI_VE", id.ToString(), chiCongKhai: false);
            ViewBag.HoanTien = DatabaseHelper.ExecuteQuery(@"
                SELECT ht.*, ISNULL(nv.TenNV, N'Chưa chi') AS TenNVChi
                FROM dbo.HoanTien ht LEFT JOIN dbo.NhanVien nv ON ht.MaNVChi = nv.MaNV
                WHERE ht.MaYeuCau = @Id;", CommandType.Text, new SqlParameter("@Id", id));
            ViewBag.CskhList = DatabaseHelper.ExecuteQuery("SELECT MaNV, TenNV FROM dbo.NhanVien WHERE TrangThai = 1 AND RoleID IN (1, 4, 5) ORDER BY TenNV;");
            return View();
        }

        [Authorize(Policy = AuthPolicies.CSKH)]
        [HttpPost("/Admin/YeuCau/Accept")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> AcceptRequest(int maYeuCau)
        {
            var res = await _refund.StaffAcceptRequestAsync(maYeuCau, User.GetUserId()!, User.GetDisplayName(), ClientIp());
            TempData[res.Ok ? "Success" : "Error"] = res.Message;
            return RedirectToAction("ChiTietYeuCau", new { id = maYeuCau });
        }

        [Authorize(Policy = AuthPolicies.CSKH)]
        [HttpPost("/Admin/YeuCau/RequestMoreInfo")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> RequestMoreInfo(int maYeuCau, string noiDungYeuCau)
        {
            var res = await _refund.StaffRequestMoreInfoAsync(maYeuCau, User.GetUserId()!, User.GetDisplayName(), noiDungYeuCau, ClientIp());
            TempData[res.Ok ? "Success" : "Error"] = res.Message;
            return RedirectToAction("ChiTietYeuCau", new { id = maYeuCau });
        }

        [Authorize(Policy = AuthPolicies.NhanVien)]
        [HttpPost("/Admin/YeuCau/Approve")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ApproveRequest(int maYeuCau, decimal? phiPhatDieuChinh, string? lyDoNgoaiLe, string? ghiChu)
        {
            if (!User.HasStaffRole(4, 5)) return Forbid();
            var res = await _refund.StaffApproveOrEscalateAsync(maYeuCau, User.GetUserId()!, User.GetDisplayName(), User.IsTeamLead(), phiPhatDieuChinh, lyDoNgoaiLe, ghiChu, ClientIp());
            TempData[res.Ok ? "Success" : "Error"] = res.Message;
            return RedirectToAction("ChiTietYeuCau", new { id = maYeuCau });
        }

        [Authorize(Policy = AuthPolicies.NhanVien)]
        [HttpPost("/Admin/YeuCau/Reject")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> RejectRequest(int maYeuCau, string lyDoTuChoi)
        {
            if (!User.HasStaffRole(4, 5)) return Forbid();
            var res = await _refund.StaffRejectRequestAsync(maYeuCau, User.GetUserId()!, User.GetDisplayName(), lyDoTuChoi, ClientIp());
            TempData[res.Ok ? "Success" : "Error"] = res.Message;
            return RedirectToAction("ChiTietYeuCau", new { id = maYeuCau });
        }

        [Authorize(Policy = AuthPolicies.CSKH)]
        [HttpPost("/Admin/YeuCau/ProcessInfoEdit")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ProcessInfoEdit(int maYeuCauSua, bool chapNhan, string? ghiChu)
        {
            var (ok, msg) = await _wf.ProcessInfoEditRequestAsync(maYeuCauSua, chapNhan, ghiChu, User.GetUserId()!, User.GetDisplayName(), ClientIp());
            TempData[ok ? "Success" : "Error"] = msg;
            return RedirectToAction("YeuCau", new { tab = "suathongtin" });
        }

        // PDF Phiếu Hủy / Hoàn tiền (có đủ tên NV tiếp nhận, Người duyệt, Thu ngân chi!)
        [Authorize]
        [HttpGet("/Admin/YeuCau/PhieuPdf/{id:int}")]
        public async Task<IActionResult> PhieuYeuCauPdf(int id)
        {
            if (!await _bookingService.CanAccessRequestAsync(User, id, ClientIp())) return Forbid();

            var dt = DatabaseHelper.ExecuteQuery(@"
                SELECT yc.*, v.MaDatCho, v.TenHanhKhach, v.MaChuyenBay, v.NgayGioBay, v.MaSanBayDi, v.MaSanBayDen, v.SoGhe,
                       ISNULL(nvTN.TenNV + N' (' + yc.MaNVTiepNhan + N')', ISNULL(nvXL.TenNV + N' (' + yc.MaNVXuLy + N')', N'Chưa tiếp nhận')) AS NguoiTiepNhan,
                       ISNULL(nvD.TenNV + N' (' + yc.MaNVDuyet + N')', N'Chờ phê duyệt') AS NguoiDuyet,
                       ISNULL(nvChi.TenNV + N' (' + ht.MaNVChi + N')', N'Chưa chi hoàn') AS ThuNganChi,
                       ht.MaGiaoDichChi, ht.NgayChi
                FROM dbo.YeuCauHuyDoiVe yc
                JOIN dbo.vw_ChiTietVeVaHanhKhach v ON yc.MaVe = v.MaVe
                LEFT JOIN dbo.NhanVien nvTN ON yc.MaNVTiepNhan = nvTN.MaNV
                LEFT JOIN dbo.NhanVien nvXL ON yc.MaNVXuLy = nvXL.MaNV
                LEFT JOIN dbo.NhanVien nvD  ON yc.MaNVDuyet = nvD.MaNV
                LEFT JOIN dbo.HoanTien ht   ON ht.MaYeuCau = yc.MaYeuCau
                LEFT JOIN dbo.NhanVien nvChi ON ht.MaNVChi = nvChi.MaNV
                WHERE yc.MaYeuCau = @Id;", CommandType.Text, new SqlParameter("@Id", id));
            if (dt.Rows.Count == 0) return NotFound();
            DataRow r = dt.Rows[0];

            var model = new PdfDocumentModel
            {
                LoaiChungTu = r["LoaiYeuCau"].ToString() == "Hủy vé" ? "PHIEU_HOAN_HUY_VE" : "PHIEU_DOI_VE",
                MaThamChieu = $"YC-{id}",
                TieuDe = r["LoaiYeuCau"].ToString() == "Hủy vé" ? "PHIẾU XÁC NHẬN HỦY VÉ & HOÀN TIỀN" : "PHIẾU XÁC NHẬN ĐỔI VÉ / ĐỔI CHUYẾN",
                PhuDe = $"Mã yêu cầu #{id} • Vé {r["MaVe"]} • PNR {r["MaDatCho"]}",
                NguoiLap = r["NguoiTiepNhan"].ToString(),
                NguoiDuyet = $"{r["NguoiDuyet"]} | Chi hoàn: {r["ThuNganChi"]}",
                NguoiNhan = r["TenHanhKhach"].ToString(),
                TongTien = r["LoaiYeuCau"].ToString() == "Hủy vé" ? Convert.ToDecimal(r["SoTienHoan"]) : Convert.ToDecimal(r["PhiPhat"]) + Convert.ToDecimal(r["PhiChenhLech"]),
                BaseVerifyUrl = $"{Request.Scheme}://{Request.Host}",
                ThongTinChung = new()
                {
                    ("Mã yêu cầu / Trạng thái", $"#{id} — {r["TrangThai"]}"),
                    ("Hành khách / PNR", $"{r["TenHanhKhach"]} — {r["MaDatCho"]}"),
                    ("Chuyến bay / Ghế", $"{r["MaChuyenBay"]} ({r["MaSanBayDi"]} → {r["MaSanBayDen"]}) • Ghế {r["SoGhe"]}"),
                    ("Lý do", r["LyDo"].ToString()!),
                    ("NV CSKH tiếp nhận", r["NguoiTiepNhan"].ToString()!),
                    ("Người phê duyệt", r["NguoiDuyet"].ToString()!),
                    ("Thu ngân chi hoàn", $"{r["ThuNganChi"]} {(r["MaGiaoDichChi"] != DBNull.Value ? $"(Mã GD: {r["MaGiaoDichChi"]})" : "")}"),
                    ("Chi tiết tài chính", $"Giá gốc: {Convert.ToDecimal(r["SoTienGoc"]):N0}đ | Phí: {Convert.ToDecimal(r["PhiPhat"]):N0}đ | Hoàn: {Convert.ToDecimal(r["SoTienHoan"]):N0}đ")
                }
            };

            var (bytes, _) = await _pdf.GenerateAsync(model);
            return File(bytes, "application/pdf", $"PhieuYeuCau_{id}.pdf");
        }

        // Khách tự hủy yêu cầu, đánh giá xử lý, hoặc gửi yêu cầu sửa thông tin
        [Authorize(Policy = AuthPolicies.KhachHang)]
        [HttpPost("/Booking/WithdrawRequest")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> WithdrawRequest(int maYeuCau, string maDatCho)
        {
            var res = await _refund.CustomerCancelOwnRequestAsync(maYeuCau, User.GetUserId()!, User.GetDisplayName(), ClientIp());
            TempData[res.Ok ? "Success" : "Error"] = res.Message;
            return RedirectToAction("Lookup", "Booking", new { maDatCho });
        }

        [Authorize(Policy = AuthPolicies.KhachHang)]
        [HttpPost("/Booking/RateRequest")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> RateRequest(int maYeuCau, int soSao, string? nhanXet, string? maDatCho)
        {
            var res = await _refund.CustomerRateRequestAsync(maYeuCau, User.GetUserId()!, soSao, nhanXet);
            TempData[res.Ok ? "Success" : "Error"] = res.Message;
            return RedirectToAction("Lookup", "Booking", new { maDatCho });
        }

        [Authorize(Policy = AuthPolicies.KhachHang)]
        [HttpPost("/Booking/SubmitInfoEdit")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> SubmitInfoEdit(string maDatCho, string? maVe, string loaiSua, string giaTriMoi, string lyDo)
        {
            if (!await _bookingService.CanAccessBookingAsync(User, maDatCho, ClientIp())) return Forbid();
            var (ok, msg) = await _wf.SubmitInfoEditRequestAsync(maDatCho, maVe, loaiSua, giaTriMoi, lyDo, null, User.GetUserId()!, User.GetDisplayName(), ClientIp());
            TempData[ok ? "Success" : "Error"] = msg;
            return RedirectToAction("Lookup", "Booking", new { maDatCho });
        }

        // =========================================================================
        // 4.3 & 4.1(6). BÀN LÀM VIỆC THU NGÂN: DUYỆT CK + CHI HOÀN TIỀN (/Admin/ThuNgan)
        // =========================================================================
        [Authorize(Policy = AuthPolicies.ThuNgan)]
        [HttpGet("/Admin/ThuNgan")]
        public IActionResult ThuNgan()
        {
            ViewBag.TransferQueue = DatabaseHelper.ExecuteQuery(@"
                SELECT TOP 50 g.*, pdc.NguoiLienHe, kh.TenKH, kh.SDT,
                       ISNULL(nvL.TenNV, N'') AS TenNVDangXuLy,
                       ISNULL(nvD.TenNV, N'') AS TenNVDuyet
                FROM dbo.GiaoDichThanhToan g
                JOIN dbo.PhieuDatCho pdc ON g.MaDatCho = pdc.MaDatCho
                JOIN dbo.KhachHang kh ON pdc.MaKH = kh.MaKH
                LEFT JOIN dbo.NhanVien nvL ON g.MaNV_DangXuLy = nvL.MaNV
                LEFT JOIN dbo.NhanVien nvD ON g.MaNV_Duyet = nvD.MaNV
                WHERE g.AnhChuyenKhoanUrl IS NOT NULL OR g.TrangThai IN (N'Chờ duyệt', N'Chờ thanh toán')
                ORDER BY CASE WHEN g.TrangThai = N'Chờ duyệt' THEN 0 ELSE 1 END, ISNULL(g.NgayGuiMinhChung, g.NgayTao) DESC;");

            ViewBag.RefundQueue = DatabaseHelper.ExecuteQuery(@"
                SELECT TOP 50 ht.*, v.TenHanhKhach, kh.SDT, ISNULL(nvC.TenNV, N'Chưa chi') AS TenNVChi
                FROM dbo.HoanTien ht
                JOIN dbo.VeMayBay v ON ht.MaVe = v.MaVe
                JOIN dbo.PhieuDatCho pdc ON ht.MaDatCho = pdc.MaDatCho
                JOIN dbo.KhachHang kh ON pdc.MaKH = kh.MaKH
                LEFT JOIN dbo.NhanVien nvC ON ht.MaNVChi = nvC.MaNV
                ORDER BY CASE WHEN ht.TrangThai = N'Chờ chi' THEN 0 ELSE 1 END, ht.NgayTao DESC;");

            return View();
        }

        [Authorize(Policy = AuthPolicies.ThuNgan)]
        [HttpPost("/Admin/ThuNgan/LockTransfer")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> LockTransfer(string maGiaoDich)
        {
            var (ok, msg) = await _wf.LockPaymentReviewAsync(maGiaoDich, User.GetUserId()!, User.GetDisplayName());
            TempData[ok ? "Success" : "Error"] = msg;
            return RedirectToAction("ThuNgan");
        }

        [Authorize(Policy = AuthPolicies.ThuNgan)]
        [HttpPost("/Admin/ThuNgan/DisburseRefund")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> DisburseRefund(int maHoanTien, string phuongThuc, string maGiaoDichChi, string? ghiChu)
        {
            var res = await _refund.CashierDisburseRefundAsync(maHoanTien, User.GetUserId()!, User.GetDisplayName(), phuongThuc, maGiaoDichChi, ghiChu, ClientIp());
            TempData[res.Ok ? "Success" : "Error"] = res.Message;
            return RedirectToAction("ThuNgan");
        }

        // =========================================================================
        // 4.5. BÁN VÉ TẠI QUẦY (/Admin/BanVeQuay)
        // =========================================================================
        [Authorize(Policy = AuthPolicies.BanVe)]
        [HttpGet("/Admin/BanVeQuay")]
        public IActionResult BanVeQuay()
        {
            ViewBag.Flights = DatabaseHelper.ExecuteQuery(@"
                SELECT TOP 60 MaChuyenBay, MaTuyenBay, MaSanBayDi, MaSanBayDen, NgayGioBay, GiaVeCoBan, SoGheTrong
                FROM dbo.vw_DanhSachChuyenBayChiTiet
                WHERE TrangThaiChuyenBay = N'Đang mở bán' AND SoGheTrong > 0 AND NgayGioBay > DATEADD(MINUTE, 60, GETDATE())
                ORDER BY NgayGioBay ASC;");

            ViewBag.CounterSales = DatabaseHelper.ExecuteQuery(@"
                SELECT TOP 30 pdc.MaDatCho, pdc.NgayDat, pdc.NguoiLienHe, pdc.SDTLienHe, pdc.TongTienSauGiam, pdc.TrangThai,
                       ISNULL(nv.TenNV, N'Online') AS TenNVBan
                FROM dbo.PhieuDatCho pdc
                LEFT JOIN dbo.NhanVien nv ON pdc.MaNV_TaoDon = nv.MaNV
                WHERE pdc.KenhDat = N'QUẦY'
                ORDER BY pdc.NgayDat DESC;");

            ViewBag.SalesByStaff = DatabaseHelper.ExecuteQuery(@"
                SELECT nv.MaNV, nv.TenNV, COUNT(pdc.MaDatCho) AS SoDon, ISNULL(SUM(pdc.TongTienSauGiam), 0) AS DoanhSo
                FROM dbo.NhanVien nv
                LEFT JOIN dbo.PhieuDatCho pdc ON pdc.MaNV_TaoDon = nv.MaNV AND pdc.TrangThai = N'Đã thanh toán'
                WHERE nv.RoleID = 3
                GROUP BY nv.MaNV, nv.TenNV;");

            return View();
        }

        [Authorize(Policy = AuthPolicies.BanVe)]
        [HttpPost("/Admin/BanVeQuay/Create")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> CreateCounterBooking(
            string maChuyenBay, int maGhe, string tenHanhKhach, DateTime ngaySinh, string loaiGiayTo, string soGiayTo,
            string sdt, string? email, string phuongThuc = "Tiền mặt", bool thuTienNgay = true)
        {
            var (ok, msg, pnr) = await _wf.CreateCounterBookingAsync(maChuyenBay, maGhe, tenHanhKhach, ngaySinh, loaiGiayTo, soGiayTo,
                sdt, email ?? "", phuongThuc, thuTienNgay, User.GetUserId()!, User.GetDisplayName(), ClientIp());
            TempData[ok ? "Success" : "Error"] = msg;
            if (ok && !string.IsNullOrEmpty(pnr)) TempData["LastCounterPnr"] = pnr;
            return RedirectToAction("BanVeQuay");
        }

        [Authorize(Policy = AuthPolicies.BanVe)]
        [HttpGet("/Admin/BanVeQuay/ReceiptPdf")]
        public async Task<IActionResult> CashReceiptPdf(string maDatCho)
        {
            var dt = DatabaseHelper.ExecuteQuery(@"
                SELECT pdc.*, hd.MaHD, hd.TongTien, hd.PhuongThuc, hd.NgayThanhToan,
                       ISNULL(nv.TenNV + N' (' + pdc.MaNV_TaoDon + N')', N'Nhân viên Bán vé') AS NguoiThu
                FROM dbo.PhieuDatCho pdc
                LEFT JOIN dbo.HoaDon hd ON pdc.MaDatCho = hd.MaDatCho
                LEFT JOIN dbo.NhanVien nv ON pdc.MaNV_TaoDon = nv.MaNV
                WHERE pdc.MaDatCho = @PNR;", CommandType.Text, new SqlParameter("@PNR", maDatCho));
            if (dt.Rows.Count == 0) return NotFound();
            DataRow r = dt.Rows[0];

            var model = new PdfDocumentModel
            {
                LoaiChungTu = "PHIEU_THU_QUAY",
                MaThamChieu = maDatCho,
                TieuDe = "PHIẾU THU TIỀN MẶT / THANH TOÁN TẠI QUẦY",
                PhuDe = $"PNR: {maDatCho} • Hóa đơn: {r["MaHD"]}",
                NguoiLap = r["NguoiThu"].ToString(),
                NguoiDuyet = "Quầy giao dịch SkyVN Air",
                NguoiNhan = r["NguoiLienHe"].ToString(),
                TongTien = r["TongTien"] != DBNull.Value ? Convert.ToDecimal(r["TongTien"]) : Convert.ToDecimal(r["TongTienSauGiam"]),
                BaseVerifyUrl = $"{Request.Scheme}://{Request.Host}",
                ThongTinChung = new()
                {
                    ("Mã đặt chỗ (PNR)", maDatCho),
                    ("Khách hàng", $"{r["NguoiLienHe"]} ({r["SDTLienHe"]})"),
                    ("Kênh bán", r["KenhDat"].ToString()!),
                    ("Phương thức thu", r["PhuongThuc"] == DBNull.Value ? "Tiền mặt" : r["PhuongThuc"].ToString()!),
                    ("Nhân viên thu tiền", r["NguoiThu"].ToString()!),
                    ("Thời gian", DateTime.Now.ToString("HH:mm dd/MM/yyyy"))
                }
            };
            var (bytes, _) = await _pdf.GenerateAsync(model);
            return File(bytes, "application/pdf", $"PhieuThuQuay_{maDatCho}.pdf");
        }

        // =========================================================================
        // 4.6. CA & ĐỐI SOÁT THU NGÂN (/Admin/KetCa)
        // =========================================================================
        [Authorize(Policy = AuthPolicies.ThuNgan)]
        [HttpGet("/Admin/KetCa")]
        public IActionResult KetCa()
        {
            ViewBag.Shifts = DatabaseHelper.ExecuteQuery(@"
                SELECT TOP 40 kc.*, nv.TenNV, ISNULL(nvX.TenNV, N'Chưa xác nhận') AS TenNguoiXacNhan
                FROM dbo.KetCaThuNgan kc
                JOIN dbo.NhanVien nv ON kc.MaNV = nv.MaNV
                LEFT JOIN dbo.NhanVien nvX ON kc.NguoiXacNhan = nvX.MaNV
                ORDER BY kc.GioMoCa DESC;");
            return View();
        }

        [Authorize(Policy = AuthPolicies.ThuNgan)]
        [HttpPost("/Admin/KetCa/Open")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> OpenShift(decimal tienMatDauCa)
        {
            var (ok, msg) = await _wf.OpenCashierShiftAsync(User.GetUserId()!, User.GetDisplayName(), tienMatDauCa, ClientIp());
            TempData[ok ? "Success" : "Error"] = msg;
            return RedirectToAction("KetCa");
        }

        [Authorize(Policy = AuthPolicies.ThuNgan)]
        [HttpPost("/Admin/KetCa/Close")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> CloseShift(int maKetCa, decimal tienMatNopVe, string? ghiChu)
        {
            var (ok, msg) = await _wf.CloseCashierShiftAsync(maKetCa, User.GetUserId()!, User.GetDisplayName(), tienMatNopVe, ghiChu, ClientIp());
            TempData[ok ? "Success" : "Error"] = msg;
            return RedirectToAction("KetCa");
        }

        [Authorize(Policy = AuthPolicies.TruongNhom)]
        [HttpPost("/Admin/KetCa/Confirm")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ConfirmShift(int maKetCa)
        {
            var (ok, msg) = await _wf.ConfirmCashierShiftAsync(maKetCa, User.GetUserId()!, User.GetDisplayName(), ClientIp());
            TempData[ok ? "Success" : "Error"] = msg;
            return RedirectToAction("KetCa");
        }

        [Authorize(Policy = AuthPolicies.ThuNgan)]
        [HttpGet("/Admin/KetCa/Pdf/{id:int}")]
        public async Task<IActionResult> ShiftHandoverPdf(int id)
        {
            var dt = DatabaseHelper.ExecuteQuery(@"
                SELECT kc.*, nv.TenNV, ISNULL(nvX.TenNV + N' (' + kc.NguoiXacNhan + N')', N'Chờ xác nhận') AS NguoiXacNhanTen
                FROM dbo.KetCaThuNgan kc
                JOIN dbo.NhanVien nv ON kc.MaNV = nv.MaNV
                LEFT JOIN dbo.NhanVien nvX ON kc.NguoiXacNhan = nvX.MaNV
                WHERE kc.MaKetCa = @Id;", CommandType.Text, new SqlParameter("@Id", id));
            if (dt.Rows.Count == 0) return NotFound();
            DataRow r = dt.Rows[0];

            var model = new PdfDocumentModel
            {
                LoaiChungTu = "BIEN_BAN_KET_CA",
                MaThamChieu = $"CA-{id}",
                TieuDe = "BIÊN BẢN BÀN GIAO & KẾT CA THU NGÂN",
                PhuDe = $"Ca #{id} • Thu ngân {r["TenNV"]}",
                NguoiLap = $"{r["TenNV"]} ({r["MaNV"]})",
                NguoiDuyet = r["NguoiXacNhanTen"].ToString(),
                NguoiNhan = "Phòng Tài chính – Kế toán SkyVN Air",
                TongTien = r["TienMatNopVe"] != DBNull.Value ? Convert.ToDecimal(r["TienMatNopVe"]) : 0m,
                BaseVerifyUrl = $"{Request.Scheme}://{Request.Host}",
                ThongTinChung = new()
                {
                    ("Mã ca / Trạng thái", $"#{id} — {r["TrangThai"]}"),
                    ("Giờ mở ca / đóng ca", $"{Convert.ToDateTime(r["GioMoCa"]):HH:mm dd/MM/yyyy} → {(r["GioDongCa"] == DBNull.Value ? "Đang mở" : Convert.ToDateTime(r["GioDongCa"]).ToString("HH:mm dd/MM/yyyy"))}"),
                    ("Tiền mặt đầu ca", $"{Convert.ToDecimal(r["TienMatDauCa"]):N0} VNĐ"),
                    ("Thu tiền mặt trong ca", $"{Convert.ToDecimal(r["TienMatThuTrongCa"]):N0} VNĐ"),
                    ("Thu chuyển khoản VietQR", $"{Convert.ToDecimal(r["ChuyenKhoanTrongCa"]):N0} VNĐ"),
                    ("Thu ví điện tử / thẻ", $"{Convert.ToDecimal(r["ViDienTuTrongCa"]):N0} VNĐ"),
                    ("Chi hoàn tiền trong ca", $"{Convert.ToDecimal(r["TienChiHoanTrongCa"]):N0} VNĐ"),
                    ("Tiền mặt thực nộp / Chênh lệch", $"{(r["TienMatNopVe"] == DBNull.Value ? 0 : Convert.ToDecimal(r["TienMatNopVe"])):N0} VNĐ (Chênh lệch: {(r["ChenhLech"] == DBNull.Value ? 0 : Convert.ToDecimal(r["ChenhLech"])):N0} VNĐ)")
                }
            };
            var (bytes, _) = await _pdf.GenerateAsync(model);
            return File(bytes, "application/pdf", $"BienBanKetCa_{id}.pdf");
        }

        // =========================================================================
        // 4.7. QUẢN LÝ HÓA ĐƠN VAT (/Admin/HoaDonVAT)
        // =========================================================================
        [Authorize(Policy = AuthPolicies.ThuNgan)]
        [HttpGet("/Admin/HoaDonVAT")]
        public IActionResult HoaDonVAT()
        {
            ViewBag.Invoices = DatabaseHelper.ExecuteQuery(@"
                SELECT TOP 60 hd.*, kh.TenKH, ISNULL(nv.TenNV, N'—') AS TenNVXuatVAT
                FROM dbo.HoaDon hd
                JOIN dbo.PhieuDatCho pdc ON hd.MaDatCho = pdc.MaDatCho
                JOIN dbo.KhachHang kh ON pdc.MaKH = kh.MaKH
                LEFT JOIN dbo.NhanVien nv ON hd.MaNV_XuatVAT = nv.MaNV
                ORDER BY hd.NgayThanhToan DESC;");
            return View();
        }

        [Authorize(Policy = AuthPolicies.ThuNgan)]
        [HttpPost("/Admin/HoaDonVAT/Issue")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> IssueVat(string maHD)
        {
            var (ok, msg) = await _wf.ApproveVatInvoiceAsync(maHD, User.GetUserId()!, User.GetDisplayName(), ClientIp());
            TempData[ok ? "Success" : "Error"] = msg;
            return RedirectToAction("HoaDonVAT");
        }

        [Authorize(Policy = AuthPolicies.ThuNgan)]
        [HttpPost("/Admin/HoaDonVAT/Adjust")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> AdjustVat(string maHD, string lyDo)
        {
            var (ok, msg) = await _wf.AdjustOrCancelVatInvoiceAsync(maHD, lyDo, User.GetUserId()!, User.GetDisplayName(), ClientIp());
            TempData[ok ? "Success" : "Error"] = msg;
            return RedirectToAction("HoaDonVAT");
        }

        // =========================================================================
        // 4.8. CHECK-IN SÂN BAY & BOARDING PASS (/Admin/CheckInQuay)
        // =========================================================================
        [Authorize(Policy = AuthPolicies.SanBay)]
        [HttpGet("/Admin/CheckInQuay")]
        public IActionResult CheckInQuay(string? maChuyenBay = null, string? tuKhoa = null)
        {
            ViewBag.Flights = DatabaseHelper.ExecuteQuery(@"
                SELECT TOP 50 MaChuyenBay, MaTuyenBay, NgayGioBay, CongRaTau, QuayCheckIn, TrangThai
                FROM dbo.ChuyenBay
                WHERE NgayGioBay >= DATEADD(HOUR, -3, GETDATE()) AND NgayGioBay <= DATEADD(DAY, 7, GETDATE())
                ORDER BY NgayGioBay ASC;");

            ViewBag.MaChuyenBay = maChuyenBay ?? "";
            ViewBag.TuKhoa = tuKhoa ?? "";

            if (!string.IsNullOrWhiteSpace(maChuyenBay) || !string.IsNullOrWhiteSpace(tuKhoa))
            {
                ViewBag.Passengers = DatabaseHelper.ExecuteQuery(@"
                    SELECT v.*, vm.HanhLyKyGuiThucTeKg, vm.PhiQuaCuoc, ISNULL(nv.TenNV, N'Online') AS TenNVCheckIn
                    FROM dbo.vw_ChiTietVeVaHanhKhach v
                    JOIN dbo.VeMayBay vm ON v.MaVe = vm.MaVe
                    LEFT JOIN dbo.NhanVien nv ON vm.MaNV_CheckIn = nv.MaNV
                    WHERE (@CB IS NULL OR @CB = '' OR v.MaChuyenBay = @CB)
                      AND (@TK IS NULL OR @TK = '' OR v.MaDatCho LIKE '%' + @TK + '%' OR v.MaVe LIKE '%' + @TK + '%' OR v.TenHanhKhach LIKE N'%' + @TK + N'%' OR v.SoGiayTo LIKE '%' + @TK + '%')
                    ORDER BY v.TrangThaiVe, v.SoGhe;",
                    CommandType.Text,
                    new SqlParameter("@CB", string.IsNullOrWhiteSpace(maChuyenBay) ? DBNull.Value : maChuyenBay.Trim().ToUpperInvariant()),
                    new SqlParameter("@TK", string.IsNullOrWhiteSpace(tuKhoa) ? DBNull.Value : tuKhoa.Trim()));
            }
            return View();
        }

        [Authorize(Policy = AuthPolicies.SanBay)]
        [HttpPost("/Admin/CheckInQuay/Process")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ProcessAirportCheckIn(string maVe, int? maGheMoi, decimal hanhLyKg = 0, decimal phiQuaCuoc = 0, string? maChuyenBay = null, string? tuKhoa = null)
        {
            var (ok, msg) = await _wf.AirportCounterCheckInAsync(maVe, maGheMoi, hanhLyKg, phiQuaCuoc, User.GetUserId()!, User.GetDisplayName(), ClientIp());
            TempData[ok ? "Success" : "Error"] = msg;
            return RedirectToAction("CheckInQuay", new { maChuyenBay, tuKhoa });
        }

        [Authorize(Policy = AuthPolicies.SanBay)]
        [HttpPost("/Admin/CheckInQuay/FlightGateAction")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> FlightGateAction(string maChuyenBay, string trangThaiMoi, string? congRaTau)
        {
            var (ok, msg) = await _flightOps.UpdateOperationalStatusAsync(maChuyenBay, trangThaiMoi, "Cập nhật tại quầy sân bay", congRaTau, null, null,
                User.GetUserId()!, User.GetDisplayName(), ClientIp());
            TempData[ok ? "Success" : "Error"] = msg;
            return RedirectToAction("CheckInQuay", new { maChuyenBay });
        }

        // =========================================================================
        // 4.9. QUẢN LÝ NHÂN SỰ & KHÁCH HÀNG (ADMIN)
        // =========================================================================
        [Authorize(Policy = AuthPolicies.QuanTri)]
        [HttpGet("/Admin/NhanSu")]
        public IActionResult NhanSu()
        {
            ViewBag.Staff = DatabaseHelper.ExecuteQuery("SELECT nv.*, vt.TenRole FROM dbo.NhanVien nv JOIN dbo.VaiTro vt ON nv.RoleID = vt.RoleID ORDER BY nv.RoleID, nv.MaNV;");
            ViewBag.Roles = DatabaseHelper.ExecuteQuery("SELECT * FROM dbo.VaiTro ORDER BY RoleID;");
            return View();
        }

        [Authorize(Policy = AuthPolicies.QuanTri)]
        [HttpPost("/Admin/NhanSu/Save")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> SaveStaff(string? maNV, string tenNV, string taiKhoan, string? email, string? sdt, string? chucVu, int roleID, bool laTruongNhom, string? caLamViec, string? matKhauMoi)
        {
            string currentAdmin = User.GetUserId()!;
            if (!string.IsNullOrWhiteSpace(maNV) && string.Equals(maNV, currentAdmin, StringComparison.OrdinalIgnoreCase) && roleID != 1)
            {
                TempData["Error"] = "Không thể tự hạ quyền Ban Giám Đốc của chính mình!";
                return RedirectToAction("NhanSu");
            }

            if (string.IsNullOrWhiteSpace(maNV))
            {
                int next = Convert.ToInt32(DatabaseHelper.ExecuteScalar("SELECT ISNULL(MAX(TRY_CAST(SUBSTRING(MaNV, 3, 10) AS int)), 0) + 1 FROM dbo.NhanVien;"));
                string newCode = "NV" + next.ToString("D3");
                string pwd = PasswordHasherService.HashPassword(string.IsNullOrWhiteSpace(matKhauMoi) ? "123456" : matKhauMoi);
                DatabaseHelper.ExecuteNonQuery(@"
                    INSERT INTO dbo.NhanVien (MaNV, TenNV, SDT, Email, ChucVu, Luong, TaiKhoan, MatKhau, RoleID, LaTruongNhom, CaLamViec, TrangThai)
                    VALUES (@Ma, @Ten, @SDT, @Email, @CV, 12000000, @TK, @Pwd, @Role, @Lead, @Ca, 1);",
                    CommandType.Text,
                    new SqlParameter("@Ma", newCode), new SqlParameter("@Ten", tenNV.Trim()),
                    new SqlParameter("@SDT", string.IsNullOrWhiteSpace(sdt) ? DBNull.Value : sdt.Trim()),
                    new SqlParameter("@Email", string.IsNullOrWhiteSpace(email) ? DBNull.Value : email.Trim()),
                    new SqlParameter("@CV", string.IsNullOrWhiteSpace(chucVu) ? DBNull.Value : chucVu.Trim()),
                    new SqlParameter("@TK", taiKhoan.Trim()), new SqlParameter("@Pwd", pwd),
                    new SqlParameter("@Role", roleID), new SqlParameter("@Lead", laTruongNhom),
                    new SqlParameter("@Ca", string.IsNullOrWhiteSpace(caLamViec) ? DBNull.Value : caLamViec.Trim()));
                await _audit.LogAsync("NV", currentAdmin, User.GetDisplayName(), "CREATE_STAFF", "NhanVien", newCode, null, new { tenNV, taiKhoan, roleID, laTruongNhom }, ClientIp());
                TempData["Success"] = $"Đã tạo tài khoản nhân viên {newCode} ({taiKhoan})!";
            }
            else
            {
                DatabaseHelper.ExecuteNonQuery(@"
                    UPDATE dbo.NhanVien
                    SET TenNV=@Ten, RoleID=@Role, LaTruongNhom=@Lead, CaLamViec=@Ca,
                        MatKhau = CASE WHEN @Pwd IS NOT NULL THEN @Pwd ELSE MatKhau END
                    WHERE MaNV = @Ma;",
                    CommandType.Text,
                    new SqlParameter("@Ten", tenNV.Trim()), new SqlParameter("@Role", roleID), new SqlParameter("@Lead", laTruongNhom),
                    new SqlParameter("@Ca", string.IsNullOrWhiteSpace(caLamViec) ? DBNull.Value : caLamViec.Trim()),
                    new SqlParameter("@Pwd", string.IsNullOrWhiteSpace(matKhauMoi) ? DBNull.Value : PasswordHasherService.HashPassword(matKhauMoi)),
                    new SqlParameter("@Ma", maNV));
                await _audit.LogAsync("NV", currentAdmin, User.GetDisplayName(), "UPDATE_STAFF", "NhanVien", maNV, null, new { tenNV, roleID, laTruongNhom, caLamViec, ResetPwd = !string.IsNullOrWhiteSpace(matKhauMoi) }, ClientIp());
                TempData["Success"] = $"Đã cập nhật nhân viên {maNV}!";
            }
            return RedirectToAction("NhanSu");
        }

        [Authorize(Policy = AuthPolicies.QuanTri)]
        [HttpGet("/Admin/KhachHang")]
        public IActionResult KhachHang(string? q = null)
        {
            ViewBag.Q = q ?? "";
            ViewBag.Customers = DatabaseHelper.ExecuteQuery(@"
                SELECT TOP 100 kh.*,
                       (SELECT COUNT(*) FROM dbo.PhieuDatCho p WHERE p.MaKH = kh.MaKH) AS SoDonDat
                FROM dbo.KhachHang kh
                WHERE (@Q IS NULL OR @Q = '' OR kh.TenKH LIKE N'%' + @Q + N'%' OR kh.SDT LIKE '%' + @Q + '%' OR kh.Email LIKE '%' + @Q + '%' OR kh.MaKH LIKE '%' + @Q + '%')
                ORDER BY kh.NgayDangKy DESC;",
                CommandType.Text, new SqlParameter("@Q", string.IsNullOrWhiteSpace(q) ? DBNull.Value : q.Trim()));
            return View();
        }

        [Authorize(Policy = AuthPolicies.QuanTri)]
        [HttpPost("/Admin/KhachHang/ToggleLock")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ToggleCustomerLock(string maKH, string? lyDoKhoa)
        {
            DatabaseHelper.ExecuteNonQuery(@"
                UPDATE dbo.KhachHang
                SET TrangThaiKhoa = CASE WHEN TrangThaiKhoa = 1 THEN 0 ELSE 1 END,
                    LyDoKhoa = CASE WHEN TrangThaiKhoa = 0 THEN @LyDo ELSE NULL END,
                    KhoaDenLuc = NULL, SoLanSaiMatKhau = 0
                WHERE MaKH = @Ma;",
                CommandType.Text,
                new SqlParameter("@LyDo", string.IsNullOrWhiteSpace(lyDoKhoa) ? "Khóa bởi Ban Giám Đốc" : lyDoKhoa.Trim()),
                new SqlParameter("@Ma", maKH));
            await _audit.LogAsync("NV", User.GetUserId(), User.GetDisplayName(), "TOGGLE_CUSTOMER_LOCK", "KhachHang", maKH, null, new { lyDoKhoa }, ClientIp());
            TempData["Success"] = $"Đã cập nhật trạng thái khóa của khách hàng {maKH}.";
            return RedirectToAction("KhachHang");
        }
    }
}
