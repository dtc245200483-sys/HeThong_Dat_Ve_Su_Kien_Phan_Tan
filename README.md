# Hệ Thống Đặt Vé Sự Kiện Phân Tán (Đề tài 03)

Hệ thống đặt vé sự kiện bất đồng bộ sử dụng **.NET 10**, **ASP.NET Core Minimal API**, **SignalR**, **RabbitMQ**, **SQL Server 2022**, **Serilog** và **Docker Compose**.

## Kiến trúc hệ thống (6 Containers)

```text
Ticket.Client (Razor Pages + SignalR JS)
       |  HTTP / WebSocket (/hubs/tickets)
       v
Ticket.Api (Minimal API + OutboxPublisher + SignalR Hub + System Monitor)
       |                         |
       v                         v
SQL Server 2022 <----------> RabbitMQ
   ^       ^                  |      \
   |       |                  v       \ (Fanout: ticketing.events)
   |       +-------- Booking.Worker    v
   +------------------------------- Audit.Worker
```

## Cấu trúc thư mục

- `src/Ticket.Shared`: Entities (`Event` có `ImageUrl`, `IsOpen`, `MaxTicketsPerUser`; `User : IdentityUser<Guid>`, `Booking`, `OutboxMessage`, `ProcessedMessage`, `AuditLog`), DTOs (`EventSummaryDto`, `EventDetailDto`, `PagedEventsDto`, `UpsertEventRequest`, `AdminDashboardDto`, `AuthDtos`, `AdminUserDto`), `UserRoles` (`Admin`, `Customer`), `EventImageCatalog`, `TicketingDbContext : IdentityDbContext`, EF Core Migrations (`InitialCreate`, `AddAuditLogsAndOutboxStatus`, `AddEventRichFields`, `AddIdentityAndEventQuota`), và `RabbitMqTopology` (`ticketing.exchange`, `ticketing.retry`, `ticketing.dlx`, `ticketing.events`).
- `src/Ticket.Api`: ASP.NET Core Minimal API với **ASP.NET Core Identity + JWT Bearer** (`/auth/register`, `/auth/login`, `/auth/forgot-password`, `/auth/reset-password`, `/auth/me`, `/auth/change-password`), xác thực quyền trên API (`Customer` / `Admin`), chống giả danh `UserId` và thu hồi JWT tức thời qua `SecurityStamp`/`LockoutEnd`, tra cứu sự kiện & hạn mức (`/events`, `/events/paged`, `/events/my-quotas`, `/events/{id}/my-quota`), đặt/hủy vé kèm giới hạn tối đa **4 vé/tài khoản/sự kiện** (`POST /bookings`, `GET /bookings/mine`, `GET /bookings/{id}`, `POST /bookings/{id}/cancel`), `/admin/*` (`AdminOnly`: dashboard, CRUD sự kiện, `PATCH /admin/events/{id}/purchase-limit`, quản lý khóa/mở và đổi vai trò người dùng `/admin/users/*`, xuất CSV UTF-8 BOM), `/system/*` (`AdminOnly`: overview, DLQ peek/replay, audit logs), SignalR Hub `/hubs/tickets` (`BookingStatusUpdated` chỉ gửi riêng user chủ đơn & Admin), `RealtimeNotificationWorker`, `OutboxPublisherWorker` (`UPDLOCK, READPAST`), và `GET /health`.
- `src/Booking.Worker`: Background Worker tiêu thụ `booking.requests` (`prefetchCount=1`, Manual ACK), kiểm tra 2 lớp `IsOpen && MaxTicketsPerUser > 0 && AvailableTickets >= Quantity` và kiểm soát trần `SUM(Confirmed) <= MaxTicketsPerUser` trong Transaction SQL Server (hoàn trả nếu Admin hạ hạn mức đồng thời), đẩy Delayed Retry (`booking.requests.retry`) và Dead-Letter Queue (`booking.requests.dlq`), ghi `BookingOutcomeEvent` outbox.
- `src/Audit.Worker`: Service thứ 2 lắng nghe `audit.booking.events` (Fanout subscriber), ghi nhật ký kiểm toán vào `AuditLogs` với chống trùng idempotent qua `ProcessedMessages`.
- `src/Ticket.Client`: Web App Razor Pages + Cookie Authentication (`EventTicket.Auth`, `BearerTokenHandler`) + SignalR JS client cục bộ (`wwwroot/lib/signalr/signalr.min.js`), trang lỗi `404`/status code thân thiện và bộ 27 poster thật từ Ticketbox & TicketGo (`wwwroot/images/events/tb-*.jpg`, `tg-*.jpg`), giao diện khám phá **27 sự kiện mẫu** (carousel 5 sự kiện nổi bật, vé tiêu biểu theo từng danh mục, lọc đa tiêu chí, phân trang 6/trang), các trang tài khoản (`/Account/Login`, `/Account/Register`, `/Account/ForgotPassword`, `/Account/ResetPassword`, `/Account/Profile`, `/Account/Logout` POST, `/Account/AccessDenied`), Chi tiết, Vé của tôi, Tra cứu đơn, Giám sát (`/System`, `Admin`), và Quản trị (`/Admin`, `Admin`, gồm chỉnh hạn mức theo sự kiện & quản lý khóa/vai trò người dùng). *(CSDL seed sẵn 14 tài khoản: 1 Admin `admin@eventticket.local` và 13 tài khoản khách hàng `@ictu.edu.vn`)*.
- `tests/`: Bộ kiểm thử đơn vị + stress concurrency (`Ticket.Api.Tests`, `Booking.Worker.Tests`, `Audit.Worker.Tests`) và script kiểm thử phân tán trực tiếp trên Docker (`tests/verify-distributed-resilience.ps1`).
- `run/`: `Chay-Web.bat` và `Dung-Web.bat` để bật/tắt nhanh toàn bộ cụm Docker trên Windows.

## Cấu hình và chạy bằng Docker Compose

1. Tạo file `.env` từ file mẫu:
   ```powershell
   Copy-Item .env.example .env
   ```
   *(Cập nhật mật khẩu `MSSQL_SA_PASSWORD`, `RABBITMQ_PASS`, khóa ký `JWT_SIGNING_KEY` tối thiểu 32 ký tự và mật khẩu seed `SEED_DEMO_PASSWORD`, `SEED_ADMIN_PASSWORD` nếu cần).*

2. Khởi chạy toàn bộ 6 container (`sqlserver`, `rabbitmq`, `ticket-api`, `booking-worker`, `audit-worker`, `ticket-client`):
   ```powershell
   docker compose up --build -d
   ```
   *(Có thể scale nhiều worker để kiểm tra Competing Consumers: `docker compose up -d --scale booking-worker=3`)*

3. Kiểm tra các cổng và tình trạng dịch vụ:
   - **Web Giao diện (`Ticket.Client`)**: `http://localhost:5226` (Đăng nhập `/Account/Login` hoặc Đăng ký `/Account/Register`; mặc định mỗi tài khoản đặt tối đa 4 vé/sự kiện)
   - **Quản trị hệ thống (`/Admin`)**: `http://localhost:5226/Admin` *(yêu cầu tài khoản vai trò `Admin`: `admin@eventticket.local`)*
   - **Giám sát hệ thống & DLQ Replay**: `http://localhost:5226/System` *(yêu cầu vai trò `Admin`)*
   - **Swagger API**: `http://localhost:5000/swagger` *(lưu ý các API nghiệp vụ `/bookings`, `/bookings/{id}`, `/users/{userId}/bookings` yêu cầu Bearer JWT — gọi `POST /auth/login` lấy `accessToken` trước khi test trực tiếp)*
   - **API Health Check**: `http://localhost:5000/health`
   - **RabbitMQ Management UI**: `http://localhost:15672`
   - **SQL Server (SSMS)**: `localhost,1433`
   - **Trạng thái container**: `docker compose ps`

4. Chạy bộ kiểm thử tự động & kiểm thử phân tán trên Docker:
   ```powershell
   dotnet test HeThongDatVeSuKienPhanTan.slnx
   powershell -NoProfile -ExecutionPolicy Bypass -File tests/verify-distributed-resilience.ps1
   ```
