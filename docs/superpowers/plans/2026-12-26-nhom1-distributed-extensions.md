# Nhóm 1 Distributed Extensions & BrowserSkill E2E Verification Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Nâng cấp hệ thống đặt vé sự kiện phân tán (.NET 10) với đầy đủ các mở rộng phân tán cốt lõi của Nhóm 1 (SignalR realtime, Delayed Retry + Outbox Locking + DLQ Replay UI, `Audit.Worker` Pub/Sub service, HealthCheck/Structured Logging, Stress & Resilience Tests) không xung đột Đề tài 03, và kiểm thử trực tiếp toàn bộ giao diện qua `/browser-skill` (`bsk`).

**Architecture:** Giữ nguyên luồng cốt lõi của Đề tài 03 (`Ticket.Client -> Ticket.Api -> Outbox -> RabbitMQ (booking.requests) -> Booking.Worker -> SQL Server`). Bổ sung exchange Pub/Sub `ticketing.events` (Fanout) phát `BookingOutcomeEvent` khi đơn `Confirmed`/`Rejected`/`Cancelled` tới hai subscriber độc lập: container mới `Audit.Worker` (ghi `AuditLogs`) và `RealtimeNotificationWorker` trong `Ticket.Api` (đẩy SignalR tới các trình duyệt qua `/hubs/tickets`). Tách Delayed Retry bằng RabbitMQ TTL+DLX để không chặn consumer `prefetch=1`, thêm khóa `UPDLOCK, READPAST` cho `OutboxPublisherWorker`, và cung cấp trang Giám sát hệ thống (`/System`) xem Health/Outbox/Audit/DLQ và replay DLQ.

**Tech Stack:** .NET 10, ASP.NET Core Minimal API, SignalR (`Microsoft.AspNetCore.SignalR` + `@microsoft/signalr` local bundle), Razor Pages, EF Core 10 + SQL Server 2022, RabbitMQ.Client 7.1.2, Serilog (`Serilog.AspNetCore` / `Serilog.Extensions.Hosting`), xUnit, Docker Compose, BrowserSkill (`bsk` CLI).

**Spec:** `docs/HUONG-DAN-CHUNG.md`, `docs/03-he-thong-dat-ve-su-kien-phan-tan.md (1).pdf`, và yêu cầu Nhóm 1 + `/browser-skill` của người dùng.

---

## Global Constraints

- Giữ nguyên toàn bộ 5 API tối thiểu của Đề tài 03 (`GET /events`, `GET /events/{id}`, `POST /bookings`, `GET /bookings/{id}`, `GET /users/{userId}/bookings`) không yêu cầu Auth.
- Giữ nguyên vòng đời trạng thái gốc của Đề tài 03 (`Pending -> Confirmed / Rejected`, `Confirmed -> Cancelled`).
- Không ghi cứng mật khẩu hoặc secret vào mã nguồn; mọi cấu hình môi trường tách qua `.env` / biến môi trường / `appsettings`.
- Mỗi service .NET (`Ticket.Api`, `Ticket.Client`, `Booking.Worker`, `Audit.Worker`) phải có `Dockerfile` riêng, chạy và giao tiếp qua Docker network `ticketing-net` trong `docker-compose.yml`.
- Không dùng CDN ngoài cho SignalR JS client (lưu cục bộ tại `src/Ticket.Client/wwwroot/lib/signalr/signalr.min.js`) để chạy ổn định offline trong Docker.
- Không tuyên bố hoàn thành nếu chưa build, chạy `dotnet test`, kiểm chứng trên Docker Compose thật, và nhấn thử toàn bộ nút/luồng trực tiếp bằng `bsk` (`browser-skill`).

## Review Focus

1. **Outbox head-of-line blocking & retry bão hòa**: Một `OutboxMessage` payload hỏng hoặc lỗi vĩnh viễn không được chặn các message kế tiếp trong batch, và nhiều instance `Ticket.Api` không được publish trùng batch khi scale.
2. **Delayed retry & Dead-letter loop**: Khi chuyển sang Delayed Retry Queue (`x-message-ttl` -> DLX về `ticketing.exchange`), phải giữ nguyên `x-retry-count` và `x-last-error` để sau đúng `MaxRetries` đẩy sang `booking.requests.dlq` thay vì loop vô hạn; DLQ replay phải reset `x-retry-count = 0` và không tạo bản sao khi đang ở `ProcessedMessages`.
3. **SignalR connection trong Docker (`Ticket.Client` container vs Browser trên host)**: Trình duyệt trên host (`http://localhost:5226`) phải kết nối được SignalR Hub tới `http://localhost:5000/hubs/tickets` (`PublicApiBaseUrl`) với CORS hợp lệ, đồng thời UI vẫn hoạt động nếu WebSocket fallback sang Long Polling hoặc SignalR tạm mất kết nối.
4. **Idempotency của `Audit.Worker` & `Outbox` khi Broker sập**: `Audit.Worker` phải chống ghi trùng `AuditLogs` (qua `ProcessedMessages` với `ConsumerName = "Audit.Worker"`) khi RabbitMQ giao lại message hoặc replay DLQ.
5. **Trạng thái `100` concurrent requests & `CancelBooking` race**: Cạnh tranh đồng thời 100 request đặt vé cuối cùng không bao giờ làm `AvailableTickets < 0` và `Bookings` không vượt quá tồn kho; dữ liệu test stress không làm bẩn số lượng vé mặc định của môi trường demo sau khi test xong.

---

### Task 1: Delayed Retry Queue, Channel Separation & Safe Outbox Locking

**Files:**
- Modify: `src/Ticket.Shared/Messaging/RabbitMqConstants.cs`
- Modify: `src/Ticket.Shared/Messaging/RabbitMqTopology.cs`
- Modify: `src/Ticket.Shared/Entities/OutboxMessage.cs`
- Modify: `src/Ticket.Api/Messaging/OutboxPublisherWorker.cs`
- Modify: `src/Booking.Worker/Services/BookingConsumerWorker.cs`
- Modify: `src/Booking.Worker/Services/DeliveryRetryHelper.cs`
- Create: `src/Ticket.Shared/Data/Migrations/*_AddOutboxFailureAndAuditSupport.cs` (gộp migration với Task 2)
- Test: `tests/Booking.Worker.Tests/ResilienceAndHealthTests.cs`
- Test: `tests/Ticket.Api.Tests/TicketApiTests.cs`

**Interfaces:**
- `RabbitMqConstants`: thêm `BookingRetryExchange = "ticketing.retry"`, `BookingRetryQueue = "booking.requests.retry"`, `BookingRetryRoutingKey = "booking.requested.retry"`.
- `RabbitMqTopology.DeclareAsync(IChannel channel, CancellationToken ct)` khai báo thêm `booking.requests.retry` với `x-dead-letter-exchange = ticketing.exchange`, `x-dead-letter-routing-key = booking.requested`.
- `OutboxMessage`: thêm `bool IsFailed { get; set; }` (đánh dấu sau khi vượt `MaxOutboxRetries = 10` để không chặn batch).
- `OutboxPublisherWorker.PublishPendingBatchAsync(CancellationToken ct)`: dùng `UPDLOCK, READPAST` trong transaction trên SQL Server (`IsSqlServer()`), tiếp tục xử lý message sau khi 1 message lỗi, và đánh dấu `IsFailed = true` khi `RetryCount >= 10`.

- [ ] **Step 1: Viết unit tests cho `OutboxPublisherWorker` bỏ qua message lỗi / đánh dấu `IsFailed` và `DeliveryRetryHelper` retry properties**

```csharp
[Fact]
public async Task PublishPendingBatchAsync_ContinuesBatchAndMarksFailed_AfterMaxRetries()
```

- [ ] **Step 2: Chạy test mới để xác nhận FAIL**

Run: `dotnet test tests/Ticket.Api.Tests/Ticket.Api.Tests.csproj --filter PublishPendingBatchAsync_ContinuesBatchAndMarksFailed`
Expected: FAIL vì chưa có `IsFailed` và hành vi tiếp tục batch.

- [ ] **Step 3: Cập nhật `RabbitMqConstants`, `RabbitMqTopology`, `OutboxMessage`, `OutboxPublisherWorker` và `BookingConsumerWorker`**
  - `BookingConsumerWorker` bỏ `Task.Delay` trong `ReceivedAsync`; mở channel publish riêng (`IChannel retryChannel`) để đẩy sang `BookingRetryExchange` với `Expiration = (_workerOptions.RetryDelayMs * nextRetryCount).ToString()`, rồi `BasicAckAsync` message cũ.
  - `OutboxPublisherWorker`: trên SQL Server mở transaction `FromSqlRaw("SELECT TOP (20) * FROM OutboxMessages WITH (UPDLOCK, READPAST) WHERE PublishedAt IS NULL AND IsFailed = 0 ORDER BY CreatedAt")`; nếu publish 1 message lỗi thì tăng `RetryCount`, lưu `LastError`, set `IsFailed = RetryCount >= 10`, lưu DB và xử lý tiếp các message còn lại trong batch.

- [ ] **Step 4: Chạy toàn bộ unit tests để xác nhận PASS**

Run: `dotnet test HeThongDatVeSuKienPhanTan.slnx`
Expected: PASS tất cả test hiện có + test mới.

---

### Task 2: Pub/Sub `ticketing.events` & Service thứ 2 `Audit.Worker` (`AuditLogs`)

**Files:**
- Create: `src/Ticket.Shared/Contracts/BookingOutcomeEvent.cs`
- Create: `src/Ticket.Shared/Entities/AuditLog.cs`
- Create: `src/Ticket.Shared/DTOs/SystemDtos.cs`
- Modify: `src/Ticket.Shared/Data/TicketingDbContext.cs`
- Modify: `src/Ticket.Shared/Messaging/RabbitMqConstants.cs`
- Modify: `src/Ticket.Shared/Messaging/RabbitMqTopology.cs`
- Modify: `src/Booking.Worker/Services/BookingProcessor.cs`
- Modify: `src/Ticket.Api/Endpoints/BookingEndpoints.cs`
- Create: `src/Audit.Worker/Audit.Worker.csproj`
- Create: `src/Audit.Worker/Program.cs`
- Create: `src/Audit.Worker/Dockerfile`
- Create: `src/Audit.Worker/appsettings.json`
- Create: `src/Audit.Worker/appsettings.Development.json`
- Create: `src/Audit.Worker/Services/AuditConsumerWorker.cs`
- Create: `src/Audit.Worker/Services/AuditProcessor.cs`
- Create: `src/Audit.Worker/Services/AuditHealth.cs`
- Modify: `HeThongDatVeSuKienPhanTan.slnx`
- Modify: `docker-compose.yml`
- Create: `src/Ticket.Shared/Data/Migrations/*_AddAuditLogsAndOutboxStatus.cs`
- Create: `tests/Audit.Worker.Tests/Audit.Worker.Tests.csproj` & `AuditProcessorTests.cs`

**Interfaces:**
- `BookingOutcomeEvent(Guid MessageId, Guid BookingId, Guid EventId, Guid UserId, int Quantity, string Status, string? RejectionReason, int AvailableTickets, int TotalTickets, string CorrelationId, DateTimeOffset OccurredAt)`
- `RabbitMqConstants`: `EventsExchange = "ticketing.events"` (Fanout), `AuditQueue = "audit.booking.events"`, `AuditDeadLetterQueue = "audit.booking.events.dlq"`, `RealtimeQueue = "realtime.booking.events"`.
- `BookingProcessor` & `BookingEndpoints.CancelBooking`: ghi thêm `OutboxMessage` loại `nameof(BookingOutcomeEvent)` (hoặc publish sau commit) — dùng `OutboxMessage` ghi trong cùng transaction giúp đảm bảo 100% không mất event sang `ticketing.events` ngay cả khi RabbitMQ tắt! `OutboxPublisherWorker` phân biệt `EventType == nameof(BookingOutcomeEvent)` để publish vào `RabbitMqConstants.EventsExchange` (routingKey `""`).
- `AuditProcessor.ProcessAsync(BookingOutcomeEvent evt, CancellationToken ct)`: kiểm tra `ProcessedMessages` (`ConsumerName = "Audit.Worker"`, hoặc composite key `(MessageId, ConsumerName)` — **Lưu ý thiết kế quan trọng**: hiện `ProcessedMessages` có PK chỉ là `MessageId`, và vì `BookingRequestedEvent` dùng `MessageId` khác với `BookingOutcomeEvent.MessageId`, hoặc dùng composite PK `(MessageId, ConsumerName)` nếu cùng `MessageId` dùng chung nhiều consumer! Đổi `ProcessedMessage` PK sang `(MessageId, ConsumerName)` hoặc dùng `Guid.NewGuid()` riêng cho `BookingOutcomeEvent.MessageId`!). Dùng `Guid.NewGuid()` cho `BookingOutcomeEvent.MessageId` giữ nguyên PK `MessageId` không phá migration cũ, đồng thời mỗi `AuditLog` ghi `EventType/Action`, `BookingId`, `EventId`, `UserId`, `Quantity`, `Detail`, `CorrelationId`, `OccurredAt`.

- [ ] **Step 1: Tạo `Audit.Worker.Tests` với test ghi `AuditLog` cho `Confirmed`/`Rejected`/`Cancelled` và test idempotency trùng `MessageId`**
- [ ] **Step 2: Chạy test mới để xác nhận FAIL**
- [ ] **Step 3: Thêm `BookingOutcomeEvent`, `AuditLog`, cập nhật `TicketingDbContext`, `RabbitMqTopology`, `OutboxPublisherWorker`, `BookingProcessor`, `CancelBooking`, tạo `Audit.Worker` + `Dockerfile` + `docker-compose.yml` + EF Migration `AddAuditLogsAndOutboxStatus`**
- [ ] **Step 4: Chạy `dotnet test` toàn solution và kiểm tra PASS**

---

### Task 3: SignalR Realtime Inventory & Booking Status (`Ticket.Api` + `Ticket.Client`)

**Files:**
- Create: `src/Ticket.Api/Hubs/TicketHub.cs`
- Create: `src/Ticket.Api/Messaging/RealtimeNotificationWorker.cs`
- Modify: `src/Ticket.Api/Program.cs` (MapHub `/hubs/tickets`, CORS hỗ trợ `AllowCredentials` với `SetIsOriginAllowed(_ => true)` hoặc cấu hình origin)
- Create: `src/Ticket.Client/wwwroot/lib/signalr/signalr.min.js` (tải/copy từ package/official `@microsoft/signalr` để lưu cục bộ)
- Modify: `src/Ticket.Client/Pages/Shared/_Layout.cshtml` (nạp `signalr.min.js`, truyền `data-hub-url="@($"{ApiClient.PublicApiBaseUrl}/hubs/tickets")"`)
- Modify: `src/Ticket.Client/wwwroot/js/site.js` (kết nối SignalR tự động reconnect, lắng nghe `InventoryUpdated` cập nhật DOM card/chi tiết sự kiện theo `data-event-id`, và `BookingStatusUpdated` cập nhật/reload trang `/Bookings/Status` & `/Bookings/MyBookings`)
- Modify: `src/Ticket.Client/Pages/Index.cshtml`, `src/Ticket.Client/Pages/Events/Details.cshtml`, `src/Ticket.Client/Pages/Bookings/Status.cshtml`, `src/Ticket.Client/Pages/Bookings/MyBookings.cshtml` (gắn `data-event-id`, `data-booking-id`, `data-total-tickets` cho DOM update)

**Interfaces:**
- SignalR Client Methods:
  - `InventoryUpdated(Guid eventId, int availableTickets, int totalTickets)`
  - `BookingStatusUpdated(Guid bookingId, Guid eventId, Guid userId, string status, string? rejectionReason, DateTimeOffset occurredAt)`

- [ ] **Step 1: Tạo `TicketHub` và `RealtimeNotificationWorker` lắng nghe `realtime.booking.events` trên RabbitMQ và broadcast qua `IHubContext<TicketHub>`**
- [ ] **Step 2: Lưu cục bộ `signalr.min.js` vào `src/Ticket.Client/wwwroot/lib/signalr/` và cập nhật `_Layout.cshtml`, `site.js`, các Razor pages (`data-event-id` / `data-booking-id`)**
- [ ] **Step 3: Build toàn solution và kiểm tra `GET /hubs/tickets/negotiate` hoạt động**

---

### Task 4: System Monitor & DLQ Replay UI, Full Health Checks & Structured Logging

**Files:**
- Modify: `src/Ticket.Api/Ticket.Api.csproj`, `src/Booking.Worker/Booking.Worker.csproj`, `src/Audit.Worker/Audit.Worker.csproj`, `src/Ticket.Client/Ticket.Client.csproj` (thêm `Serilog.AspNetCore` / `Serilog.Extensions.Hosting` structured console logging kèm `CorrelationId`)
- Create: `src/Ticket.Api/Endpoints/SystemEndpoints.cs` (`GET /system/overview`, `GET /system/dlq`, `POST /system/dlq/replay`, `GET /system/audit-logs`)
- Create: `src/Ticket.Api/Messaging/DlqAdminService.cs` (peek tối đa N message từ `booking.requests.dlq` và `audit.booking.events.dlq`, replay về `ticketing.exchange` / `ticketing.events` với reset `x-retry-count = 0`)
- Modify: `src/Ticket.Api/Program.cs` (nâng cấp `GET /health` check cả SQL Server + RabbitMQ, hỗ trợ `--healthcheck` flag cho Docker `HEALTHCHECK` không cần `curl`)
- Modify: `src/Ticket.Client/Program.cs` (hỗ trợ `--healthcheck` flag cho Docker `HEALTHCHECK`)
- Modify: `docker-compose.yml` (thêm `healthcheck:` cho `ticket-api`, `ticket-client`, `audit-worker`)
- Modify: `src/Ticket.Client/Services/TicketApiClient.cs` (thêm `GetSystemOverviewAsync`, `GetDlqMessagesAsync`, `ReplayDlqAsync`, `GetAuditLogsAsync`)
- Create: `src/Ticket.Client/Pages/System/Index.cshtml` & `Index.cshtml.cs` (trang **Giám sát hệ thống** trên navbar: thẻ Health, Outbox tồn đọng, thống kê Audit, bảng Audit Logs gần nhất, bảng DLQ kèm nút **Đẩy xử lý lại (Replay)**)
- Modify: `src/Ticket.Client/Pages/Shared/_Layout.cshtml` (thêm tab `Giám sát` dẫn tới `/System`)
- Test: `tests/Ticket.Api.Tests/TicketApiTests.cs` (test `/system/overview`, `/system/audit-logs`, `/health` trả 503 khi RabbitMQ/DB lỗi giả lập)

- [ ] **Step 1: Viết test cho `SystemEndpoints` (`/system/overview`, `/system/audit-logs`)**
- [ ] **Step 2: Chạy test mới để xác nhận FAIL**
- [ ] **Step 3: Cài đặt Serilog structured logging, `DlqAdminService`, `SystemEndpoints`, nâng cấp `GET /health`, `--healthcheck` CLI probe cho Docker, trang `/System`, và cập nhật `docker-compose.yml`**
- [ ] **Step 4: Chạy `dotnet test` để xác nhận PASS**

---

### Task 5: Distributed Stress & Fault-Tolerance Test Suite

**Files:**
- Create: `tests/Booking.Worker.Tests/StressConcurrencyTests.cs` (test 100 task song song tranh mua vé cuối cùng — chỉ đúng `AvailableTickets` đơn `Confirmed`, phần còn lại `Rejected`, tồn kho luôn `>= 0`)
- Create: `tests/verify-distributed-resilience.ps1` (script tự động chạy trực tiếp trên Docker Compose thật):
  1. Tạo burst **100 request đồng thời** qua HTTP `POST /bookings` vào API thật (tạo/dùng 100 user hoặc 100 correlation ID qua event test hoặc kiểm tra trên SQL Server) -> xác nhận không âm kho, tổng `Confirmed` <= `AvailableTickets`, sau đó dọn/hủy dữ liệu test.
  2. **Test tắt `booking-worker`**: `docker compose stop booking-worker` -> gửi 3 đơn `POST /bookings` -> kiểm tra `booking.requests` queue có messages -> `docker compose start booking-worker` -> chờ cả 3 đơn chuyển `Confirmed`/`Rejected` -> xác nhận 0 đơn mất.
  3. **Test tắt `ticketing-rabbitmq`**: `docker compose stop rabbitmq` -> gửi đơn `POST /bookings` (`202 Accepted`, có bản ghi trong `OutboxMessages` với `PublishedAt = NULL`) -> `docker compose start rabbitmq` -> chờ Outbox đẩy bù và Worker xử lý xong.
  4. **Test scale `booking-worker=3`**: `docker compose up -d --scale booking-worker=3` -> gửi loạt đơn -> thu thập log cả 3 worker containers chứng minh chia tải `prefetch=1`.

- [ ] **Step 1: Viết `StressConcurrencyTests.cs` (100 concurrent bookings) và chạy `dotnet test`**
- [ ] **Step 2: Viết `tests/verify-distributed-resilience.ps1` và chạy toàn bộ kịch bản trên Docker Compose thật**
- [ ] **Step 3: Xác nhận tất cả kịch bản đều PASS và khôi phục trạng thái sạch về 1 worker sau test**

---

### Task 6: Direct End-to-End `/browser-skill` (`bsk`) Click-Every-Button Verification & Docs Update

**Files:**
- Modify: `docs/architecture-and-report.md` (cập nhật sơ đồ kiến trúc có `ticket-client`, `audit-worker`, SignalR, Delayed Retry, EF Migrations, kết quả stress test)
- Modify: `README.md` (cập nhật thêm `audit-worker`, SignalR, trang `/System`, lệnh chạy `verify-distributed-resilience.ps1`)
- Run live via `bsk` (`BSK_AUTO_START=0`) against `http://localhost:5226`:
  - Mở `http://localhost:5226/` bằng `bsk open`
  - Nhấn từng tab navbar (`Khám phá sự kiện`, `Vé của tôi`, `Tra cứu đơn`, `Giám sát`, `Quy định sử dụng`)
  - Trên `/`: thử ô tìm kiếm + `Tìm kiếm` + `Đặt lại`, bấm từng chip danh mục (`Tất cả`, `Âm nhạc`, `Concert`, `Hội thảo công nghệ`, `Triển lãm`, `Workshop`), đổi `Tài khoản đang đặt vé`, bấm `Xem thông tin` trên sự kiện hết vé, bấm `Đặt vé ngay` trên sự kiện còn vé
  - Trên `/Events/Details/{id}`: bấm `−` / `+` stepper kiểm tra `Tạm tính` nhảy đúng, bấm `Gửi yêu cầu đặt vé`, kiểm tra `/Bookings/Status` tự chuyển `Đã xác nhận` realtime qua SignalR (không cần F5), bấm `Chép mã`
  - Mở 2 tab cùng lúc để xác nhận tab đang mở trang sự kiện tự cập nhật số vé còn lại ngay khi tab kia đặt/hủy vé
  - Trên `/Bookings/MyBookings`: thử từng chip lọc trạng thái, bấm `Chép` trace ID, bấm `Theo dõi`, bấm `Hủy vé` -> bấm `Quay lại` rồi bấm lại `Hủy vé` -> `Xác nhận hủy vé` trong modal, kiểm tra số vé hoàn lại
  - Trên `/System`: kiểm tra các thẻ Health xanh, kiểm tra `AuditLogs` hiển thị bản ghi vừa đặt/hủy, kiểm tra bảng DLQ (nếu có message như đơn cũ `d092bbaf-...` thì bấm `Replay` và xác nhận xử lý xong!), kiểm tra `bsk console` & `bsk network` không có lỗi JS/5xx; kiểm tra responsive mobile bằng `emulate --device iphone-14`
  - Bất kỳ lỗi nào phát hiện khi bấm thật -> sửa ngay, viết test khóa cứng lỗi đó, rebuild Docker và bấm lại bằng `bsk` xác nhận sạch 100%.

---

## Execution Handoff

Plan complete and saved to `docs/superpowers/plans/2026-12-26-nhom1-distributed-extensions.md`. Please review the plan. Which execution approach would you prefer?

- **Subagent-driven** - A fresh subagent implements each task and a fresh reviewer checks it before the next one starts, then a whole-branch review at the end. Most thorough; costs a fresh context per task and per review.
- **Native** - I implement every task myself in this session, the way this harness runs work, then one fresh reviewer on the most capable model checks the whole branch. Cheapest and fastest; no independent review until the end. Runs well with a mid-tier session model, since the plan carries the design.

For this plan I recommend **Native**, because all 6 tasks share tightly coupled contracts in `Ticket.Shared` (`RabbitMqTopology`, `OutboxMessage`, `BookingOutcomeEvent`) and end directly with live Docker + `bsk` end-to-end verification in this environment. Does the plan capture what you want, and which approach should we use?
