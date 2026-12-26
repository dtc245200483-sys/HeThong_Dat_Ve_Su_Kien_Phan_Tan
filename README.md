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

- `src/Ticket.Shared`: Entities (`Event` có `ImageUrl`, `IsOpen`; `User`, `Booking`, `OutboxMessage`, `ProcessedMessage`, `AuditLog`), DTOs (`EventSummaryDto`, `EventDetailDto`, `PagedEventsDto`, `UpsertEventRequest`, `AdminDashboardDto`), `EventImageCatalog`, `TicketingDbContext`, EF Core Migrations (`InitialCreate`, `AddAuditLogsAndOutboxStatus`, `AddEventRichFields`), và `RabbitMqTopology` (`ticketing.exchange`, `ticketing.retry`, `ticketing.dlx`, `ticketing.events`).
- `src/Ticket.Api`: ASP.NET Core Minimal API (`GET /events`, `GET /events/paged`, `GET /events/{id}`, `POST /bookings`, `GET /bookings/{id}`, `GET /users/{userId}/bookings`, `POST /bookings/{id}/cancel`), `/admin/*` (dashboard KPI SQL aggregation, Event CRUD kèm retry `DbUpdateConcurrencyException`, atomic toggle `IsOpen` + SignalR `EventSaleStatusUpdated`, tra cứu & xuất CSV UTF-8 BOM), `/system/*` (overview, DLQ peek/replay, audit logs), SignalR Hub `/hubs/tickets`, `RealtimeNotificationWorker`, `OutboxPublisherWorker` (`UPDLOCK, READPAST`), và `GET /health`.
- `src/Booking.Worker`: Background Worker tiêu thụ `booking.requests` (`prefetchCount=1`, Manual ACK), trừ vé nguyên tử (`IsOpen && AvailableTickets >= Quantity`) trong ExecutionStrategy Transaction, đẩy Delayed Retry qua `booking.requests.retry` (TTL+DLX) và Dead-Letter Queue (`booking.requests.dlq`), ghi `BookingOutcomeEvent` outbox.
- `src/Audit.Worker`: Service thứ 2 lắng nghe `audit.booking.events` (Fanout subscriber), ghi nhật ký kiểm toán vào `AuditLogs` với chống trùng idempotent qua `ProcessedMessages`.
- `src/Ticket.Client`: Web App Razor Pages + SignalR JS client cục bộ (`wwwroot/lib/signalr/signalr.min.js`) và bộ ảnh chụp `16:9` cục bộ (`wwwroot/images/events/*.jpg`), giao diện khám phá **20 sự kiện mẫu** (lọc theo từ khóa/danh mục/khu vực/mức giá/khoảng ngày/chỉ còn vé & đang mở bán, sắp xếp, phân trang 6/trang), trang Chi tiết, Vé của tôi, Tra cứu đơn, Giám sát (`/System`) và Quản trị (`/Admin`, mở phục vụ demo trước Nhóm 3 Identity).
- `tests/`: Bộ kiểm thử đơn vị + stress concurrency (`Ticket.Api.Tests`, `Booking.Worker.Tests`, `Audit.Worker.Tests`) và script kiểm thử phân tán trực tiếp trên Docker (`tests/verify-distributed-resilience.ps1`).
- `run/`: `Chay-Web.bat` và `Dung-Web.bat` để bật/tắt nhanh toàn bộ cụm Docker trên Windows.

## Cấu hình và chạy bằng Docker Compose

1. Tạo file `.env` từ file mẫu:
   ```powershell
   Copy-Item .env.example .env
   ```
   *(Cập nhật mật khẩu `MSSQL_SA_PASSWORD` và `RABBITMQ_PASS` nếu cần; mật khẩu SA SQL Server yêu cầu tối thiểu 8 ký tự gồm chữ hoa, chữ thường, số và ký tự đặc biệt).*

2. Khởi chạy toàn bộ 6 container (`sqlserver`, `rabbitmq`, `ticket-api`, `booking-worker`, `audit-worker`, `ticket-client`):
   ```powershell
   docker compose up --build -d
   ```
   *(Có thể scale nhiều worker để kiểm tra Competing Consumers: `docker compose up -d --scale booking-worker=3`)*

3. Kiểm tra các cổng và tình trạng dịch vụ:
   - **Web Giao diện (`Ticket.Client`)**: `http://localhost:5226`
   - **Quản trị hệ thống (`/Admin`)**: `http://localhost:5226/Admin` *(chế độ mở phục vụ demo trước khi tích hợp Identity ở Nhóm 3)*
   - **Giám sát hệ thống & DLQ Replay**: `http://localhost:5226/System`
   - **Swagger API**: `http://localhost:5000/swagger`
   - **API Health Check**: `http://localhost:5000/health`
   - **RabbitMQ Management UI**: `http://localhost:15672`
   - **SQL Server (SSMS)**: `localhost,1433`
   - **Trạng thái container**: `docker compose ps`

4. Chạy bộ kiểm thử tự động & kiểm thử phân tán trên Docker:
   ```powershell
   dotnet test HeThongDatVeSuKienPhanTan.slnx
   powershell -NoProfile -ExecutionPolicy Bypass -File tests/verify-distributed-resilience.ps1
   ```
