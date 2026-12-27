using System.Globalization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Ticket.Api.Auth;
using Ticket.Api.Hubs;
using Ticket.Shared.Data;
using Ticket.Shared.DTOs;
using Ticket.Shared.Entities;
using Ticket.Shared.Messaging;

namespace Ticket.Api.Endpoints;

public static class WalletEndpoints
{
    private static readonly CultureInfo ViCulture = CultureInfo.GetCultureInfo("vi-VN");
    private const decimal MinTopUpAmount = 1_000m;
    private const decimal MaxTopUpAmount = 50_000_000m;

    public static IEndpointRouteBuilder MapWalletEndpoints(this IEndpointRouteBuilder app)
    {
        var walletGroup = app.MapGroup("/wallet").WithTags("Wallet").RequireAuthorization();

        walletGroup.MapGet("/", async (
            HttpContext httpContext,
            TicketingDbContext db,
            IOptions<PaymentOptions> paymentOptions,
            CancellationToken ct) =>
        {
            var currentUserId = httpContext.User.GetUserId();
            if (!currentUserId.HasValue)
            {
                return Results.Unauthorized();
            }

            var user = await db.Users
                .AsNoTracking()
                .Where(u => u.Id == currentUserId.Value)
                .Select(u => new { u.Id, u.FullName, u.Email, u.WalletBalance })
                .FirstOrDefaultAsync(ct);

            if (user is null)
            {
                return Results.Unauthorized();
            }

            var topUps = await db.WalletTopUps
                .AsNoTracking()
                .Where(w => w.UserId == currentUserId.Value)
                .OrderByDescending(w => w.CreatedAt)
                .Take(20)
                .ToListAsync(ct);

            var transactions = await db.WalletTransactions
                .AsNoTracking()
                .Where(t => t.UserId == currentUserId.Value)
                .OrderByDescending(t => t.CreatedAt)
                .Take(50)
                .Select(t => new WalletTransactionDto(
                    t.Id,
                    t.UserId,
                    user.FullName,
                    user.Email ?? string.Empty,
                    t.BookingId,
                    t.TopUpCode,
                    t.Type.ToString(),
                    t.Amount,
                    t.BalanceBefore,
                    t.BalanceAfter,
                    t.Description,
                    t.CreatedAt))
                .ToListAsync(ct);

            var opts = paymentOptions.Value;
            return Results.Ok(new WalletOverviewDto(
                user.Id,
                user.FullName,
                user.Email ?? string.Empty,
                user.WalletBalance,
                opts.AllowMockPayment,
                topUps.Select(t => ToTopUpDto(t, opts)).ToList(),
                transactions));
        })
        .WithName("GetMyWallet")
        .WithSummary("Xem số dư tài khoản, yêu cầu nạp tiền và lịch sử giao dịch của tài khoản hiện tại")
        .Produces<WalletOverviewDto>(StatusCodes.Status200OK);

        walletGroup.MapPost("/top-ups", async (
            CreateTopUpRequest request,
            HttpContext httpContext,
            TicketingDbContext db,
            IOptions<PaymentOptions> paymentOptions,
            CancellationToken ct) =>
        {
            var currentUserId = httpContext.User.GetUserId();
            if (!currentUserId.HasValue)
            {
                return Results.Unauthorized();
            }

            if (request.Amount < MinTopUpAmount ||
                request.Amount > MaxTopUpAmount ||
                decimal.Truncate(request.Amount) != request.Amount)
            {
                return Results.BadRequest(new
                {
                    error = "Số tiền nạp phải là số nguyên VNĐ từ 1.000 đ đến 50.000.000 đ."
                });
            }

            var user = await db.Users
                .AsNoTracking()
                .Where(u => u.Id == currentUserId.Value)
                .Select(u => new { u.Id, u.LockoutEnd })
                .FirstOrDefaultAsync(ct);

            if (user is null)
            {
                return Results.Unauthorized();
            }

            if (user.LockoutEnd.HasValue && user.LockoutEnd.Value > DateTimeOffset.UtcNow)
            {
                return Results.Json(
                    new { error = "Tài khoản đang bị khóa quyền thao tác ví." },
                    statusCode: StatusCodes.Status403Forbidden);
            }

            WalletTopUp? created = null;
            for (var attempt = 0; attempt < 4; attempt++)
            {
                var candidate = new WalletTopUp
                {
                    Id = Guid.NewGuid(),
                    UserId = currentUserId.Value,
                    TopUpCode = QrCodeHelper.GenerateTopUpCode(),
                    Amount = request.Amount,
                    Status = WalletTopUpStatus.Pending,
                    CreatedAt = DateTimeOffset.UtcNow
                };

                db.WalletTopUps.Add(candidate);
                try
                {
                    await db.SaveChangesAsync(ct);
                    created = candidate;
                    break;
                }
                catch (DbUpdateException ex) when (IsUniqueConstraintViolation(ex) && attempt < 3)
                {
                    db.ChangeTracker.Clear();
                }
            }

            if (created is null)
            {
                return Results.Conflict(new { error = "Không thể khởi tạo mã nạp tiền duy nhất, vui lòng thử lại." });
            }

            var dto = ToTopUpDto(created, paymentOptions.Value);
            return Results.Created($"/wallet/top-ups/{created.Id}", dto);
        })
        .WithName("CreateWalletTopUp")
        .WithSummary("Tạo yêu cầu nạp tiền kèm mã chuyển khoản VietQR VietinBank")
        .Produces<WalletTopUpDto>(StatusCodes.Status201Created)
        .Produces(StatusCodes.Status400BadRequest)
        .Produces(StatusCodes.Status403Forbidden);

        walletGroup.MapPost("/top-ups/{id:guid}/simulate", async (
            Guid id,
            HttpContext httpContext,
            TicketingDbContext db,
            IOptions<PaymentOptions> paymentOptions,
            IHubContext<TicketHub> hubContext,
            ILoggerFactory loggerFactory,
            CancellationToken ct) =>
        {
            if (!paymentOptions.Value.AllowMockPayment)
            {
                return Results.Json(
                    new { error = "Chức năng giả lập đã chuyển khoản chỉ khả dụng khi bật chế độ demo." },
                    statusCode: StatusCodes.Status403Forbidden);
            }

            var currentUserId = httpContext.User.GetUserId();
            if (!currentUserId.HasValue)
            {
                return Results.Unauthorized();
            }

            var meta = await db.WalletTopUps
                .AsNoTracking()
                .Where(w => w.Id == id)
                .Select(w => new { w.Id, w.UserId, w.TopUpCode, w.Amount })
                .FirstOrDefaultAsync(ct);

            if (meta is null)
            {
                return Results.NotFound(new { error = $"Không tìm thấy yêu cầu nạp tiền với ID '{id}'." });
            }

            if (meta.UserId != currentUserId.Value)
            {
                return Results.Json(
                    new { error = "Bạn chỉ được phép xác nhận nạp tiền cho tài khoản của chính mình." },
                    statusCode: StatusCodes.Status403Forbidden);
            }

            var logger = loggerFactory.CreateLogger("Ticket.Api.Wallet");
            var strategy = db.Database.CreateExecutionStrategy();

            var outcome = await strategy.ExecuteAsync(async () =>
            {
                db.ChangeTracker.Clear();

                await using var transaction = db.Database.IsRelational()
                    ? await db.Database.BeginTransactionAsync(ct)
                    : null;

                var now = DateTimeOffset.UtcNow;

                if (db.Database.IsRelational())
                {
                    if (db.Database.IsSqlServer())
                    {
                        // Compatible with global lock order (Events -> Users -> Bookings -> TicketPasses); Users comes before WalletTopUps.
                        await db.Database.ExecuteSqlInterpolatedAsync(
                            $"SELECT 1 FROM [Users] WITH (UPDLOCK, ROWLOCK) WHERE [Id] = {meta.UserId}",
                            ct);
                        await db.Database.ExecuteSqlInterpolatedAsync(
                            $"SELECT 1 FROM [WalletTopUps] WITH (UPDLOCK, ROWLOCK) WHERE [Id] = {id}",
                            ct);
                    }

                    var currentTopUp = await db.WalletTopUps
                        .AsNoTracking()
                        .FirstOrDefaultAsync(w => w.Id == id, ct);

                    if (currentTopUp is null)
                    {
                        if (transaction is not null) await transaction.RollbackAsync(ct);
                        return SimulateOutcome.NotFound();
                    }

                    var alreadyCredited = await db.WalletTransactions
                        .AsNoTracking()
                        .AnyAsync(t => t.TopUpCode == currentTopUp.TopUpCode, ct);

                    if (currentTopUp.Status != WalletTopUpStatus.Pending || alreadyCredited)
                    {
                        if (transaction is not null) await transaction.RollbackAsync(ct);
                        return SimulateOutcome.Conflict(
                            $"Mã nạp '{currentTopUp.TopUpCode}' đã được xử lý trước đó. Mỗi mã nạp chỉ cộng tiền một lần.");
                    }

                    var balanceBefore = await db.Users
                        .AsNoTracking()
                        .Where(u => u.Id == meta.UserId)
                        .Select(u => (decimal?)u.WalletBalance)
                        .FirstOrDefaultAsync(ct);

                    if (!balanceBefore.HasValue)
                    {
                        if (transaction is not null) await transaction.RollbackAsync(ct);
                        return SimulateOutcome.Unauthorized();
                    }

                    var updatedTopUpRows = await db.WalletTopUps
                        .Where(w => w.Id == id && w.Status == WalletTopUpStatus.Pending)
                        .ExecuteUpdateAsync(s => s
                            .SetProperty(w => w.Status, WalletTopUpStatus.Completed)
                            .SetProperty(w => w.CompletedAt, now), ct);

                    if (updatedTopUpRows == 0)
                    {
                        if (transaction is not null) await transaction.RollbackAsync(ct);
                        return SimulateOutcome.Conflict(
                            $"Mã nạp '{currentTopUp.TopUpCode}' đã được cộng tiền trước đó. Mỗi mã nạp chỉ cộng tiền một lần.");
                    }

                    await db.Users
                        .Where(u => u.Id == meta.UserId)
                        .ExecuteUpdateAsync(s => s.SetProperty(
                            u => u.WalletBalance,
                            u => u.WalletBalance + currentTopUp.Amount), ct);

                    var balanceAfter = balanceBefore.Value + currentTopUp.Amount;

                    await db.WalletTransactions.AddAsync(new WalletTransaction
                    {
                        Id = Guid.NewGuid(),
                        UserId = meta.UserId,
                        BookingId = null,
                        TopUpCode = currentTopUp.TopUpCode,
                        Type = WalletTransactionType.TopUp,
                        Amount = currentTopUp.Amount,
                        BalanceBefore = balanceBefore.Value,
                        BalanceAfter = balanceAfter,
                        Description = $"Nạp tiền qua VietQR (mã {currentTopUp.TopUpCode})",
                        CreatedAt = now
                    }, ct);

                    try
                    {
                        await db.SaveChangesAsync(ct);
                        if (transaction is not null)
                        {
                            await transaction.CommitAsync(ct);
                        }
                    }
                    catch (DbUpdateException ex) when (IsUniqueConstraintViolation(ex))
                    {
                        if (transaction is not null) await transaction.RollbackAsync(ct);
                        return SimulateOutcome.Conflict(
                            $"Mã nạp '{currentTopUp.TopUpCode}' đã được cộng tiền trước đó. Mỗi mã nạp chỉ cộng tiền một lần.");
                    }

                    var refreshed = await db.WalletTopUps
                        .AsNoTracking()
                        .FirstAsync(w => w.Id == id, ct);

                    return SimulateOutcome.Success(refreshed, balanceAfter);
                }

                // Non-relational fallback (e.g. EF Core InMemoryDatabase in unit tests)
                var topUpEntity = await db.WalletTopUps.FirstOrDefaultAsync(w => w.Id == id, ct);
                if (topUpEntity is null)
                {
                    return SimulateOutcome.NotFound();
                }

                var txExists = await db.WalletTransactions
                    .AnyAsync(t => t.TopUpCode == topUpEntity.TopUpCode, ct);

                if (topUpEntity.Status != WalletTopUpStatus.Pending || txExists)
                {
                    return SimulateOutcome.Conflict(
                        $"Mã nạp '{topUpEntity.TopUpCode}' đã được xử lý trước đó. Mỗi mã nạp chỉ cộng tiền một lần.");
                }

                var userEntity = await db.Users.FirstOrDefaultAsync(u => u.Id == meta.UserId, ct);
                if (userEntity is null)
                {
                    return SimulateOutcome.Unauthorized();
                }

                var before = userEntity.WalletBalance;
                var after = before + topUpEntity.Amount;
                topUpEntity.Status = WalletTopUpStatus.Completed;
                topUpEntity.CompletedAt = now;
                userEntity.WalletBalance = after;

                await db.WalletTransactions.AddAsync(new WalletTransaction
                {
                    Id = Guid.NewGuid(),
                    UserId = meta.UserId,
                    BookingId = null,
                    TopUpCode = topUpEntity.TopUpCode,
                    Type = WalletTransactionType.TopUp,
                    Amount = topUpEntity.Amount,
                    BalanceBefore = before,
                    BalanceAfter = after,
                    Description = $"Nạp tiền qua VietQR (mã {topUpEntity.TopUpCode})",
                    CreatedAt = now
                }, ct);

                await db.SaveChangesAsync(ct);
                return SimulateOutcome.Success(topUpEntity, after);
            });

            if (outcome.IsNotFound)
            {
                return Results.NotFound(new { error = $"Không tìm thấy yêu cầu nạp tiền với ID '{id}'." });
            }

            if (outcome.IsUnauthorized)
            {
                return Results.Unauthorized();
            }

            if (!string.IsNullOrEmpty(outcome.ConflictError))
            {
                return Results.Conflict(new { error = outcome.ConflictError });
            }

            logger.LogInformation(
                "Demo top-up {TopUpCode} (+{Amount}) credited to User {UserId}. New balance: {Balance}.",
                outcome.TopUp!.TopUpCode, outcome.TopUp.Amount, outcome.TopUp.UserId, outcome.WalletBalance);

            await hubContext.Clients.User(outcome.TopUp.UserId.ToString()).SendAsync(
                "WalletBalanceUpdated",
                outcome.TopUp.UserId,
                outcome.WalletBalance,
                ct);

            var topUpDto = ToTopUpDto(outcome.TopUp, paymentOptions.Value);
            return Results.Ok(new SimulateTopUpResponse(
                topUpDto,
                outcome.WalletBalance,
                false,
                $"Đã cộng {FormatVnd(outcome.TopUp.Amount)} vào số dư tài khoản."));
        })
        .WithName("SimulateWalletTopUp")
        .WithSummary("Giả lập đã chuyển khoản cho mã nạp tiền (chỉ bật ở chế độ demo, mỗi mã chỉ cộng một lần)")
        .Produces<SimulateTopUpResponse>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status403Forbidden)
        .Produces(StatusCodes.Status404NotFound)
        .Produces(StatusCodes.Status409Conflict);

        walletGroup.MapPost("/top-ups/{id:guid}/cancel", async (
            Guid id,
            HttpContext httpContext,
            TicketingDbContext db,
            IOptions<PaymentOptions> paymentOptions,
            CancellationToken ct) =>
        {
            var currentUserId = httpContext.User.GetUserId();
            if (!currentUserId.HasValue)
            {
                return Results.Unauthorized();
            }

            var meta = await db.WalletTopUps
                .AsNoTracking()
                .Where(w => w.Id == id)
                .Select(w => new { w.Id, w.UserId, w.TopUpCode })
                .FirstOrDefaultAsync(ct);

            if (meta is null)
            {
                return Results.NotFound(new { error = $"Không tìm thấy yêu cầu nạp tiền với ID '{id}'." });
            }

            if (meta.UserId != currentUserId.Value)
            {
                return Results.Json(
                    new { error = "Bạn chỉ được phép hủy yêu cầu nạp tiền của chính mình." },
                    statusCode: StatusCodes.Status403Forbidden);
            }

            var strategy = db.Database.CreateExecutionStrategy();
            var outcome = await strategy.ExecuteAsync(async () =>
            {
                db.ChangeTracker.Clear();

                await using var transaction = db.Database.IsRelational()
                    ? await db.Database.BeginTransactionAsync(ct)
                    : null;

                if (db.Database.IsRelational())
                {
                    if (db.Database.IsSqlServer())
                    {
                        await db.Database.ExecuteSqlInterpolatedAsync(
                            $"SELECT 1 FROM [Users] WITH (UPDLOCK, ROWLOCK) WHERE [Id] = {meta.UserId}",
                            ct);
                        await db.Database.ExecuteSqlInterpolatedAsync(
                            $"SELECT 1 FROM [WalletTopUps] WITH (UPDLOCK, ROWLOCK) WHERE [Id] = {id}",
                            ct);
                    }

                    var current = await db.WalletTopUps
                        .AsNoTracking()
                        .FirstOrDefaultAsync(w => w.Id == id, ct);

                    if (current is null)
                    {
                        if (transaction is not null) await transaction.RollbackAsync(ct);
                        return CancelTopUpOutcome.NotFound();
                    }

                    if (current.Status == WalletTopUpStatus.Completed)
                    {
                        if (transaction is not null) await transaction.RollbackAsync(ct);
                        return CancelTopUpOutcome.Conflict($"Mã nạp '{current.TopUpCode}' đã cộng tiền thành công, không thể hủy.");
                    }

                    if (current.Status == WalletTopUpStatus.Cancelled)
                    {
                        if (transaction is not null) await transaction.RollbackAsync(ct);
                        return CancelTopUpOutcome.Conflict($"Yêu cầu nạp tiền '{current.TopUpCode}' đã được hủy trước đó.");
                    }

                    var cancelledRows = await db.WalletTopUps
                        .Where(w => w.Id == id && w.Status == WalletTopUpStatus.Pending)
                        .ExecuteUpdateAsync(s => s.SetProperty(w => w.Status, WalletTopUpStatus.Cancelled), ct);

                    if (cancelledRows == 0)
                    {
                        if (transaction is not null) await transaction.RollbackAsync(ct);
                        return CancelTopUpOutcome.Conflict("Không thể hủy yêu cầu nạp tiền vì trạng thái vừa thay đổi.");
                    }

                    if (transaction is not null)
                    {
                        await transaction.CommitAsync(ct);
                    }

                    var refreshed = await db.WalletTopUps
                        .AsNoTracking()
                        .FirstAsync(w => w.Id == id, ct);
                    return CancelTopUpOutcome.Success(refreshed);
                }

                var entity = await db.WalletTopUps.FirstOrDefaultAsync(w => w.Id == id, ct);
                if (entity is null)
                {
                    return CancelTopUpOutcome.NotFound();
                }

                if (entity.Status == WalletTopUpStatus.Completed)
                {
                    return CancelTopUpOutcome.Conflict($"Mã nạp '{entity.TopUpCode}' đã cộng tiền thành công, không thể hủy.");
                }

                if (entity.Status == WalletTopUpStatus.Cancelled)
                {
                    return CancelTopUpOutcome.Conflict($"Yêu cầu nạp tiền '{entity.TopUpCode}' đã được hủy trước đó.");
                }

                entity.Status = WalletTopUpStatus.Cancelled;
                await db.SaveChangesAsync(ct);
                return CancelTopUpOutcome.Success(entity);
            });

            if (outcome.IsNotFound)
            {
                return Results.NotFound(new { error = $"Không tìm thấy yêu cầu nạp tiền với ID '{id}'." });
            }

            if (!string.IsNullOrEmpty(outcome.ConflictError))
            {
                return Results.Conflict(new { error = outcome.ConflictError });
            }

            return Results.Ok(ToTopUpDto(outcome.TopUp!, paymentOptions.Value));
        })
        .WithName("CancelWalletTopUp")
        .WithSummary("Hủy yêu cầu nạp tiền đang chờ xác nhận (Pending -> Cancelled)")
        .Produces<WalletTopUpDto>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status403Forbidden)
        .Produces(StatusCodes.Status404NotFound)
        .Produces(StatusCodes.Status409Conflict);

        var adminGroup = app.MapGroup("/admin")
            .WithTags("Admin")
            .RequireAuthorization("AdminOnly");

        adminGroup.MapGet("/wallets", async (
            TicketingDbContext db,
            UserManager<User> userManager,
            string? search,
            CancellationToken ct) =>
        {
            var usersQuery = db.Users.AsNoTracking().AsQueryable();
            if (!string.IsNullOrWhiteSpace(search))
            {
                var kw = search.Trim().ToLower();
                usersQuery = usersQuery.Where(u =>
                    u.FullName.ToLower().Contains(kw) ||
                    (u.Email != null && u.Email.ToLower().Contains(kw)) ||
                    (u.PhoneNumber != null && u.PhoneNumber.ToLower().Contains(kw)));
            }

            var users = await usersQuery
                .OrderByDescending(u => u.WalletBalance)
                .ThenBy(u => u.FullName)
                .ToListAsync(ct);

            var txSummaries = await db.WalletTransactions
                .AsNoTracking()
                .GroupBy(t => new { t.UserId, t.Type })
                .Select(g => new { g.Key.UserId, g.Key.Type, Total = g.Sum(x => x.Amount) })
                .ToListAsync(ct);

            var summaryLookup = txSummaries
                .GroupBy(x => x.UserId)
                .ToDictionary(
                    g => g.Key,
                    g => g.ToDictionary(x => x.Type, x => x.Total));

            var results = new List<AdminWalletUserDto>(users.Count);
            foreach (var u in users)
            {
                var roles = await userManager.GetRolesAsync(u);
                var role = roles.FirstOrDefault() ?? UserRoles.Customer;
                summaryLookup.TryGetValue(u.Id, out var userSums);

                var topUp = userSums is not null && userSums.TryGetValue(WalletTransactionType.TopUp, out var tu) ? tu : 0m;
                var spent = userSums is not null && userSums.TryGetValue(WalletTransactionType.Purchase, out var sp) ? sp : 0m;
                var refunded = userSums is not null && userSums.TryGetValue(WalletTransactionType.Refund, out var rf) ? rf : 0m;

                results.Add(new AdminWalletUserDto(
                    u.Id,
                    u.FullName,
                    u.Email ?? string.Empty,
                    u.PhoneNumber ?? string.Empty,
                    role,
                    u.WalletBalance,
                    topUp,
                    spent,
                    refunded,
                    u.CreatedAt));
            }

            return Results.Ok(results);
        })
        .WithName("GetAdminWallets")
        .WithSummary("Admin xem danh sách ví và tổng quan dòng tiền của toàn bộ người dùng")
        .Produces<List<AdminWalletUserDto>>(StatusCodes.Status200OK);

        adminGroup.MapGet("/wallet-transactions", async (
            TicketingDbContext db,
            Guid? userId,
            string? type,
            string? search,
            int? take,
            CancellationToken ct) =>
        {
            var limit = Math.Clamp(take ?? 150, 1, 500);
            var query = db.WalletTransactions
                .AsNoTracking()
                .Include(t => t.User)
                .AsQueryable();

            if (userId.HasValue && userId.Value != Guid.Empty)
            {
                query = query.Where(t => t.UserId == userId.Value);
            }

            if (!string.IsNullOrWhiteSpace(type) &&
                Enum.TryParse<WalletTransactionType>(type.Trim(), ignoreCase: true, out var parsedType))
            {
                query = query.Where(t => t.Type == parsedType);
            }

            if (!string.IsNullOrWhiteSpace(search))
            {
                var kw = search.Trim().ToLower();
                query = query.Where(t =>
                    (t.TopUpCode != null && t.TopUpCode.ToLower().Contains(kw)) ||
                    t.Description.ToLower().Contains(kw) ||
                    (t.BookingId.HasValue && t.BookingId.Value.ToString().ToLower().Contains(kw)) ||
                    (t.User != null && (t.User.FullName.ToLower().Contains(kw) || (t.User.Email ?? string.Empty).ToLower().Contains(kw))));
            }

            var items = await query
                .OrderByDescending(t => t.CreatedAt)
                .Take(limit)
                .Select(t => new WalletTransactionDto(
                    t.Id,
                    t.UserId,
                    t.User != null ? t.User.FullName : string.Empty,
                    t.User != null ? (t.User.Email ?? string.Empty) : string.Empty,
                    t.BookingId,
                    t.TopUpCode,
                    t.Type.ToString(),
                    t.Amount,
                    t.BalanceBefore,
                    t.BalanceAfter,
                    t.Description,
                    t.CreatedAt))
                .ToListAsync(ct);

            return Results.Ok(items);
        })
        .WithName("GetAdminWalletTransactions")
        .WithSummary("Admin tra cứu lịch sử giao dịch ví (nạp, mua, hoàn) toàn hệ thống")
        .Produces<List<WalletTransactionDto>>(StatusCodes.Status200OK);

        return app;
    }

    private static WalletTopUpDto ToTopUpDto(WalletTopUp topUp, PaymentOptions opts)
    {
        var transferNote = $"NAP TIEN {topUp.TopUpCode}";
        var qrPayload = QrCodeHelper.BuildVietQrPayload(opts.BankBin, opts.AccountNumber, topUp.Amount, topUp.TopUpCode);
        var qrSvg = QrCodeHelper.BuildQrSvgDataUri(qrPayload, pixelsPerModule: 5);

        return new WalletTopUpDto(
            topUp.Id,
            topUp.UserId,
            topUp.TopUpCode,
            topUp.Amount,
            topUp.Status.ToString(),
            topUp.CreatedAt,
            topUp.CompletedAt,
            opts.AllowMockPayment,
            opts.BankShortName,
            opts.AccountNumber,
            opts.AccountName,
            qrSvg,
            transferNote);
    }

    private static string FormatVnd(decimal amount) => string.Format(ViCulture, "{0:N0} đ", amount);

    private static bool IsUniqueConstraintViolation(DbUpdateException ex)
    {
        for (Exception? current = ex.InnerException; current is not null; current = current.InnerException)
        {
            if (current is SqlException sqlEx && (sqlEx.Number == 2601 || sqlEx.Number == 2627))
            {
                return true;
            }

            if (string.Equals(current.GetType().Name, "SqliteException", StringComparison.Ordinal) &&
                current.GetType().GetProperty("SqliteErrorCode")?.GetValue(current) is int code &&
                code == 19)
            {
                return true;
            }
        }

        return false;
    }

    private sealed record SimulateOutcome(
        bool IsNotFound,
        bool IsUnauthorized,
        string? ConflictError,
        WalletTopUp? TopUp,
        decimal WalletBalance)
    {
        public static SimulateOutcome NotFound() => new(true, false, null, null, 0m);
        public static SimulateOutcome Unauthorized() => new(false, true, null, null, 0m);
        public static SimulateOutcome Conflict(string error) => new(false, false, error, null, 0m);
        public static SimulateOutcome Success(WalletTopUp topUp, decimal balance) => new(false, false, null, topUp, balance);
    }

    private sealed record CancelTopUpOutcome(
        bool IsNotFound,
        string? ConflictError,
        WalletTopUp? TopUp)
    {
        public static CancelTopUpOutcome NotFound() => new(true, null, null);
        public static CancelTopUpOutcome Conflict(string error) => new(false, error, null);
        public static CancelTopUpOutcome Success(WalletTopUp topUp) => new(false, null, topUp);
    }
}
