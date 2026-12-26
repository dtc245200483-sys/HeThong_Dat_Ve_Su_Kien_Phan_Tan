# Thiết kế Nhóm 3: Tài khoản (Identity), Phân quyền & Giới hạn Vé Theo Sự Kiện

**Tài liệu gốc:** [HUONG-DAN-CHUNG.md](../../HUONG-DAN-CHUNG.md) (Mục 3: *Authentication/authorization*), [03-he-thong-dat-ve-su-kien-phan-tan.md (1).pdf](../../03-he-thong-dat-ve-su-kien-phan-tan.md%20(1).pdf)  
**Yêu cầu người dùng:** Tách riêng phần giao diện kiểu TicketGo để làm sau; trước tiên tập trung hoàn thiện hệ thống **đăng ký / đăng nhập bằng mật khẩu, mỗi người dùng là một tài khoản riêng biệt, phân quyền `Customer` / `Admin`**, **tối đa 4 vé mỗi tài khoản cho 1 sự kiện** và **Admin có quyền chỉnh hạn mức / quyền mua của khách tùy từng sự kiện**.

---

## 1. Phạm vi & Ràng buộc bất biến

- **Giữ nguyên phong cách giao diện hiện tại**: Không thay đổi bố cục Home kiểu TicketGo trong đợt này; chỉ bỏ ô chọn tài khoản (`Tài khoản đang đặt vé` / `Người đặt vé`) ở Trang chủ, Chi tiết, Vé của tôi và thay bằng **menu tài khoản phiên đăng nhập trên Header** + các trang **Đăng nhập / Đăng ký / Quên mật khẩu / Hồ sơ** + bổ sung cột/nút quản lý hạn mức và người dùng trong `/Admin`.
- **Giữ nguyên kiến trúc phân tán & luồng đặt vé**: `Ticket.Client` <-> `Ticket.Api` (Minimal API + SignalR + Outbox) <-> `RabbitMQ` <-> `Booking.Worker` / `Audit.Worker` <-> `SQL Server 2022`. Vòng đời đơn giữ nguyên `Pending -> Confirmed / Rejected -> Cancelled`.
- **Kiểm tra quyền ở API (Zero-Trust Backend)**: Mọi phân quyền đều thực thi trên server (`Ticket.Api` và Razor Page handlers), không chỉ ẩn nút ở UI.
- **Không ghi mật khẩu hay JWT signing key cứng trong code**: Đọc từ `IConfiguration` / biến môi trường `.env` (`JWT_SIGNING_KEY`, `SEED_DEMO_PASSWORD`, `SEED_ADMIN_PASSWORD`) kèm fallback rõ ràng chỉ trong `Development`/`Testing`.

---

## 2. Kiến trúc Xác thực & Phân quyền (`ASP.NET Core Identity` + JWT + Cookie)

### 2.1. Database & Identity Entities (`Ticket.Shared`)
- Cho `User` kế thừa `IdentityUser<Guid>` (giữ nguyên `Id`, `FullName`, `CreatedAt` và FK `Bookings.UserId -> Users.Id`; giữ `Email` bắt buộc `MaxLength(256)` và `PhoneNumber` nullable).
- Cho `TicketingDbContext` kế thừa `IdentityDbContext<User, IdentityRole<Guid>, Guid>` (gọi `modelBuilder.Entity<User>().ToTable("Users")` **sau** `base.OnModelCreating` để ánh xạ vào bảng `Users` hiện có, giữ nguyên 6 bảng nghiệp vụ cũ và thêm các bảng Identity chuẩn: `AspNetRoles`, `AspNetUserRoles`, `AspNetUserClaims`, `AspNetUserTokens`, `AspNetUserLogins`, `AspNetRoleClaims`).
- Thêm trên bảng **`Events`**:
  - `public int MaxTicketsPerUser { get; set; } = 4;` — số vé tối đa mỗi tài khoản được đặt/giữ (`Pending + Confirmed`) cho sự kiện này (`0` = **khóa quyền mua mới của khách**, `1..50` = hạn mức cụ thể). Cấu hình `.HasDefaultValue(4).HasSentinel(-1)` trong `TicketingDbContext` để EF Core không ghi đè giá trị `0` thành `4` khi tạo sự kiện khóa mua.
- EF Core Migration **`AddIdentityAndEventQuota`**:
  - **Drop index `IX_Users_Email`** trước khi `AlterColumn` bảng `Users` (tránh lỗi SQL Server `5074`), cập nhật cột, rồi tạo lại index duy nhất `NormalizedEmail` / `Email` sạch sẽ; không đổi tên bảng `Users` và không làm rơi `FK_Bookings_Users_UserId`.
  - Backfill cho 3 dòng `Users` mẫu (`...1101..1103`) đang có trên volume SQL Server: gán `UserName = Email`, `NormalizedUserName = UPPER(Email)`, `NormalizedEmail = UPPER(Email)`, `EmailConfirmed = 1`, `LockoutEnabled = 1`, `SecurityStamp = COALESCE(NULLIF(SecurityStamp, N''), CONVERT(nvarchar(36), NEWID()))`, `ConcurrencyStamp = COALESCE(NULLIF(ConcurrencyStamp, N''), CONVERT(nvarchar(36), NEWID()))`.
  - Tạo bảng role/claim chuẩn của Identity và thêm cột `Events.MaxTicketsPerUser` (`int NOT NULL DEFAULT 4`).
- `DatabaseSeeder`:
  - Idempotent **theo từng role và từng user** dùng `RoleManager<IdentityRole<Guid>>` và `UserManager<User>` (không dùng `if (!await db.Users.AnyAsync())` vốn sẽ bỏ qua khi DB đã có 3 user cũ).
  - Đảm bảo 2 vai trò `Admin` và `Customer` tồn tại; gán mật khẩu & role `Customer` cho 3 user mẫu nếu thiếu `PasswordHash`; tạo/đảm bảo tài khoản `admin@eventticket.local` thuộc role `Admin`.
  - Mật khẩu seed đọc từ cấu hình (`Seed:DemoPassword`, `Seed:AdminPassword` qua `.env` / biến môi trường). Trong `SeedDatabaseWithRetryAsync`, không nuốt ngoại lệ trong môi trường `Testing` để lỗi cấu hình lộ rõ ngay khi chạy test.

### 2.2. Giao tiếp Bảo mật giữa `Ticket.Client` và `Ticket.Api`
1. **`Ticket.Api`** cấu hình **`AddIdentityCore<User>().AddRoles<IdentityRole<Guid>>().AddEntityFrameworkStores<TicketingDbContext>().AddDefaultTokenProviders()`** *(không dùng `AddIdentity` để tránh ghi đè scheme sang Cookie)* + **`JwtBearer` Authentication**:
   - Đọc `Jwt:Key`, `Jwt:Issuer`, `Jwt:Audience` từ cấu hình (`Program.cs` fail-fast trong `Production` nếu `Jwt:Key` < 32 ký tự hoặc thiếu `Seed:*Password`).
   - `TokenValidationParameters`: bật đủ `ValidateIssuer`, `ValidateAudience`, `ValidateLifetime`, `ValidateIssuerSigningKey`, `ValidAlgorithms = [HmacSha256]`, `ClockSkew = TimeSpan.FromMinutes(1)`. Trong `JwtBearerEvents.OnTokenValidated`, đối chiếu `SecurityStamp` + `LockoutEnd` trong DB để token của user vừa bị khóa/đổi quyền/đổi mật khẩu mất hiệu lực ngay lập tức; và cấu hình `OnMessageReceived` đọc `access_token` query string cho `/hubs/tickets`.
   - Cấu hình `Cors:AllowedOrigins` từ cấu hình trong `Production` (bỏ `SetIsOriginAllowed(_ => true)`).
   - Endpoints xác thực (`/auth`):
     - `POST /auth/register`: tạo tài khoản mới với `Role = Customer`, trả `AuthResponse(UserId, Email, FullName, Role, AccessToken, ExpiresAt)`.
     - `POST /auth/login`: kiểm tra `IsLockedOutAsync` trước (`403 Forbidden`), xác minh mật khẩu kèm đếm `AccessFailedAsync` / `ResetAccessFailedCountAsync`, trả `AuthResponse`.
     - `POST /auth/forgot-password`: luôn trả HTTP `200` thông điệp chung để chống dò email; chỉ trả thêm `ResetToken` khi bật cờ `Auth:ExposeDemoResetToken=true` (bật ở `Development`, mặc định `false` ở `Production` và không ghi token vào log `Production`).
     - `POST /auth/reset-password`: xác minh token & đặt lại mật khẩu, tự cập nhật `SecurityStamp`.
     - `GET /auth/me`, `PUT /auth/me`, `POST /auth/change-password` (`RequireAuthorization`).
2. **`Ticket.Client`** cấu hình **Cookie Authentication** (`EventTicket.Auth`, `HttpOnly = true`, `SameSite = Lax`, `CookieSecurePolicy.SameAsRequest`, `SlidingExpiration = false`, `ExpiresUtc = authResponse.ExpiresAt`):
   - `CookieAuthenticationEvents.OnValidatePrincipal` kiểm tra `expires_at` ngay đầu request trước khi các Razor Page chạy song song `Task.WhenAll`, tránh gọi `SignOutAsync` bên trong `BearerTokenHandler` đa luồng.
   - `BearerTokenHandler` tự đính `Authorization: Bearer <token>` lên `TicketApiClient`.
   - Đăng xuất bắt buộc dùng `<form method="post" asp-page="/Account/Logout">` (có Antiforgery token), và `ReturnUrl` trên `/Account/Login` & `/Account/Register` kiểm tra `Url.IsLocalUrl(...)`.
   - SignalR trên `RealtimeNotificationWorker`: thông báo tồn kho/trạng thái sự kiện (`InventoryUpdated`, `EventSaleStatusUpdated`, `EventPolicyUpdated`) gửi `Clients.All`; còn **`BookingStatusUpdated` chỉ gửi riêng tới `Clients.User(userId)`** và nhóm `"Admins"` (không broadcast dữ liệu đơn riêng tư tới người lạ).

### 2.3. Ma trận Phân quyền API (`Ticket.Api`)

| Endpoint | Quyền yêu cầu | Ghi chú kiểm tra backend |
| :--- | :--- | :--- |
| `GET /health`, `GET /events`, `GET /events/paged`, `GET /events/{id}` | Công khai (`AllowAnonymous`) | Khách vãng lai xem sự kiện tự do; nếu đã đăng nhập, trả thêm hạn mức đã dùng qua `GET /events/{id}/my-quota` hoặc tổng hợp từ đơn của user. |
| `POST /auth/register`, `/login`, `/forgot-password`, `/reset-password` | Công khai (`AllowAnonymous`) | Login chặn user đang bị khóa (`LockoutEnd > Now`) với `403`. |
| `GET/PUT /auth/me`, `POST /auth/change-password` | Đã đăng nhập | Chỉ thao tác trên `UserId` từ JWT `ClaimTypes.NameIdentifier`. |
| `POST /bookings` | Đã đăng nhập (`Customer` hoặc `Admin`) | **Bỏ qua / chặn `request.UserId` giả danh**: server ép lấy `currentUserId` từ JWT; từ chối `403` nếu `Customer` gửi `UserId != Guid.Empty && UserId != currentUserId` hoặc tài khoản bị khóa. |
| `GET /bookings/{id}`, `POST /bookings/{id}/cancel` | Đã đăng nhập | Kiểm tra `booking.UserId == currentUserId || User.IsInRole("Admin")`; ngược lại trả `403 Forbidden`. |
| `GET /users/{userId}/bookings`, `GET /bookings/mine` | Đã đăng nhập | Chỉ chính chủ (`userId == currentUserId`) hoặc `Admin` mới xem được (`403 Forbidden` nếu xem của người khác). |
| `GET /users` | `Admin` Only | Không công khai danh sách khách hàng ra API mở. |
| `/admin/*` (Dashboard, Events CRUD, Toggle Open, Quota, Bookings, CSV Export, Users Lock/Role) | `Admin` Only | `Customer` gọi trả **`403 Forbidden`**, chưa đăng nhập trả **`401 Unauthorized`**. |
| `/system/*` (`overview`, `dlq`, `dlq/replay`, `audit-logs`, `outbox/retry-failed`) | `Admin` Only | Bảo vệ thông tin vận hành, nhật ký & nút Replay DLQ. |

---

## 3. Quy tắc Giới hạn 4 Vé / Khách & Quyền Mua Theo Từng Sự Kiện

1. **Giới hạn mỗi sự kiện (`Event.MaxTicketsPerUser`, mặc định `4`)**:
   - Đếm tổng vé đã mua + đang giữ của user:
     $$\text{usedTickets} = \sum_{b \in \text{Bookings}} b.\text{Quantity} \quad (\text{với } b.\text{UserId} = u, \, b.\text{EventId} = e, \, b.\text{Status} \in \{\text{Pending}, \text{Confirmed}\})$$
   - Không tính đơn `Rejected` và `Cancelled` (khách hủy vé xong có thể đặt lại đúng suất).
2. **Bảo vệ 2 lớp (API + Worker)**:
   - **Tầng `Ticket.Api` (`POST /bookings`)**:
     - Làm `CreateBookingRequest.UserId` thành `Guid? UserId = null` (bỏ ràng buộc `UserId != Guid.Empty`). Ép lấy `currentUserId` từ JWT; nếu client cố truyền `request.UserId` khác `currentUserId` thì trả JSON `403`.
     - Cho phép Admin tăng trần `MaxTicketsPerBooking` lên `50` (khớp trần `MaxTicketsPerUser <= 50`).
     - Kiểm tra `!user.LockoutEnd` (user không bị khóa), `ev.IsOpen`, `ev.MaxTicketsPerUser > 0`, và `usedTickets + request.Quantity <= ev.MaxTicketsPerUser` → vi phạm trả `409 Conflict` nêu rõ số vé đã đặt/giữ và hạn mức tối đa.
     - `POST /bookings/{id}/cancel` (kể cả nhánh SQLite/SQL Server) kiểm tra quyền sở hữu (`booking.UserId == currentUserId || Admin`, trả JSON `403`) **trước khi** chạy `ExecuteUpdateAsync`. Hỗ trợ bắt thêm `SqliteException 19` ở `IsUniqueConstraintViolation`.
     - Kết hợp Unique Index `[Status] = 'Pending'` trên `(UserId, EventId)` ngăn chặn 1 user tạo 2 đơn `Pending` song song vượt hạn mức.
   - **Tầng `Booking.Worker` (`BookingProcessor.ProcessAsync`) (Chống race đa worker `scale=3`)**:
     - Trong cùng transaction SQL: thực hiện `Events.Where(e => e.Id == message.EventId && e.IsOpen && e.MaxTicketsPerUser > 0 && e.AvailableTickets >= message.Quantity).ExecuteUpdateAsync(AvailableTickets -= Quantity)` **trước tiên** (giữ khóa dòng `X` trên bảng `Events` để tuần tự hóa các worker đang xử lý cùng sự kiện).
     - Ngay sau đó đọc lại `MaxTicketsPerUser` và tính `confirmedQty = SUM((int?)Quantity)` của các đơn `Confirmed` thuộc `(UserId, EventId)` với `b.Id != booking.Id`. Nếu `MaxTicketsPerUser <= 0` hoặc `confirmedQty + message.Quantity > MaxTicketsPerUser` → hoàn trả `AvailableTickets += message.Quantity` trong **chính transaction đó** và đánh dấu đơn **`Rejected`** *(an toàn tuyệt đối kể cả khi Admin giảm hạn mức lúc đơn đang đợi trên queue)*.
3. **Quyền Admin chỉnh tùy từng sự kiện & từng người dùng (`/Admin`)**:
   - Trong modal **Thêm/Sửa sự kiện** và bảng sự kiện trên `/Admin`: Admin chỉnh được **`MaxTicketsPerUser`** (`0..50`, mặc định `4`; `0` = khóa mua mới) cùng với nút **`Đóng bán` / `Mở bán`** (`IsOpen`), có hiệu lực tức thời.
   - Thêm endpoint **`PATCH /admin/events/{id:guid}/purchase-limit`** để đổi nhanh hạn mức cho từng sự kiện và phát SignalR `EventPolicyUpdated(eventId, isOpen, maxTicketsPerUser)`.
   - Thêm tab/khối **Quản lý người dùng** trên `/Admin`:
     - Danh sách người dùng (`FullName`, `Email`, `Role`, trạng thái `Hoạt động / Đang khóa`, tổng đơn).
     - Nút **`Khóa` / `Mở khóa`** tài khoản (`LockoutEnd`) và **`Đổi vai trò`** (`Customer` ↔ `Admin`, thay toàn bộ role cũ trước khi gán role mới), gọi `UpdateSecurityStampAsync` để thu hồi JWT đang sống ngay lập tức, và chặn Admin tự khóa hoặc tự hạ quyền chính mình (`400 BadRequest`).

### 3.1. Docker Compose & `verify-distributed-resilience.ps1`
- Cập nhật `.env.example` + `docker-compose.yml` để truyền `Jwt__Key`, `Seed__DemoPassword`, `Seed__AdminPassword`, `Cors__AllowedOrigins`, `Auth__ExposeDemoResetToken`. Cho `booking-worker` và `audit-worker` `depends_on: ticket-api: condition: service_healthy` để không đọc DB trước khi EF Core migration chạy xong.
- Cập nhật `tests/verify-distributed-resilience.ps1`: đăng ký 100 user load-test qua `POST /auth/register` (nhận 100 JWT thực, dọn theo `Email LIKE 'stress-%@test.local'`), đăng nhập Admin qua `POST /auth/login` để lấy Admin JWT gọi `/admin/*` & `/system/*`, tạo event stress có `IsOpen=1, MaxTicketsPerUser=4`.

---

## 4. Thay đổi Giao diện Web (`Ticket.Client` — giữ nguyên phong cách hiện tại)

- **Header (`_Layout.cshtml`)**:
  - Giữ bố cục hiện tại; thêm menu tài khoản bên phải:
    - Chưa đăng nhập: nút **`Đăng nhập`** và **`Đăng ký`**.
    - Đã đăng nhập: hiện tên tài khoản + vai trò (`Customer`/`Admin`), link **`Hồ sơ`**, **`Vé của tôi`**, (nếu là `Admin` mới hiện link **`Quản trị`** và **`Giám sát`**), và nút **`Đăng xuất`** (`POST`).
- **Trang Account (`/Account/*`)**:
  - `/Account/Login` (kèm ô hiện nhanh thông tin tài khoản demo chỉ khi `IsDevelopment()` để thầy/cô hoặc bạn tự bấm điền thử nhanh)
  - `/Account/Register`
  - `/Account/ForgotPassword` & `/Account/ResetPassword`
  - `/Account/Profile` (cập nhật tên, SĐT, đổi mật khẩu)
  - `/Account/AccessDenied` (thông báo rõ ràng tiếng Việt khi `Customer` thử vào `/Admin` hoặc `/System`)
- **Trang chủ (`/`) & Chi tiết (`/Events/Details/{id}`)**:
  - **Xóa bỏ hoàn toàn dropdown chọn `Tài khoản đang đặt vé` / `Người đặt vé`**.
  - Hiển thị nhãn hạn mức trên thẻ & chi tiết (VD: `Tối đa 4 vé/tài khoản · Bạn đã đặt X/4`).
  - Nếu chưa đăng nhập: form đặt vé hiện nút **`Đăng nhập để đặt vé`** (chuyển về `/Account/Login?ReturnUrl=...`).
  - Nếu đã đăng nhập và đã đạt trần `MaxTicketsPerUser`: vô hiệu hóa nút đặt vé kèm thông báo `"Bạn đã đạt tối đa X/X vé cho sự kiện này"`.
- **Vé của tôi (`/Bookings/MyBookings`) & Tra cứu đơn (`/Bookings/Status`)**:
  - `[Authorize]`: chỉ tải đúng đơn của người đang đăng nhập (Admin xem được qua `/Admin` hoặc tham số tra cứu). Bỏ dropdown chọn user.
- **Trang Quản trị (`/Admin`) & Giám sát (`/System`)**:
  - Gắn `[Authorize(Roles = "Admin")]`. Bổ sung cột **`Tối đa / khách`** trên bảng sự kiện, trường **`Số vé tối đa / khách`** trong modal Tạo/Sửa sự kiện, và khối **Quản lý người dùng** (`Khóa / Mở khóa`, `Đổi vai trò`).

---

## 5. Kế hoạch Kiểm thử Bắt buộc (`Ticket.Api.Tests`, `Booking.Worker.Tests`, `verify-distributed-resilience.ps1`, `bsk`)

1. **Test phân quyền & Identity (`Ticket.Api.Tests`)**:
   - Đăng ký mới → Login JWT → đặt vé thành công với đúng `UserId` từ JWT (`request.UserId` giả mạo bị từ chối `403`).
   - Khách chưa đăng nhập gọi `POST /bookings`, `GET /bookings/{id}`, `POST /bookings/{id}/cancel`, `GET /admin/*` → bị trả `401 Unauthorized`.
   - `Customer` gọi `GET /admin/dashboard`, `POST /admin/events`, `GET /admin/users`, hoặc xem/hủy booking của `Customer` khác → bị trả **`403 Forbidden`**.
   - Khách đặt 2 lần `2 + 2 = 4` vé cho cùng sự kiện (`Confirmed`) → đơn thứ 3 xin `1` vé bị từ chối `409 Conflict`; Admin đổi `MaxTicketsPerUser = 6` → khách đặt thêm được `2` vé nữa.
   - Admin khóa tài khoản `Customer` → bị chặn đăng nhập và chặn đặt vé (`403 Forbidden`).
2. **Test Worker (`Booking.Worker.Tests`)**:
   - Worker từ chối đơn vượt `MaxTicketsPerUser` khi xác nhận đồng thời hoặc khi Admin hạ hạn mức trước lúc xử lý.
3. **Docker Resilience (`tests/verify-distributed-resilience.ps1`)**:
   - Đăng nhập lấy JWT token thật qua `/auth/login` (cho admin & 100 user load test), xác nhận 4 kịch bản phân tán (`100` concurrent POST, tắt/bật Worker, tắt/bật RabbitMQ, scale 3 workers) tiếp tục **đạt 100%**.
4. **Browser E2E (`bsk` trên Edge)**:
   - Kiểm tra trực tiếp từng nút trên toàn bộ luồng Đăng ký, Đăng nhập Customer/Admin, đặt vé cộng dồn chạm trần `4/4`, Admin chỉnh hạn mức lên `5` và khóa/mở người dùng, `Customer` vào `/Admin` bị chặn `AccessDenied`, không lỗi console.
