# Tài liệu Kiến trúc & Báo cáo Hệ thống Đặt Vé Sự Kiện Phân Tán (Đề tài 03)

## 1. Tổng quan bài toán & Kiến trúc hệ thống

Hệ thống cho phép người dùng tra cứu danh sách sự kiện, xem số vé còn lại theo thời gian thực, gửi yêu cầu đặt vé và theo dõi trạng thái xử lý bất đồng bộ. Việc tách phần tiếp nhận HTTP (`Ticket.Api`) khỏi phần xử lý tồn kho (`Booking.Worker`) và dịch vụ kiểm toán (`Audit.Worker`) thông qua **RabbitMQ** giúp hệ thống:
- Không nghẽn luồng HTTP khi có tải đột biến (API trả ngay `202 Accepted` ở trạng thái `Pending`).
- Chịu lỗi theo thời gian: Worker tắt tạm thời không làm mất yêu cầu (hàng đợi bền vững giữ lại); RabbitMQ tắt tạm thời không làm mất đơn (`OutboxMessages` giữ lại kèm khóa `UPDLOCK, READPAST` cho đa instance API).
- Mở rộng độc lập: Có thể tăng số lượng `Booking.Worker` (`--scale booking-worker=3`) theo mô hình *Competing Consumers* mà không cần sửa `Ticket.Api`.
- Phát tán sự kiện bất đồng bộ (*Pub/Sub*): Sau khi đơn chuyển `Confirmed`, `Rejected` hoặc `Cancelled`, `BookingOutcomeEvent` đi qua Fanout Exchange `ticketing.events` tới đồng thời `Audit.Worker` (ghi bảng `AuditLogs`) và `RealtimeNotificationWorker` (đẩy tồn kho công khai tới mọi trình duyệt và chuyển kết quả đơn `BookingStatusUpdated` riêng tới chủ đơn & nhóm `Admins`).
- Bảo mật & Giới hạn vé theo sự kiện: `Ticket.Api` sử dụng **ASP.NET Core Identity + JWT Bearer** (`Customer` / `Admin`), chặn đặt thay người khác, kiểm tra quyền sở hữu đơn/tài khoản, giới hạn mặc định **4 vé/tài khoản/sự kiện** (`MaxTicketsPerUser`, Admin chỉnh được `0..50` cho từng sự kiện) và bảo vệ 2 lớp tại API lẫn `Booking.Worker`.

### Sơ đồ kiến trúc tổng thể

```mermaid
flowchart LR
    Client["Ticket.Client (Razor Pages + SignalR JS)"] -->|"HTTP/REST + CorrelationId"| Api["Ticket.Api (Minimal API + SignalR Hub)"]
    Client -.->|"WebSocket/SignalR /hubs/tickets"| Api
    Api -->|"Lưu Pending + OutboxMessage (Transaction)"| Db[("SQL Server 2022 (EF Core Migrations)")]
    Api -->|"OutboxPublisherWorker (UPDLOCK, READPAST)"| Exchange["RabbitMQ: ticketing.exchange"]
    Exchange -->|"booking.requested"| Queue["Queue: booking.requests (durable)"]
    Queue -->|"BasicConsume + Manual ACK (prefetch=1)"| Worker["Booking.Worker"]
    Worker -->|"Lỗi tạm thời: Publish TTL Expiration"| RetryQ["ticketing.retry -> booking.requests.retry"]
    RetryQ -.->|"Hết TTL (DLX về exchange chính)"| Exchange
    Queue -.->|"Vượt MaxRetries / JSON lỗi"| Dlx["ticketing.dlx -> booking.requests.dlq"]
    Worker -->|"Atomic UPDATE + ProcessedMessages + BookingOutcomeEvent Outbox"| Db
    Api -->|"OutboxPublisherWorker (Fanout)"| EventsEx["ticketing.events (Fanout)"]
    EventsEx -->|"Audit subscriber"| AuditQ["audit.booking.events"]
    EventsEx -->|"SignalR subscriber (TTL 60s)"| RealtimeQ["realtime.booking.events"]
    AuditQ -->|"Idempotent Consumer"| AuditWorker["Audit.Worker"]
    AuditWorker -->|"INSERT AuditLogs + ProcessedMessages"| Db
    RealtimeQ -->|"Broadcast InventoryUpdated, BookingStatusUpdated & EventSaleStatusUpdated"| Api
```

---

## 2. Thiết kế cơ sở dữ liệu (ERD)

Cơ sở dữ liệu sử dụng **SQL Server 2022** quản lý bằng **EF Core Migrations** (`InitialCreate`, `AddAuditLogsAndOutboxStatus`, `AddEventRichFields`, `AddIdentityAndEventQuota`), gồm 6 bảng nghiệp vụ trong `TicketingDbContext` kết hợp hệ bảng chuẩn của ASP.NET Core Identity (`AspNetRoles`, `AspNetUserRoles`, `AspNetRoleClaims`, `AspNetUserClaims`, `AspNetUserLogins`, `AspNetUserTokens`):

```mermaid
erDiagram
    Events ||--o{ Bookings : "has"
    Users ||--o{ Bookings : "places"

    Events {
        uniqueidentifier Id PK
        nvarchar Title
        nvarchar Venue
        datetimeoffset EventDate
        nvarchar Category
        nvarchar Description
        int TotalTickets
        int AvailableTickets
        decimal Price
        nvarchar ImageUrl
        bit IsOpen
        int MaxTicketsPerUser
        rowversion RowVersion
        datetimeoffset CreatedAt
    }

    Users {
        uniqueidentifier Id PK
        nvarchar FullName
        nvarchar UserName
        nvarchar Email UK
        nvarchar PasswordHash
        nvarchar SecurityStamp
        datetimeoffset LockoutEnd
        nvarchar PhoneNumber
        datetimeoffset CreatedAt
    }

    Bookings {
        uniqueidentifier Id PK
        uniqueidentifier EventId FK
        uniqueidentifier UserId FK
        int Quantity
        nvarchar Status
        nvarchar RejectionReason
        nvarchar CorrelationId
        datetimeoffset RequestedAt
        datetimeoffset ProcessedAt
        datetimeoffset CancelledAt
    }

    OutboxMessages {
        uniqueidentifier Id PK
        nvarchar EventType
        nvarchar Payload
        nvarchar CorrelationId
        datetimeoffset CreatedAt
        datetimeoffset PublishedAt
        int RetryCount
        bit IsFailed
        nvarchar LastError
    }

    ProcessedMessages {
        uniqueidentifier MessageId PK
        nvarchar ConsumerName
        datetimeoffset ProcessedAt
    }

    AuditLogs {
        uniqueidentifier Id PK
        nvarchar Action
        uniqueidentifier BookingId
        uniqueidentifier EventId
        uniqueidentifier UserId
        int Quantity
        nvarchar Detail
        nvarchar CorrelationId
        datetimeoffset OccurredAt
    }
```

### Điểm thiết kế quan trọng trên SQL Server
- **Filtered Unique Index trên `Bookings`**: Tạo chỉ mục duy nhất trên `(UserId, EventId)` với điều kiện `[Status] = 'Pending'`. Chặn đặt trùng 2 lần liên tiếp cùng lúc (`409 Conflict`), nhưng vẫn cho phép đặt thêm đơn mới sau khi đơn trước đã xử lý xong.
- **Execution Strategy cho Transaction**: Mọi giao dịch tường minh (`BeginTransactionAsync`) trong `BookingProcessor`, `BookingEndpoints.CancelBooking` và `OutboxPublisherWorker` đều được bọc qua `CreateExecutionStrategy().ExecuteAsync(...)` để tương thích hoàn toàn với `EnableRetryOnFailure`.

---

## 3. Sơ đồ tuần tự luồng đặt vé & cập nhật thời gian thực

```mermaid
sequenceDiagram
    actor User as Người dùng / Browser
    participant Api as Ticket.Api & SignalR Hub
    participant Db as SQL Server
    participant Outbox as OutboxPublisherWorker
    participant Rmq as RabbitMQ
    participant Worker as Booking.Worker
    participant Audit as Audit.Worker

    User->>Api: POST /bookings (JWT Bearer, EventId, Quantity)
    Api->>Db: Transaction: Check Quota + INSERT Bookings(Pending) + OutboxMessages
    Db-->>Api: Commit OK
    Api-->>User: 202 Accepted (BookingId, Status=Pending, X-Correlation-Id)

    loop Outbox Pump (UPDLOCK, READPAST)
        Outbox->>Db: SELECT TOP(20) WITH (UPDLOCK, READPAST)
        Outbox->>Rmq: BasicPublishAsync -> ticketing.exchange / ticketing.events
        Rmq-->>Outbox: Broker ACK (Confirm)
        Outbox->>Db: SET PublishedAt = NOW
    end

    Rmq-->>Worker: Deliver BookingRequestedEvent (prefetch=1)
    Worker->>Db: Check ProcessedMessages + Atomic UPDATE AvailableTickets >= Quantity
    Worker->>Db: Update Booking + Insert Outbox(BookingOutcomeEvent) + ProcessedMessages -> Commit
    Worker-->>Rmq: BasicAckAsync

    Outbox->>Rmq: Publish BookingOutcomeEvent -> ticketing.events (Fanout)
    par Hai subscriber độc lập
        Rmq-->>Audit: Deliver audit.booking.events -> Ghi AuditLogs (Idempotent)
    and
        Rmq-->>Api: Deliver realtime.booking.events -> Push InventoryUpdated & BookingStatusUpdated
        Api-->>User: SignalR cập nhật UI trực tiếp không cần F5
    end
```

---

## 4. Vòng đời trạng thái đặt vé (State Diagram)

```mermaid
stateDiagram-v2
    [*] --> Pending : POST /bookings (API tạo đơn)
    Pending --> Confirmed : Worker trừ vé thành công (AvailableTickets >= Quantity)
    Pending --> Rejected : Không đủ vé còn lại
    Confirmed --> Cancelled : POST /bookings/{id}/cancel (hoàn trả AvailableTickets nguyên tử)
    Rejected --> [*]
    Cancelled --> [*]
```

---

## 5. Các cơ chế chịu lỗi & Đảm bảo tính nhất quán (Phục vụ vấn đáp)

| Thành phần / Tình huống lỗi | Cơ chế xử lý trong hệ thống | Kết quả đạt được |
| :--- | :--- | :--- |
| **API lưu DB xong thì RabbitMQ tắt** | **Outbox Pattern + `UPDLOCK, READPAST` + `IsFailed`** | Đơn vẫn lưu `Pending` và trả `202 Accepted`. Một message lỗi vượt ngưỡng (`IsFailed = 1` sau 10 lần) không chặn các message sau trong batch; tự đẩy bù khi RabbitMQ bật lại. |
| **Worker gặp lỗi tạm thời khi xử lý** | **Delayed Retry Queue (`booking.requests.retry` TTL+DLX)** + kênh publish riêng | Không block consumer bằng `Task.Delay`; message chờ theo `RetryDelayMs * nextRetryCount` trên RabbitMQ rồi tự quay lại `booking.requests` với `x-retry-count`. |
| **Worker commit DB xong nhưng sập trước ACK** | **Idempotent Consumer** (`ProcessedMessages` cho cả `Booking.Worker` và `Audit.Worker`) | Message giao lại lần 2 bị bỏ qua an toàn, không bao giờ trừ vé hoặc ghi trùng `AuditLogs`. |
| **Nhiều người đặt / hủy cùng lúc** | **Cập nhật nguyên tử** `ExecuteUpdateAsync` (`AvailableTickets >= Quantity` / `Status == Confirmed`) | SQL Server khóa dòng khi cập nhật: 100 request tranh 10 vé -> đúng 10 `Confirmed`, 90 `Rejected`, tồn kho luôn `>= 0`. |
| **Message hỏng vượt số lần thử lại** | **Dead-Letter Queue** (`booking.requests.dlq`, `audit.booking.events.dlq`) + **Trang Giám sát `/System`** | Có thể xem trước danh sách message trong DLQ (`Peek`) và nhấn **Replay** để reset `x-retry-count = 0` đưa vào xử lý bù. |
| **Truy vết & Giám sát tập trung** | **Serilog + `CorrelationId` scope + `/health` (DB + RabbitMQ)** | Log có cấu trúc xuyên suốt 4 service .NET; Docker `HEALTHCHECK` kiểm tra sức khỏe tự động cho toàn bộ 6 container. |

---

## 6. Kịch bản & Bằng chứng kiểm thử

### A. Kiểm thử tự động (`dotnet test` — 50 tests)
- `Ticket.Api.Tests` (**31 tests**): `EventImageCatalog`, `GET /events` & `GET /events/paged`, `GET /events/{id}`, `/auth/*` (đăng ký, đăng nhập, quên/đặt lại mật khẩu, hồ sơ, đổi mật khẩu, thu hồi JWT qua `SecurityStamp`), RBAC (`Customer` gọi `/admin/*`, `/users` hoặc `/system/*` bị trả `403`, xem/hủy đơn người khác bị trả `403`, nặc danh `401`), giới hạn **4 vé/tài khoản/sự kiện** và Admin chỉnh `MaxTicketsPerUser` (`6` và `0` khóa mua), Admin khóa/mở và đổi vai trò + tự bảo vệ tài khoản Admin hiện tại (`400`), `POST /bookings` & `POST /bookings/{id}/cancel` (gồm concurrency race), `/admin/dashboard`, `/admin/events`, `PATCH /admin/events/{id}/toggle-open`, `PATCH /admin/events/{id}/purchase-limit`, `/admin/bookings/export` (CSV UTF-8 BOM), SignalR `/hubs/tickets/negotiate`, `/system/*`, `/health`, và `OutboxPublisherWorker`.
- `Booking.Worker.Tests` (**14 tests**): `BookingProcessor` (đủ vé, hết vé, từ chối khi `IsOpen = false`, từ chối vượt `MaxTicketsPerUser` và `MaxTicketsPerUser = 0`, trùng `MessageId`, race 2 luồng, **stress test 100 request đồng thời tranh 5 vé**, tạo `BookingOutcomeEvent` outbox), `DeliveryRetryHelper`, `WorkerHealthCheck`.
- `Audit.Worker.Tests` (**5 tests**): Ghi `AuditLogs` cho `Confirmed` / `Rejected` / `Cancelled`, idempotency chống trùng `MessageId`, và `AuditRetryHelper` Delayed Retry TTL+DLX (`audit.booking.events.retry`).

### B. Kiểm thử phân tán trực tiếp trên Docker (`tests/verify-distributed-resilience.ps1`)
- Đăng nhập Admin JWT (`POST /auth/login`) xác minh `/admin/dashboard` & `/system/overview` và đăng ký **100 tài khoản khách hàng JWT thật** qua `POST /auth/register`:
1. **100 request HTTP đồng thời tranh 10 vé**: `Confirmed = 10`, `Rejected = 90`, `AvailableTickets = 0`, `AuditLogs = 100`.
2. **Tắt `booking-worker` -> gửi 3 đơn -> bật lại**: 3 message nằm an toàn trong queue `booking.requests`; khi worker bật lại cả 3 đơn chuyển `Confirmed` (`AvailableTickets: 10 -> 4`), không mất đơn.
3. **Tắt `rabbitmq` -> gửi đơn qua API -> bật lại**: API vẫn trả `202 Accepted`, `OutboxMessages` lưu tạm với `PublishedAt = NULL`; khi RabbitMQ bật lại Outbox đẩy bù và đơn chuyển `Confirmed`.
4. **Scale `booking-worker=3`**: Cả 3 worker containers ở trạng thái `healthy` và log ghi nhận chia tải message giữa 3 worker instances (`prefetch = 1`).

### C. Kiểm thử UI End-to-End trực tiếp trên Edge (`bsk` / BrowserSkill)
- **Trang chủ (`/`) & Chi tiết (`/Events/Details/{id}`)**: Toàn bộ 27 poster thật từ Ticketbox & TicketGo (`tb-*.jpg`, `tg-*.jpg`) tải hoàn tất, bỏ dropdown chọn user, carousel 5 sự kiện nổi bật, vé tiêu biểu theo danh mục, lọc đa tiêu chí, phân trang 1–5, hiển thị nút `Đăng nhập để đặt vé` khi nặc danh, đặt cộng dồn đạt trần `4/4` vé (`Tự khóa nút đặt`) và khôi phục suất sau khi hủy vé; kiểm tra responsive `390×844` (`scrollWidth === innerWidth === 390`).
- **Tài khoản & Phân quyền (`/Account/*`, `/Bookings/*`)**: Đăng ký mới, hồ sơ cá nhân (`/Account/Profile`), quên & đặt lại mật khẩu (`/Account/ForgotPassword` -> `/Account/ResetPassword`), đăng xuất `POST`, và kiểm tra `Customer` truy cập `/Admin` bị chặn chuyển về `/Account/AccessDenied`.
- **Trang Quản trị (`/Admin`) & Giám sát (`/System`)**: KPI doanh thu/lấp đầy, biểu đồ trạng thái & Top 5 sự kiện, thêm/sửa sự kiện + 27 mẫu poster Ticketbox & TicketGo, chỉnh hạn mức `Tối đa / khách` (`0` khóa mua và khôi phục `4`), khóa/mở tài khoản & đổi vai trò người dùng, xuất CSV UTF-8 BOM, xem DLQ & AuditLogs.
- **Kiểm thử nhập sai & chống phá trực tiếp trên Edge (`bsk`)**: Kiểm tra tìm kiếm XSS/SQLi (`<script>alert('xss')</script> ' OR 1=1 --`), query tham số sai, đường dẫn `not-a-guid` trả trang lỗi `404` tiếng Việt, mã đơn UUID sai ở `/Bookings/Status?id=not-a-guid-chaos` hiển thị cảnh báo đúng ngữ cảnh, số lượng âm/0/vượt hạn mức (`-5`, `0`, `9`), mật khẩu sai/trùng, `ReturnUrl=https://evil.com`, giá âm/0 vé/`javascript:alert(1)` trong modal Admin — không có crash HTTP 500 hay lỗi console JS.
- **Đồng bộ SignalR 2 tab**: Từ Tab `/Admin` nhấn **Đóng bán** -> Tab `/Events/Details/{id}` tự khóa form đặt vé ngay lập tức (`Tạm đóng bán`); nhấn **Mở bán** -> Tab chi tiết tự mở lại và đặt vé thành công; sau đó xác nhận hủy vé qua modal `#etConfirmModal`.
