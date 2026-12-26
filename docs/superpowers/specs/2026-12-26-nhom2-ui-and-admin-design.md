# Thiết kế Nhóm 2: Mở rộng Giao diện, Ảnh thật 16:9 & Trang Quản trị (`/Admin`)

**Spec gốc:** `docs/HUONG-DAN-CHUNG.md`, `docs/03-he-thong-dat-ve-su-kien-phan-tan.md (1).pdf` (Đề tài 03).  
**Yêu cầu người dùng:** Mở rộng Nhóm 2 (Mục 6 & Mục 7), sử dụng **ảnh thật trực tiếp** tỉ lệ `16:9`, không phá vỡ luồng đặt vé bất đồng bộ gốc, và kiểm thử trực tiếp từng nút qua `/browser-skill` (`bsk`).

---

## 1. Phạm vi & Ràng buộc bất biến

- **Không xung đột Đề tài 03**: Giữ nguyên vòng đời đơn (`Pending -> Confirmed / Rejected -> Cancelled`), đặt vé theo `Quantity`, và giữ nguyên 5 API tối thiểu (`GET /events`, `GET /events/{id}`, `POST /bookings`, `GET /bookings/{id}`, `GET /users/{userId}/bookings`) hoạt động không cần Auth.
- **Không** thêm giữ ghế 10 phút hay cổng thanh toán QR (`AwaitingPayment`/`Expired`/`RefundRequired`).
- **Tương thích `GET /events`**: `GET /events` tiếp tục trả về mảng JSON `EventSummaryDto[]`; các tham số lọc/sắp xếp mới là tùy chọn; phân trang cho UI dùng endpoint riêng `GET /events/paged` (`PagedEventsDto`).
- **Nâng cấp an toàn DB đang chạy**: Migration `AddEventRichFields` backfill `ImageUrl` và chuẩn hóa địa điểm `, Thái Nguyên` cho Event #3 trên volume `sqlserver_data` hiện có, và `DatabaseSeeder` chèn bổ sung 15 sự kiện mẫu còn thiếu theo `Id` để nâng tổng số sự kiện lên **20** mà không xóa/mất dữ liệu cũ.

## 2. Phương án kiến trúc đã chốt (sau Builder Check)

1. **Ảnh chụp thật `16:9` lưu cục bộ + URL tùy chọn**:
   - Tạo **10 ảnh chụp thật tỉ lệ `16:9`** (định dạng JPEG `800x450`, tối ưu dung lượng ~80–150 KB/ảnh) bằng `image-generator` lưu tại `src/Ticket.Client/wwwroot/images/events/*.jpg` (bao phủ Concert, Acoustic, Tech Summit, Workshop .NET, AI Expo, Jazz, Startup Pitch, Indie Music, Game Dev, Marathon/Sports).
   - Lưu qua đường dẫn tương đối `/images/events/...`, hỗ trợ Admin chọn preset hoặc dán URL ảnh ngoài (`https://...`), và có fallback ở tầng hiển thị `UiFormatters.ResolveEventImage(imageUrl, category)` nếu DB để `NULL`. *(Lý do: vừa đáp ứng yêu cầu ảnh thật, vừa 100% không gãy ảnh khi Docker chạy offline lúc bảo vệ).*
2. **Mở rộng trực tiếp bảng `Events` (`ImageUrl`, `IsOpen`)**:
   - Không tách bảng `Venues`; giữ `Venue` chuỗi để CRUD nhanh gọn. Chuẩn hóa Event #3 thành `"Hội trường A1 - ĐH CNTT & TT, Thái Nguyên"` trong migration & seeder để chip lọc `"Thái Nguyên"` khớp chính xác.
3. **Thống kê Dashboard `/admin/dashboard` minh bạch**:
   - `TotalTicketsCapacity`: tổng `TotalTickets` của tất cả sự kiện.
   - `TotalTicketsAllocated` & `FillRatePercent`: tính từ tồn kho thực tế đã giữ (`TotalTickets - AvailableTickets`), phản ánh đúng các sự kiện mẫu bán gần hết/hết vé như #4 (`99/100`) và #5 (`30/30`).
   - `ConfirmedBookingsTickets` & `TotalEstimatedRevenue`: tính từ các đơn `Bookings` ở trạng thái `Confirmed` (`SUM(b.Quantity * e.Price)` theo giá hiện hành trên `Event` — không sửa schema `Bookings`, phản ánh đúng doanh thu dự kiến của đơn đặt trực tiếp trên hệ thống).
4. **Cập nhật SignalR khi đóng/mở bán**:
   - Giữ nguyên chữ ký `InventoryUpdated(eventId, availableTickets, totalTickets)` (3 tham số) và bổ sung hub event riêng `EventSaleStatusUpdated(Guid eventId, bool isOpen)` khi Admin gọi `PUT /admin/events/{id}` hoặc `PATCH /admin/events/{id}/toggle-open` để mọi tab mở trang chủ/chi tiết tự khóa hoặc mở nút đặt vé tức thì.
5. **Trang Quản trị `/Admin` mở trực tiếp cho demo** *(cho tới khi làm Nhóm 3 Identity)*:
   - Ghi chú rõ đây là chế độ mở phục vụ demo đồ án trước khi tích hợp ASP.NET Identity.

## 3. Thiết kế chi tiết

### 3.1. Domain, Migration & Bảo toàn nghiệp vụ (`Ticket.Shared`, `Booking.Worker`)
- `Event` thêm `string? ImageUrl` (`MaxLength(500)`) và `bool IsOpen = true`.
- EF Core Migration `AddEventRichFields`:
  - Thêm `ImageUrl` (`nvarchar(500) NULL`), `IsOpen` (`bit NOT NULL DEFAULT 1`) vào `Events`.
  - Chạy SQL cập nhật 1 lần cho 5 sự kiện cũ (chỉ ghi `ImageUrl` khi `NULL`/rỗng; chuẩn hóa Venue Event #3 sang có `, Thái Nguyên`).
- Thực thi `IsOpen`:
  - `POST /bookings` từ chối `409 Conflict` (`"Sự kiện hiện đang tạm đóng bán vé."`) khi `!ev.IsOpen`.
  - `BookingProcessor` cập nhật nguyên tử với `Where(e => e.Id == message.EventId && e.IsOpen && e.AvailableTickets >= message.Quantity)`, trả lý do từ chối rõ ràng nếu sự kiện vừa bị đóng bán trong lúc message nằm trên queue.
  - `POST /bookings/{id}/cancel` luôn cho phép hủy đơn `Confirmed` và hoàn vé dù sự kiện đang đóng bán.
- Admin cập nhật `TotalTickets`: tính `allocated = oldTotal - oldAvailable`, từ chối `400 BadRequest` nếu `newTotal < allocated`, ngược lại cập nhật `AvailableTickets = newTotal - allocated`.

### 3.2. API Endpoints mới & mở rộng (`Ticket.Api`)
- **Mở rộng `EventEndpoints`**:
  - `GET /events`: giữ nguyên trả `List<EventSummaryDto>`; thêm tham số tùy chọn `search`, `category`, `location`, `minPrice`, `maxPrice`, `fromDate`, `toDate`, `onlyAvailable`, `onlyOpen`, `sortBy` (`date_asc` | `date_desc` | `price_asc` | `price_desc` | `tickets_desc`).
  - `GET /events/paged`: nhận cùng bộ lọc + `page` (mặc định `1`) + `pageSize` (mặc định `6`, tối đa `50`) trả về `PagedEventsDto`.
- **Thêm `AdminEndpoints` (`/admin`)**:
  - `GET /admin/dashboard`: trả `AdminDashboardDto`.
  - `GET /admin/events`: trả danh sách đầy đủ `List<EventDetailDto>` (hỗ trợ lọc `search`, `isOpen`).
  - `POST /admin/events`: tạo sự kiện mới (`AvailableTickets = TotalTickets`), tự gán ảnh theo danh mục nếu bỏ trống.
  - `PUT /admin/events/{id:guid}`: cập nhật sự kiện, đồng bộ `AvailableTickets` an toàn, phát SignalR `InventoryUpdated` & `EventSaleStatusUpdated`.
  - `PATCH /admin/events/{id:guid}/toggle-open`: đảo trạng thái `IsOpen` và phát SignalR `EventSaleStatusUpdated`.
  - `GET /admin/bookings`: lọc toàn bộ đơn theo `search` (BookingId, CorrelationId, email/tên user, tên sự kiện), `status`, `eventId`.
  - `GET /admin/bookings/export`: xuất file CSV có UTF-8 BOM (`\uFEFF`) và escape chống CSV injection (`=`, `+`, `-`, `@`, `\t`, `\r`).

### 3.3. Giao diện người dùng & Quản trị (`Ticket.Client`)
- **Trang chủ (`/`)**:
  - Card sự kiện có ảnh bìa thật `16:9` (`aspect-ratio: 16 / 9; object-fit: cover`), huy hiệu danh mục + trạng thái + badge `"Tạm đóng bán"` khi `!IsOpen`, khóa nút đặt vé khi hết vé hoặc đóng bán.
  - Thanh lọc nâng cao: Từ khóa, Chip danh mục, Khu vực (`Hà Nội`, `TP.HCM`, `Thái Nguyên`, `Đà Nẵng`), Mức giá (`Tất cả`, `Miễn phí`, `Dưới 200.000 đ`, `200.000 – 500.000 đ`, `Trên 500.000 đ`), Khoảng ngày (`Từ ngày` – `Đến ngày`), Sắp xếp (`Sắp diễn ra`, `Giá tăng dần`, `Giá giảm dần`, `Còn nhiều vé nhất`), checkbox `"Chỉ xem sự kiện còn vé & đang mở bán"`, và Phân trang `6` sự kiện/trang.
- **Chi tiết (`/Events/Details/{id}`)**: Hiển thị banner ảnh `16:9` thật sắc nét, trạng thái đóng/mở bán, khóa form đặt khi đóng bán/hết vé.
- **Quản trị (`/Admin`)**:
  - Mục `Quản trị` trên thanh navbar.
  - Thẻ KPI + biểu đồ CSS/HTML nhẹ thể hiện phân bổ trạng thái đơn & Top 5 sự kiện theo tỉ lệ lấp đầy.
  - Bảng CRUD Sự kiện kèm modal `+ Thêm sự kiện`, modal `Sửa` (có chọn preset ảnh thật + nhập URL + xem trước `16:9`), và nút 1 click `Đóng bán` / `Mở bán`.
  - Bảng Tất cả đơn đặt vé kèm tìm kiếm, lọc trạng thái/sự kiện và nút `Xuất CSV` tải qua Razor handler `/Admin?handler=ExportCsv`.
