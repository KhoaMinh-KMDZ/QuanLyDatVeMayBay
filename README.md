<img src="docs/skyvn_banner.svg" alt="SkyVN Air" width="100%" />

# Hệ Thống Quản Lý Đặt Vé Máy Bay Nội Địa Việt Nam — SkyVN Air V3 (`QL_DatVeMayBay`)

Đồ án môn **Phân tích Thiết kế Hệ thống Thông tin (PTTK HTTT) — Nhóm 10 (HUIT)** xây dựng trên nền tảng **ASP.NET Core MVC (.NET 8) + SQL Server (ADO.NET / Stored Procedures) + SignalR + QuestPDF + QRCoder**.

Phiên bản **V3 Production-Ready** nâng cấp toàn diện từ bản demo thành hệ thống vận hành thực tế với **6 vai trò nhân viên**, **45 bảng CSDL**, **16 Stored Procedures**, **10 quy trình nghiệp vụ khép kín** (trả lời đầy đủ 5 câu hỏi hội đồng: *Ai làm – Ai giao & có báo không – Ai duyệt & ghi log – Khách nhận chứng từ PDF/QR gì – Xử lý quá hạn SLA/từ chối*).

---

## 1. Hướng dẫn cài đặt & chạy nhanh

### Yêu cầu môi trường
- .NET 8 SDK
- SQL Server 2019 / 2022 (hoặc SQL Express) + `sqlcmd` / SSMS

### Bước 1: Khởi tạo hoặc nâng cấp cơ sở dữ liệu
- **Dựng mới từ đầu (Fresh Build V3 — 45 bảng, 4.787 chuyến bay, 1.448 ghế, 14 nhân viên, 70 khách hàng):**
  ```powershell
  sqlcmd -S "." -E -b -I -f 65001 -i "QL_DatVeMayBay\Database\QL_DatVeMayBay.sql"
  ```
- **Hoặc nâng cấp từng bước bằng Migration Idempotent (không xóa DB cũ):** chạy lần lượt `V3_001` → `V3_007` trong thư mục `QL_DatVeMayBay\Database\Migrations\`.

> **Bảo mật cấu hình:** Chuỗi kết nối mẫu và `PaymentGateway:HmacSecret` được đặt trong `appsettings.Development.json` (để chạy phát triển cục bộ). Khi triển khai thật, cấu hình qua `dotnet user-secrets` hoặc biến môi trường (`ConnectionStrings__DefaultConnection`, `PaymentGateway__HmacSecret`).

### Bước 2: Biên dịch & Chạy ứng dụng Web
```powershell
cd QL_DatVeMayBay
dotnet build
dotnet run
```
Truy cập ứng dụng tại `http://localhost:5245` (kiểm tra sức khỏe DB tại `http://localhost:5245/health`).

---

## 2. Tài khoản Demo đủ 6 Vai trò Nhân viên & Khách hàng

> Mật khẩu dùng chung cho toàn bộ tài khoản mẫu: **`123456`** (băm PBKDF2-SHA256 100.000 vòng; nhập sai 5 lần liên tiếp tự khóa tạm 15 phút).

| Phân hệ | RoleID | Tài khoản / Email | Màn hình làm việc chính |
|---|:---:|---|---|
| **Khách hàng** | — | `duyenan@gmail.com` / `ngocnhu@gmail.com` | Đặt vé, `/Booking/MyBookings`, `/UuDai`, `/TaiKhoan`, `/HoTro` (Chat), `/CheckIn` |
| **Ban Giám Đốc (Admin)** | 1 | `admin` (Trưởng nhóm) | Toàn quyền: `/Admin/Dashboard`, `/Admin/NhanSu`, `/Admin/AuditLog`, `/Admin/EmailQueue`, duyệt ngoại lệ |
| **Thu ngân** | 2 | `thungan` (Trưởng nhóm) / `thungan02` | `/Admin/ThuNgan` (duyệt CK khóa tạm 10p & chi hoàn tiền), `/Admin/KetCa`, `/Admin/HoaDonVAT` |
| **Nhân viên Bán vé** | 3 | `banve` (Trưởng nhóm) / `banve02` | `/Admin/BanVeQuay` (POS quầy + Phiếu thu PDF), `/Admin/ViecCuaToi` |
| **Nhân viên CSKH** | 4 | `cskh` (Trưởng nhóm) / `cskh02` | `/Admin/YeuCau` (Hủy/Đổi/Sửa TT), `/Admin/HoTro` (Hộp thư Chat realtime), `/Admin/ViecCuaToi` |
| **Quản lý Vận hành** | 5 | `vanhanh` (Trưởng nhóm) / `vanhanh02` | `/Admin/VanHanh` (lịch bay + chống xung đột 45p), `/Admin/SuCo` (hoãn/hủy chuyến), `/Admin/DanhMuc` |
| **Nhân viên Sân bay** | 6 | `sanbay` (Trưởng nhóm) / `sanbay02` | `/Admin/CheckInQuay` (làm thủ tục quầy, cân hành lý quá cước, in Boarding Pass PDF) |

---

## 3. Kiến trúc & Quy tắc Nghiệp vụ Chuẩn hóa (V3)

1. **Xác thực & Phân quyền (Cookie Auth + 9 Policies + Anti-IDOR):**
   - Dùng `SkyVNCookieAuth` (`HttpOnly`, `SameSite=Lax`, 8h sliding), không còn fallback `KH00001`.
   - Tra cứu PNR công khai bắt buộc khớp chính xác Họ tên/SĐT (giới hạn 5 lần sai/15p/IP).
   - Mọi trang hóa đơn, E-Ticket PDF, `.ics`, phòng chat đều kiểm tra quyền sở hữu (Anti-IDOR, trả `403 Forbidden` + ghi `NhatKyHeThong`).
2. **Thuế & Phí thống nhất từ bảng cấu hình `CauHinhThuePhi`:**
   - Chặng nội địa: **220.000đ** / hành khách có ghế (Người lớn & Trẻ em), Em bé < 2 tuổi miễn thuế phí (10% giá cơ bản).
   - Chặng quốc tế: **550.000đ** / hành khách có ghế.
3. **Đặt vé, Giữ chỗ 15 phút & Chống tranh chấp ghế:**
   - `SERIALIZABLE` + `WITH (UPDLOCK, HOLDLOCK)` + Filtered Unique Index chống trùng ghế; SignalR `SeatHub` cập nhật 4 trạng thái ghế realtime; `SeatHoldCleanupService` quét 10 giây giải phóng đơn quá hạn và tự hoàn lượt dùng voucher.
4. **Hạ tầng Nhân viên & Truy vết (5 Câu hỏi Hội đồng):**
   - `PhanCongXuLy` (giao việc tự động theo tải + Trưởng nhóm giao lại + `SlaMonitorBackgroundService` cảnh báo quá hạn SLA).
   - `ThongBao` + `NotificationHub` (chuông realtime) + `HangDoiEmail` + `LichSuXuLyYeuCau` + `NhatKyHeThong`.
   - **6 loại chứng từ PDF A4 tiếng Việt (QuestPDF Arial Unicode + mã QR QRCoder)** xác thực công khai tại `/Verify/{maXacThuc}`: *Vé điện tử E-Ticket, Thẻ lên máy bay Boarding Pass, Phiếu Xác nhận Hủy/Hoàn tiền, Phiếu thu tiền mặt tại quầy, Biên bản bàn giao kết ca Thu ngân, Hóa đơn VAT 72h*.
5. **Tích hợp thanh toán:**
   - `POST /api/payment/webhook` tách riêng khỏi CSRF, xác thực chữ ký `HMAC-SHA256`, chống replay timestamp > 5 phút, allow-list IP và xử lý idempotent.

---

## 4. Kịch bản Demo nhanh cho Hội đồng (7 phút)

1. **Khách đặt vé & Bảo mật (1 phút):** Mở `/` (xem Hero ảnh thật, Bản đồ SVG, Flip-card, Dark Mode) → kiểm chứng vào `/Booking/MyBookings` chưa đăng nhập bị chuyển `/Account/Login` → tra cứu `/Booking/Lookup?maDatCho=PNR00001` bị yêu cầu xác minh Họ tên/SĐT.
2. **Quy trình Hủy vé & Hoàn tiền 8 bước (2 phút):** Đăng nhập `duyenan@gmail.com` → gửi yêu cầu hủy vé → đăng nhập `cskh` thấy chuông realtime & `/Admin/ViecCuaToi` → tiếp nhận & duyệt → đăng nhập `thungan` chi hoàn tiền tại `/Admin/ThuNgan` → tải **Phiếu hoàn tiền PDF** (ghi đủ tên CSKH, Người duyệt, Thu ngân) và quét link `/Verify/DOC-...`.
3. **Vận hành chuyến bay & Sự cố (1.5 phút):** Đăng nhập `vanhanh` → thử tạo chuyến trùng tàu bay `VN-A888` để thấy cảnh báo xung đột 45 phút → xem `/Admin/SuCo` danh sách khách bị ảnh hưởng.
4. **Chat hỗ trợ Realtime & Bán vé quầy / Sân bay (1.5 phút):** Mở chat khách hàng `/HoTro` song song với hộp thư CSKH `/Admin/HoTro`; đăng nhập `banve` bán vé POS in Phiếu thu PDF; đăng nhập `sanbay` check-in tại `/Admin/CheckInQuay` in Boarding Pass PDF.
5. **Quản trị & Truy vết (1 phút):** Đăng nhập `admin` xem KPI `/Admin/Dashboard`, ma trận 6 vai trò và toàn bộ nhật ký thao tác tại `/Admin/AuditLog`.

---

## 5. Danh mục Tài liệu Dự án

- Bảng tra cứu 10 quy trình nghiệp vụ (5 câu hỏi hội đồng): [`docs/BANG_TRA_CUU_QUY_TRINH.md`](docs/BANG_TRA_CUU_QUY_TRINH.md)
- Báo cáo kết quả kiểm thử thực tế (22/22 PASS, 60/60 RBAC): [`docs/KET_QUA_KIEM_THU.md`](docs/KET_QUA_KIEM_THU.md)
- Báo cáo kiểm thử đồng thời (5 luồng tranh 1 ghế & Chat): [`docs/TEST_DONG_THOI.md`](docs/TEST_DONG_THOI.md)
- Nhật ký quyết định thiết kế: [`docs/QUYET_DINH_THIET_KE.md`](docs/QUYET_DINH_THIET_KE.md)
- Lịch sử thay đổi chi tiết V3: [`CHANGELOG.md`](CHANGELOG.md)
- Bộ 22 ảnh chụp màn hình thật: `docs/screenshots/`
