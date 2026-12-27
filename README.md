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

- `src/Ticket.Shared`: Entities (`Event`, `User : IdentityUser<Guid>` có `WalletBalance = 0m`, `Booking`, `WalletTopUp`, `WalletTransaction`, `TicketPass`, `OutboxMessage`, `ProcessedMessage`, `AuditLog`), DTOs (`EventDtos`, `BookingDtos`, `WalletDtos`, `AuthDtos`, `UserDtos`, `SystemDtos`), `UserRoles` (`Admin`, `Customer`), `QrCodeHelper`, `TicketingDbContext : IdentityDbContext` kèm các check constraint & unique index ví, EF Core Migrations (mới nhất: `AddDemoWalletAndMigrateLegacyHolds`), và `RabbitMqTopology`.
- `src/Ticket.Api`: ASP.NET Core Minimal API với **Identity + JWT Bearer** (`/auth/*`), nạp tiền & số dư (`/wallet`, `/wallet/top-ups`, `/wallet/top-ups/{id}/cancel`, `/wallet/top-ups/{id}/simulate` chỉ bật khi `Payment:AllowMockPayment=true`, `/admin/wallets`, `/admin/wallet-transactions`), tra cứu sự kiện & hạn mức (`/events/*`), đặt/hủy vé & xóa thông báo (`/bookings/*` — hoàn đúng giao dịch `Purchase` tối đa 1 lần, vô hiệu hóa mã vé `TicketPasses`), `/admin/*`, `/system/*`, SignalR Hub `/hubs/tickets` (`BookingStatusUpdated` & `WalletBalanceUpdated`), `RealtimeNotificationWorker`, `OutboxPublisherWorker`, và `GET /health`.
- `src/Booking.Worker`: Background Worker tiêu thụ `booking.requests` (`prefetchCount=1`, Manual ACK), giữ thứ tự khóa `Events -> Users -> Bookings -> TicketPasses`: kiểm tra tồn kho + hạn mức + trừ `WalletBalance` nguyên tử trong cùng transaction (từ chối và giữ nguyên kho nếu thiếu số dư; sự kiện miễn phí không trừ tiền), cấp `TicketPasses` QR để khách xuất trình cho ban tổ chức, đẩy Delayed Retry / DLQ và ghi `BookingOutcomeEvent` outbox.
- `src/Audit.Worker`: Service thứ 2 lắng nghe `audit.booking.events` (Fanout subscriber), ghi nhật ký kiểm toán vào `AuditLogs` với chống trùng idempotent qua `ProcessedMessages`.
- `src/Ticket.Client`: Web App Razor Pages + Cookie Authentication + SignalR JS client, hiển thị số dư ở góc phải header, trang `/Wallet` (**Nạp tiền** tạo QR VietinBank, hủy yêu cầu đang chờ, *"Giả lập đã chuyển khoản"*, lịch sử nạp/mua/hoàn), trang Chi tiết, Vé của tôi (kèm nút *Xóa thông báo* / *Xóa hết*), Tra cứu đơn + vé QR, Giám sát (`/System`, `Admin`), và Quản trị (`/Admin`, quản lý sự kiện, đơn hàng, người dùng và nạp tiền/số dư). *(CSDL seed sẵn 14 tài khoản với số dư khởi tạo `0 đ`: 1 Admin `admin@eventticket.local` và 13 tài khoản khách hàng `@ictu.edu.vn`)*.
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
