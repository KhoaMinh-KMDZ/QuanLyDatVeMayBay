using Microsoft.AspNetCore.SignalR;
using Microsoft.Data.SqlClient;
using QL_DatVeMayBay.Hubs;

namespace QL_DatVeMayBay.Services
{
    public interface ISeatService
    {
        Task<List<Dictionary<string, object>>> GetSeatsForFlightAsync(string maCB);
        Task<List<object>> GetAvailableSeatsAsync(string maCB);
        Task<List<int>> ResolveSeatSelectionAsync(SqlConnection conn, string maCB, string preferredClass, List<int>? userSelected, int needed);
        Task BroadcastSeatChangeAsync(string maChuyenBay, IEnumerable<int> seatIds, bool isOccupied, string seatState, string? message = null);
    }

    public class SeatService : ISeatService
    {
        private readonly string _connStr;
        private readonly IHubContext<SeatHub> _hubContext;

        public SeatService(IConfiguration config, IHubContext<SeatHub> hubContext)
        {
            _connStr = config.GetConnectionString("DefaultConnection")!;
            _hubContext = hubContext;
        }

        public async Task<List<Dictionary<string, object>>> GetSeatsForFlightAsync(string maCB)
        {
            using var conn = new SqlConnection(_connStr);
            await conn.OpenAsync();
            const string sql = @"
                SELECT g.MaGhe, g.SoGhe, g.MaHangGhe, hg.TenHangGhe, hg.HeSoGia, g.ViTri, g.GiaChonGhe,
                       dbo.fn_TinhGiaVeThucTe(cb.GiaVeCoBan, g.MaHangGhe) AS GiaVeSauHang,
                       CASE
                           WHEN g.TrangThai = 0 THEN 'broken'
                           WHEN EXISTS (SELECT 1 FROM VeMayBay v WHERE v.MaChuyenBay = @MaCB AND v.MaGhe = g.MaGhe AND v.TrangThai IN (N'Đã xuất vé', N'Đã Check-in')) THEN 'sold'
                           WHEN EXISTS (SELECT 1 FROM VeMayBay v WHERE v.MaChuyenBay = @MaCB AND v.MaGhe = g.MaGhe AND v.TrangThai = N'Đã đặt chỗ') THEN 'held'
                           ELSE 'available'
                       END AS SeatState
                FROM GheNgoi g
                JOIN HangGhe hg ON g.MaHangGhe = hg.MaHangGhe
                JOIN ChuyenBay cb ON g.MaMayBay = cb.MaMayBay
                WHERE cb.MaChuyenBay = @MaCB
                ORDER BY g.SoGhe ASC;";

            using var cmd = new SqlCommand(sql, conn);
            cmd.Parameters.AddWithValue("@MaCB", maCB);
            var list = new List<Dictionary<string, object>>();
            using var rd = await cmd.ExecuteReaderAsync();
            while (await rd.ReadAsync())
            {
                var r = new Dictionary<string, object>();
                for (int i = 0; i < rd.FieldCount; i++) r[rd.GetName(i)] = rd.GetValue(i);
                r["DaBiDat"] = r["SeatState"].ToString() != "available" ? 1 : 0;
                list.Add(r);
            }
            return list;
        }

        public async Task<List<object>> GetAvailableSeatsAsync(string maCB)
        {
            using var conn = new SqlConnection(_connStr);
            await conn.OpenAsync();
            const string sql = @"
                SELECT g.MaGhe, g.SoGhe, g.MaHangGhe, hg.TenHangGhe,
                       dbo.fn_TinhGiaVeThucTe(cb.GiaVeCoBan, g.MaHangGhe) AS GiaThucTe
                FROM GheNgoi g
                JOIN HangGhe hg ON g.MaHangGhe = hg.MaHangGhe
                JOIN ChuyenBay cb ON g.MaMayBay = cb.MaMayBay
                WHERE cb.MaChuyenBay = @MaCB AND g.TrangThai = 1
                  AND NOT EXISTS (
                      SELECT 1 FROM VeMayBay v
                      WHERE v.MaChuyenBay = @MaCB AND v.MaGhe = g.MaGhe
                        AND v.TrangThai IN (N'Đã đặt chỗ', N'Đã xuất vé', N'Đã Check-in')
                  )
                ORDER BY g.SoGhe;";
            using var cmd = new SqlCommand(sql, conn);
            cmd.Parameters.AddWithValue("@MaCB", maCB);
            var list = new List<object>();
            using var rd = await cmd.ExecuteReaderAsync();
            while (await rd.ReadAsync())
            {
                list.Add(new
                {
                    maGhe = rd.GetInt32(0),
                    soGhe = rd.GetString(1),
                    maHangGhe = rd.GetString(2),
                    tenHangGhe = rd.GetString(3),
                    giaThucTe = rd.GetDecimal(4)
                });
            }
            return list;
        }

        public async Task<List<int>> ResolveSeatSelectionAsync(SqlConnection conn, string maCB, string preferredClass, List<int>? userSelected, int needed)
        {
            if (needed <= 0) return new List<int>();
            if (userSelected != null && userSelected.Count == needed) return userSelected;

            string cls = string.IsNullOrWhiteSpace(preferredClass) || preferredClass == "FIR" ? "BUS" : preferredClass;
            const string sql = @"
                SELECT TOP (@Take) g.MaGhe
                FROM GheNgoi g
                JOIN ChuyenBay cb ON g.MaMayBay = cb.MaMayBay
                WHERE cb.MaChuyenBay = @MaCB AND g.TrangThai = 1
                  AND NOT EXISTS (
                      SELECT 1 FROM VeMayBay v
                      WHERE v.MaChuyenBay = @MaCB AND v.MaGhe = g.MaGhe
                        AND v.TrangThai IN (N'Đã đặt chỗ', N'Đã xuất vé', N'Đã Check-in')
                  )
                ORDER BY CASE WHEN g.MaHangGhe = @Cls THEN 0 ELSE 1 END, g.GiaChonGhe ASC, g.SoGhe ASC;";
            using var cmd = new SqlCommand(sql, conn);
            cmd.Parameters.AddWithValue("@Take", needed);
            cmd.Parameters.AddWithValue("@MaCB", maCB);
            cmd.Parameters.AddWithValue("@Cls", cls);
            var ids = new List<int>();
            using var rd = await cmd.ExecuteReaderAsync();
            while (await rd.ReadAsync()) ids.Add(rd.GetInt32(0));
            return ids;
        }

        public async Task BroadcastSeatChangeAsync(string maChuyenBay, IEnumerable<int> seatIds, bool isOccupied, string seatState, string? message = null)
        {
            var ids = seatIds.ToList();
            if (ids.Count == 0 || string.IsNullOrWhiteSpace(maChuyenBay)) return;

            await _hubContext.Clients.Group($"FLIGHT_{maChuyenBay.Trim().ToUpperInvariant()}")
                .SendAsync("SeatStatusChanged", new
                {
                    maChuyenBay = maChuyenBay.Trim().ToUpperInvariant(),
                    seatIds = ids,
                    isOccupied,
                    seatState,
                    message = message ?? ""
                });
        }
    }
}
