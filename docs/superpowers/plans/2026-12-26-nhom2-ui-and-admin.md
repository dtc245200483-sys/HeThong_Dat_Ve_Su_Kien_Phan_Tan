# Nhóm 2: Mở rộng Giao diện, Ảnh thật 16:9 & Trang Quản trị (`/Admin`) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Nâng cấp `Ticket.Shared`, `Ticket.Api`, `Booking.Worker` và `Ticket.Client` để bổ sung bộ lọc/sắp xếp/phân trang, **20 sự kiện mẫu kèm ảnh chụp thật `16:9`**, trạng thái Đóng/Mở bán realtime qua SignalR, và trang **Quản trị `/Admin`** (Dashboard + biểu đồ + CRUD Sự kiện + Quản lý đơn + Xuất CSV), sau đó kiểm thử từng nút trực tiếp bằng `/browser-skill` (`bsk`).

**Architecture:** Mở rộng entity `Event` (`ImageUrl`, `IsOpen`) qua EF Core Migration `AddEventRichFields` kèm backfill an toàn cho 5 sự kiện cũ trên `sqlserver_data` và seed bổ sung 15 sự kiện mới theo `Id`. Giữ nguyên `GET /events` trả mảng `List<EventSummaryDto>` (thêm filter/sort tùy chọn) và bổ sung `GET /events/paged` (`PagedEventsDto`) cho phân trang UI; thêm `AdminEndpoints` (`/admin/*`) và hub event `EventSaleStatusUpdated` trên `TicketHub`. Trên `Ticket.Client`, đóng gói cục bộ 10 ảnh thật `16:9` (`800x450` JPEG) tại `wwwroot/images/events/` để chạy offline ổn định trong Docker.

**Tech Stack:** .NET 10, ASP.NET Core Minimal API, SignalR (`TicketHub` + local `@microsoft/signalr`), Razor Pages, EF Core 10 + SQL Server 2022, Nano Banana (`image-generator`), xUnit, Docker Compose, BrowserSkill (`bsk`).

**Spec:** [2026-12-26-nhom2-ui-and-admin-design.md](../specs/2026-12-26-nhom2-ui-and-admin-design.md), `docs/HUONG-DAN-CHUNG.md`, `docs/03-he-thong-dat-ve-su-kien-phan-tan.md (1).pdf`.

---

## Global Constraints

- Giữ nguyên 5 API tối thiểu Đề tài 03 (`GET /events`, `GET /events/{id}`, `POST /bookings`, `GET /bookings/{id}`, `GET /users/{userId}/bookings`) không yêu cầu Auth.
- Giữ nguyên định dạng trả về mảng JSON `EventSummaryDto[]` của `GET /events`; không phá vỡ luồng `Pending -> Confirmed / Rejected -> Cancelled` đặt vé theo `Quantity`.
- Không thêm giữ ghế 10 phút hay thanh toán VietQR/Webhook.
- Toàn bộ 10 ảnh sự kiện mặc định là **ảnh thật tỉ lệ `16:9`** lưu cục bộ trong `src/Ticket.Client/wwwroot/images/events/*.jpg` (tối ưu kích thước web, 0 phụ thuộc CDN ngoài), đồng thời cho phép Admin nhập URL ngoài nếu muốn.
- Không ghi cứng mật khẩu/secret vào mã nguồn; mọi biến động schema SQL Server phải đi qua EF Core Migrations.

## Review Focus

1. **Tương thích `GET /events` & giới hạn biên `GET /events/paged`**: `GET /events` không truyền query vẫn trả đủ danh sách phẳng `EventSummaryDto[]`; `GET /events/paged` với `page <= 0`, `page > totalPages` hoặc `pageSize > 50` phải clamp an toàn, không lỗi chia 0 hay trả sai `TotalPages`.
2. **An toàn `TotalTickets` & `IsOpen` dưới tải đồng thời**: Sửa `TotalTickets < (oldTotal - oldAvailable)` trong `PUT /admin/events/{id}` phải bị từ chối `400 BadRequest` (`AvailableTickets` không bao giờ âm); khi `IsOpen = false`, cả `POST /bookings` (`409`) lẫn message đang chờ trên queue trong `BookingProcessor` đều bị từ chối nguyên tử, nhưng `POST /bookings/{id}/cancel` cho đơn đã `Confirmed` vẫn phải hoàn vé bình thường.
3. **Xuất CSV an toàn tiếng Việt & chống CSV Injection**: `/admin/bookings/export` và `/Admin?handler=ExportCsv` phải xuất UTF-8 BOM (`\uFEFF`), escape ngoặc kép/dấu phẩy, và vô hiệu hóa công thức (`=`, `+`, `-`, `@`, `\t`, `\r` ở đầu ô) để mở bằng Excel Windows không lỗi font và không thực thi macro.
4. **Nâng cấp DB đang chạy (`sqlserver_data`) không mất trạng thái**: Migration `AddEventRichFields` chỉ backfill `ImageUrl` khi đang `NULL`/rỗng và chuẩn hóa Venue Event #3 sang có `, Thái Nguyên`; `DatabaseSeeder` chỉ chèn các sự kiện #6–#20 chưa tồn tại theo `Id` mà không ghi đè tồn kho/chỉnh sửa của các sự kiện đã có.
5. **Tải ảnh `16:9` trong Docker & Modal CRUD `/Admin`**: Toàn bộ thẻ ảnh trên `/`, `/Events/Details`, `/Admin` (kể cả modal Thêm/Sửa) phải phục vụ qua static assets thành công (HTTP 200, `naturalWidth > 0`) kể cả khi mất mạng ngoài, và modal `/Admin` không bị lỗi CSS `.fade` khi đóng/mở liên tiếp.

---

### Task 1: Sinh bộ 10 ảnh chụp thật `16:9` & Bảng tra cứu Preset (`Ticket.Client`)

**Files:**
- Create: `src/Ticket.Client/wwwroot/images/events/concert-stage.jpg`
- Create: `src/Ticket.Client/wwwroot/images/events/acoustic-night.jpg`
- Create: `src/Ticket.Client/wwwroot/images/events/tech-summit.jpg`
- Create: `src/Ticket.Client/wwwroot/images/events/workshop-dev.jpg`
- Create: `src/Ticket.Client/wwwroot/images/events/ai-robotics.jpg`
- Create: `src/Ticket.Client/wwwroot/images/events/jazz-lounge.jpg`
- Create: `src/Ticket.Client/wwwroot/images/events/startup-pitch.jpg`
- Create: `src/Ticket.Client/wwwroot/images/events/indie-fest.jpg`
- Create: `src/Ticket.Client/wwwroot/images/events/gamedev-expo.jpg`
- Create: `src/Ticket.Client/wwwroot/images/events/city-marathon.jpg`
- Create: `src/Ticket.Shared/Messaging/EventImageCatalog.cs` (danh sách đường dẫn `/images/events/*.jpg`, tên hiển thị tiếng Việt, mapping mặc định theo danh mục — dùng chung giữa `DatabaseSeeder`, `AdminEndpoints`, và `Ticket.Client`!)

**Interfaces:**
- `EventImageCatalog.DefaultPresets`: `IReadOnlyList<EventImagePreset>` với `(string Url, string Label, string Category)`
- `EventImageCatalog.ResolveFallbackUrl(string? imageUrl, string? category)`: trả về `imageUrl` hợp lệ nếu có, ngược lại chọn đúng ảnh thật mặc định theo `category`.

- [ ] **Step 1: Dùng `image-generator` (Nano Banana) sinh 10 ảnh chụp thật khung cảnh sự kiện (`16:9` photorealistic), sau đó resize/nén chuẩn `800×450` JPEG (`System.Drawing` / PowerShell) vào `src/Ticket.Client/wwwroot/images/events/*.jpg`**
- [ ] **Step 2: Kiểm tra kích thước (mỗi file `> 10 KB` và `< 250 KB`), tỉ lệ `16:9` (`800x450`), và xem thử ảnh thật bằng `read_file` để đảm bảo sắc nét**
- [ ] **Step 3: Viết test cho `EventImageCatalog` trong `tests/Ticket.Api.Tests/TicketApiTests.cs` (RED -> GREEN) và tạo `src/Ticket.Shared/Messaging/EventImageCatalog.cs`**
- [ ] **Step 4: Commit ảnh & `EventImageCatalog`**

---

### Task 2: Mở rộng Entity `Event`, EF Migration `AddEventRichFields`, `DatabaseSeeder` 20 sự kiện & Bảo vệ `IsOpen`

**Files:**
- Modify: `src/Ticket.Shared/Entities/Event.cs` (thêm `ImageUrl`, `IsOpen = true`)
- Modify: `src/Ticket.Shared/DTOs/EventDtos.cs` (bổ sung `ImageUrl`, `IsOpen` vào `EventSummaryDto` & `EventDetailDto`; thêm `PagedEventsDto`, `UpsertEventRequest`, `AdminDashboardDto`, `EventSalesStatDto`)
- Modify: `src/Ticket.Shared/Data/TicketingDbContext.cs` (cấu hình `ImageUrl` `MaxLength(500)`, `IsOpen` default `true`, index `EventDate`, `Category`, `IsOpen`)
- Modify: `src/Ticket.Shared/Data/DatabaseSeeder.cs` (chèn bổ sung đủ 20 sự kiện mẫu phân bổ Hà Nội / TP.HCM / Thái Nguyên / Đà Nẵng theo từng `Id` còn thiếu, gán đúng `/images/events/*.jpg`, sửa Event #3 sang `"Hội trường A1 - ĐH CNTT & TT, Thái Nguyên"`)
- Modify: `src/Ticket.Api/Mapping/DtoMappings.cs`
- Modify: `src/Ticket.Api/Endpoints/BookingEndpoints.cs` (từ chối `409 Conflict` khi `!ev.IsOpen` ở `POST /bookings`, giữ `CancelBooking` hoàn vé bình thường khi `!ev.IsOpen`)
- Modify: `src/Booking.Worker/Services/BookingProcessor.cs` (điều kiện `e.IsOpen && e.AvailableTickets >= message.Quantity`, phân biệt lý do từ chối đóng bán)
- Create: `src/Ticket.Shared/Data/Migrations/*_AddEventRichFields.cs` (bổ sung cột + SQL backfill 5 sự kiện cũ không làm mất dữ liệu)
- Test: `tests/Ticket.Api.Tests/TicketApiTests.cs` (cập nhật 20 sự kiện seeded, test `POST /bookings` trả 409 khi `IsOpen == false`, test `CancelBooking` vẫn OK khi `IsOpen == false`)
- Test: `tests/Booking.Worker.Tests/BookingProcessorTests.cs` (test `BookingProcessor` từ chối nguyên tử khi `IsOpen == false`)

**Interfaces:**
- `EventSummaryDto(Guid Id, string Title, string Venue, DateTimeOffset EventDate, string Category, int TotalTickets, int AvailableTickets, decimal Price, string? ImageUrl = null, bool IsOpen = true)`
- `EventDetailDto(Guid Id, string Title, string Venue, DateTimeOffset EventDate, string Category, string Description, int TotalTickets, int AvailableTickets, decimal Price, DateTimeOffset CreatedAt, string? ImageUrl = null, bool IsOpen = true)`
- `PagedEventsDto(List<EventSummaryDto> Items, int Page, int PageSize, int TotalCount, int TotalPages, List<string> Categories, List<string> Locations)`

- [ ] **Step 1: Viết các unit tests RED (tổng 20 sự kiện mẫu, `POST /bookings` -> 409 khi `IsOpen = false`, `CancelBooking` -> 200 khi `IsOpen = false`, `BookingProcessor` -> `Rejected` khi `IsOpen = false`)**
- [ ] **Step 2: Chạy test xác nhận FAIL đúng nguyên nhân**
- [ ] **Step 3: Cập nhật `Event`, `EventDtos`, `TicketingDbContext`, `DatabaseSeeder`, `DtoMappings`, `BookingEndpoints`, `BookingProcessor` và tạo EF Migration `AddEventRichFields` (gồm lệnh SQL backfill ảnh + Venue Event #3)**
- [ ] **Step 4: Chạy toàn bộ solution tests (`dotnet test --no-build`) xác nhận PASS, commit Task 2**

---

### Task 3: Nâng cấp `EventEndpoints`, SignalR `EventSaleStatusUpdated` & `AdminEndpoints` (`/admin/*`)

**Files:**
- Create: `src/Ticket.Api/Endpoints/AdminEndpoints.cs`
- Modify: `src/Ticket.Api/Endpoints/EventEndpoints.cs` (`GET /events` hỗ trợ filters/sort mới mà giữ nguyên JSON array; thêm `GET /events/paged`)
- Modify: `src/Ticket.Api/Program.cs` (đăng ký `app.MapAdminEndpoints()`)
- Modify: `src/Ticket.Client/Services/UiFormatters.cs` (nếu cần đồng bộ label; hoặc CSV formatter ở `AdminEndpoints.cs` / `Ticket.Shared`)
- Test: `tests/Ticket.Api.Tests/TicketApiTests.cs`

**Interfaces:**
- `EventEndpoints`:
  - `GET /events?search=&category=&location=&minPrice=&maxPrice=&fromDate=&toDate=&onlyAvailable=&onlyOpen=&sortBy=` -> `List<EventSummaryDto>`
  - `GET /events/paged?...&page=1&pageSize=6` -> `PagedEventsDto`
- `AdminEndpoints` (`/admin`):
  - `GET /admin/dashboard` -> `AdminDashboardDto`
  - `GET /admin/events?search=&isOpen=` -> `List<EventDetailDto>`
  - `POST /admin/events` (`UpsertEventRequest`) -> `201 Created` (`EventDetailDto`)
  - `PUT /admin/events/{id:guid}` (`UpsertEventRequest`) -> `200 OK` (`EventDetailDto`) hoặc `400` nếu `TotalTickets < allocated`; phát SignalR `InventoryUpdated` & `EventSaleStatusUpdated`
  - `PATCH /admin/events/{id:guid}/toggle-open` -> `200 OK` (`EventDetailDto`); phát SignalR `EventSaleStatusUpdated`
  - `GET /admin/bookings?search=&status=&eventId=&take=100` -> `List<BookingDetailDto>`
  - `GET /admin/bookings/export?search=&status=&eventId=` -> CSV (`text/csv; charset=utf-8` kèm BOM + công thức escaped)
- SignalR Hub `TicketHub`: thêm event broadcast `EventSaleStatusUpdated(Guid eventId, bool isOpen)`.

- [ ] **Step 1: Viết các test RED trong `TicketApiTests.cs` cho: lọc giá/địa điểm/ngày & `GET /events/paged`, `GET /admin/dashboard`, `POST / PUT / PATCH toggle-open` (bao gồm `TotalTickets < allocated` -> 400), `GET /admin/bookings`, và `GET /admin/bookings/export` (UTF-8 BOM + chống CSV formula injection `=SUM(...)`)**
- [ ] **Step 2: Chạy test xác nhận FAIL**
- [ ] **Step 3: Cài đặt `EventEndpoints` (thêm bộ lọc + `/events/paged`) và `AdminEndpoints` + SignalR `EventSaleStatusUpdated`, gắn vào `Program.cs`**
- [ ] **Step 4: Chạy toàn bộ test suite (`dotnet test --no-build`) xác nhận PASS, commit Task 3**

---

### Task 4: Giao diện Người dùng nâng cao (`/` ảnh 16:9, bộ lọc, phân trang, Details & SignalR `EventSaleStatusUpdated`)

**Files:**
- Modify: `src/Ticket.Client/Services/TicketApiClient.cs` (thêm `GetPagedEventsAsync` và các method `/admin/*` chuẩn bị cho Task 5)
- Modify: `src/Ticket.Client/Services/UiFormatters.cs` (thêm `ResolveEventImageUrl`)
- Modify: `src/Ticket.Client/Pages/Shared/_Layout.cshtml` (thêm mục điều hướng `Quản trị` -> `/Admin`)
- Modify: `src/Ticket.Client/Pages/Index.cshtml.cs` & `Index.cshtml` (ảnh thật `16:9`, bộ lọc khu vực/giá/ngày/còn vé, sắp xếp, phân trang 6/trang, huy hiệu Đóng bán)
- Modify: `src/Ticket.Client/Pages/Events/Details.cshtml` (banner `16:9` lớn, badge Đóng bán & khóa form khi `!IsOpen`)
- Modify: `src/Ticket.Client/wwwroot/js/site.js` (lắng nghe thêm `EventSaleStatusUpdated` để khóa/mở form đặt vé tức thì trên tab đang mở)
- Modify: `src/Ticket.Client/wwwroot/css/site.css` (style `.et-cover-16x9`, `.et-pagination`, `.et-admin-*` chart bars & table styling)

- [ ] **Step 1: Cập nhật `TicketApiClient`, `UiFormatters`, `_Layout.cshtml`, `site.css`, và `site.js` (`EventSaleStatusUpdated`)**
- [ ] **Step 2: Nâng cấp `Index.cshtml.cs` & `Index.cshtml` (thẻ ảnh thật 16:9, bộ lọc nâng cao, sắp xếp, phân trang) và `Events/Details.cshtml`**
- [ ] **Step 3: Build `Ticket.Client` + toàn bộ solution (`dotnet build -m:2`) đảm bảo 0 lỗi biên dịch**

---

### Task 5: Trang Quản trị gọn `/Admin` (Dashboard, Biểu đồ, CRUD Sự kiện, Đóng/Mở bán & Xuất CSV)

**Files:**
- Create: `src/Ticket.Client/Pages/Admin/Index.cshtml.cs`
- Create: `src/Ticket.Client/Pages/Admin/Index.cshtml`
- Modify: `src/Ticket.Client/wwwroot/js/site.js` (helper modal Thêm/Sửa Sự kiện, live thumbnail preview `16:9` khi chọn preset ảnh hoặc nhập URL, tránh race `.fade` tương tự modal hủy vé)

**Interfaces:**
- Route `/Admin` (`Ticket.Client.Pages.AdminPanel.IndexModel`, tránh trùng namespace):
  - `OnGetAsync(string? tab, string? bookingSearch, string? bookingStatus, Guid? bookingEventId, string? eventSearch)`
  - `OnPostCreateEventAsync(...)` -> gọi `POST /admin/events`
  - `OnPostUpdateEventAsync(...)` -> gọi `PUT /admin/events/{id}`
  - `OnPostToggleOpenAsync(Guid eventId)` -> gọi `PATCH /admin/events/{id}/toggle-open`
  - `OnGetExportCsvAsync(...)` -> gọi `TicketApiClient.ExportAdminBookingsCsvAsync(...)` trả `File(bytes, "text/csv; charset=utf-8", "bookings-export.csv")`

- [ ] **Step 1: Viết `Pages/Admin/Index.cshtml.cs` và `Index.cshtml` (Dashboard KPI + CSS/HTML bar charts, bảng Events kèm `+ Thêm sự kiện`, `Sửa`, `Đóng/Mở bán`, bảng Đơn đặt vé kèm lọc & nút `Xuất CSV`)**
- [ ] **Step 2: Bổ sung JS cho modal Sự kiện & live preview ảnh `16:9` trong `site.js`**
- [ ] **Step 3: Build toàn solution và kiểm tra chạy toàn bộ unit tests (`dotnet test --no-build`)**
- [ ] **Step 4: Commit Task 4 + Task 5**

---

### Task 6: Rebuild Docker, Kiểm thử `/browser-skill` (`bsk`) từng nút + 2-Tab SignalR & Cập nhật Docs

**Files:**
- Modify: `docs/architecture-and-report.md` (cập nhật 20 sự kiện, ảnh thật 16:9, bộ lọc/phân trang, `/Admin` Dashboard + CRUD + CSV, `EventSaleStatusUpdated`)
- Modify: `README.md` (cập nhật link `/Admin`, hướng dẫn bộ lọc & xuất CSV)

- [ ] **Step 1: Build lần lượt 4 image .NET Docker (`ticket-api`, `booking-worker`, `audit-worker`, `ticket-client`) và khởi chạy `docker compose up -d`, kiểm tra 6/6 container `(healthy)`**
- [ ] **Step 2: Chạy toàn bộ test đơn vị (`dotnet test`) & script phân tán thực tế (`tests/verify-distributed-resilience.ps1`) bảo đảm Nhóm 1 vẫn pass 100%**
- [ ] **Step 3: Kiểm thử trực tiếp từng nút qua BrowserSkill (`bsk`) + Debug capture (`console`/`network`)**:
  - **Trang chủ `/`**: kiểm tra ảnh thật `16:9` load (`naturalWidth > 0`, HTTP 200), thử từng bộ lọc (từ khóa, chip danh mục, địa điểm `Thái Nguyên`/`Hà Nội`/`TP.HCM`, mức giá, khoảng ngày, sắp xếp `Giá tăng`/`Giảm`/`Nhiều vé`, checkbox `Chỉ còn vé & mở bán`), chuyển các trang phân trang `1 -> 2 -> 3 -> 4`, bấm `Đặt lại`.
  - **Luồng 2 Tab Realtime với `/Admin`**: Mở Tab 1 ở `/` hoặc `/Events/Details/{id}`; trên Tab 2 vào `/Admin`, bấm **`+ Thêm sự kiện`** (tạo sự kiện mới 2 vé, chọn ảnh preset), quay sang Tab 1 tìm và kiểm tra ảnh & nút đặt; trên Tab 2 bấm **`Đóng bán`** -> kiểm tra Tab 1 tự khóa sang `"Tạm đóng bán"` qua SignalR (không F5); bấm **`Mở bán`** -> Tab 1 mở lại; bấm **`Sửa`** tăng/đổi giá -> xác nhận; đặt 1 vé rồi trên `/Admin` tìm đơn, lọc trạng thái, bấm **`Xuất CSV`** kiểm tra HTTP 200 + UTF-8 BOM + dữ liệu thật.
  - **Kiểm tra Responsive iPhone 14**: kiểm tra `/`, `/Events/Details`, `/Admin` trên viewport `iphone-14` + chụp ảnh kiểm tra bằng mắt.
  - **Nếu gặp bất kỳ lỗi UI/API nào**: sửa ngay, viết regression test khóa cứng lỗi đó, rebuild Docker và test lại bằng `bsk`.
- [ ] **Step 4: Cập nhật `docs/architecture-and-report.md` & `README.md`, chạy `dotnet test` lần cuối sau commit cuối cùng và dọn sạch workspace `.superpowers/`**
