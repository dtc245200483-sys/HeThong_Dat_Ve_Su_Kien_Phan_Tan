# Nhóm 3 Implementation Plan: Identity, RBAC & Per-Event Ticket Quota

**Spec:** [2026-12-26-nhom3-identity-and-limits-design.md](../specs/2026-12-26-nhom3-identity-and-limits-design.md)
**Baseline Commit (`BASE`):** `6645217`
**Execution Mode:** Native TDD (`RED -> GREEN -> commit` per task)

---

### Task 1: Domain, Identity Packages, Schema & Migration (`Ticket.Shared`)
- Add `Microsoft.AspNetCore.Identity.EntityFrameworkCore` (`10.0.0`) to `src/Ticket.Shared/Ticket.Shared.csproj` and `Microsoft.AspNetCore.Authentication.JwtBearer` (`10.0.0`) to `src/Ticket.Api/Ticket.Api.csproj`.
- Extend `User : IdentityUser<Guid>` and add `Event.MaxTicketsPerUser = 4` (`[Range(0, 50)]`).
- Inherit `TicketingDbContext` from `IdentityDbContext<User, IdentityRole<Guid>, Guid>`, map `User` to `"Users"` after `base.OnModelCreating`, drop old unfiltered email constraint safely in `AddIdentityAndEventQuota` migration, backfill seeded rows (`NormalizedUserName`, `NormalizedEmail`, `EmailConfirmed`, `LockoutEnabled`, `SecurityStamp`, `ConcurrencyStamp`), and configure `MaxTicketsPerUser` `.HasDefaultValue(4).HasSentinel(-1)`.
- Add `AuthDtos.cs`, update `EventDtos.cs`, add `UpdateUserRoleRequest` / `AdminUserDto`, make `CreateBookingRequest.UserId` nullable (`Guid? UserId = null`).
- Make `DatabaseSeeder.SeedAsync` idempotent per-role and per-user with `UserManager<User>` + `RoleManager<IdentityRole<Guid>>` (reads passwords from `SeedOptions`).
- Verify `0` sentinel test & per-user idempotent seed test RED->GREEN, commit.

### Task 2: Auth Endpoints, JWT Validation, RBAC & Worker Quota (`Ticket.Api`, `Booking.Worker`)
- Configure `AddIdentityCore` + `JwtBearer` + `SecurityStamp`/Lockout validation + SignalR `access_token` extraction + `Cors:AllowedOrigins` + `AdminOnly` policy.
- Implement `AuthEndpoints` (`/auth/register`, `/auth/login`, `/auth/forgot-password`, `/auth/reset-password`, `/auth/me`, `/auth/change-password`).
- Lock down `BookingEndpoints`, `UserEndpoints`, `AdminEndpoints`, `SystemEndpoints` with exact RBAC (`[AllowAnonymous]` catalog vs authenticated owner vs `AdminOnly`), JSON `403` errors, quota check (`Pending + Confirmed <= MaxTicketsPerUser`), `PATCH /admin/events/{id}/purchase-limit`, `GET /admin/users`, `PATCH /admin/users/{id}/toggle-lock`, `PUT /admin/users/{id}/role`.
- Scope SignalR `BookingStatusUpdated` to `Clients.User(userId)` + `Clients.Group("Admins")`; keep inventory/sale/policy events on `Clients.All`.
- Update `BookingProcessor`: enforce `MaxTicketsPerUser` atomically inside SQL transaction after locking/decrementing `Events` row (restoring tickets on quota exceed).
- Add RED->GREEN tests in `BookingProcessorTests` and `TicketApiTests`, commit.

### Task 3: Cookie Auth, Account Pages, Remove User Picker & Admin User Controls (`Ticket.Client`)
- Configure Cookie Auth (`EventTicket.Auth`, synced expiry with JWT via `OnValidatePrincipal`) + `BearerTokenHandler`.
- Create `/Account/Login`, `/Account/Register`, `/Account/ForgotPassword`, `/Account/ResetPassword`, `/Account/Profile`, `/Account/Logout` (POST), `/Account/AccessDenied`.
- Update `_Layout.cshtml`, `Index.cshtml/.cs`, `Details.cshtml/.cs`, `MyBookings.cshtml/.cs`, `Status.cshtml/.cs`, `System/Index.cshtml.cs`, `Admin/Index.cshtml/.cs`, and `site.js`: remove all user dropdowns, surface per-event quota & login CTA, expose `MaxTicketsPerUser` + User Lock/Role management on `/Admin`.
- Build & run full test suite GREEN, commit.

### Task 4: Docker Configs, Resilience Test, Rebuild, Live `bsk` Check & Senior Review
- Update `.env`, `.env.example`, `docker-compose.yml`, and `tests/verify-distributed-resilience.ps1`.
- Sequentially build Docker containers + verify `AddIdentityAndEventQuota` migration & 6/6 healthy.
- Execute live `verify-distributed-resilience.ps1` + live `bsk` click-through test covering Auth, Quota, RBAC, Admin user management & SignalR.
- Dispatch Senior Code Reviewer (`6645217..HEAD`), fix Critical/Important findings via TDD, update docs, remove `.superpowers/`, final green verification.
