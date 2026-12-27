using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Ticket.Api.Auth;
using Ticket.Api.Hubs;
using Ticket.Api.Mapping;
using Ticket.Shared.Contracts;
using Ticket.Shared.Data;
using Ticket.Shared.DTOs;
using Ticket.Shared.Entities;
using Ticket.Shared.Messaging;

namespace Ticket.Api.Endpoints;

public static class AdminEndpoints
{
    public static IEndpointRouteBuilder MapAdminEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/admin")
            .WithTags("Admin")
            .RequireAuthorization("AdminOnly");

        group.MapGet("/dashboard", async (TicketingDbContext db, CancellationToken ct) =>
        {
            var events = await db.Events
                .AsNoTracking()
                .Select(e => new
                {
                    e.Id,
                    e.Title,
                    e.Category,
                    e.TotalTickets,
                    e.AvailableTickets,
                    e.Price,
                    e.IsOpen,
                    e.MaxTicketsPerUser
                })
                .ToListAsync(ct);

            var bookingGroups = await db.Bookings
                .AsNoTracking()
                .GroupBy(b => new { b.EventId, b.Status })
                .Select(g => new
                {
                    g.Key.EventId,
                    g.Key.Status,
                    Count = g.Count(),
                    TotalQty = g.Sum(x => x.Quantity)
                })
                .ToListAsync(ct);

            var pendingBookings = 0;
            var confirmedBookings = 0;
            var rejectedBookings = 0;
            var cancelledBookings = 0;
            var totalBookings = 0;
            var confirmedByEvent = new Dictionary<Guid, int>();

            foreach (var g in bookingGroups)
            {
                totalBookings += g.Count;
                switch (g.Status)
                {
                    case BookingStatus.Pending:
                        pendingBookings += g.Count;
                        break;
                    case BookingStatus.Confirmed:
                        confirmedBookings += g.Count;
                        confirmedByEvent[g.EventId] = confirmedByEvent.GetValueOrDefault(g.EventId) + g.TotalQty;
                        break;
                    case BookingStatus.Rejected:
                        rejectedBookings += g.Count;
                        break;
                    case BookingStatus.Cancelled:
                        cancelledBookings += g.Count;
                        break;
                }
            }

            var eventStats = events.Select(e =>
            {
                var allocated = Math.Max(0, e.TotalTickets - e.AvailableTickets);
                var fillRate = e.TotalTickets > 0 ? Math.Round(allocated * 100.0 / e.TotalTickets, 1) : 0.0;
                var confirmedQty = confirmedByEvent.GetValueOrDefault(e.Id, 0);
                var revenue = confirmedQty * e.Price;
                return new EventSalesStatDto(
                    e.Id,
                    e.Title,
                    e.Category,
                    e.TotalTickets,
                    e.AvailableTickets,
                    allocated,
                    fillRate,
                    confirmedQty,
                    revenue,
                    e.IsOpen,
                    e.MaxTicketsPerUser);
            }).ToList();

            var totalCapacity = eventStats.Sum(s => s.TotalTickets);
            var totalAllocated = eventStats.Sum(s => s.AllocatedTickets);
            var overallFillRate = totalCapacity > 0 ? Math.Round(totalAllocated * 100.0 / totalCapacity, 1) : 0.0;

            var topEvents = eventStats
                .OrderByDescending(s => s.EstimatedRevenue)
                .ThenByDescending(s => s.AllocatedTickets)
                .ThenByDescending(s => s.FillRatePercent)
                .Take(5)
                .ToList();

            return Results.Ok(new AdminDashboardDto(
                TotalEstimatedRevenue: eventStats.Sum(s => s.EstimatedRevenue),
                ConfirmedBookingsTickets: eventStats.Sum(s => s.ConfirmedBookingsTickets),
                TotalTicketsAllocated: totalAllocated,
                TotalTicketsCapacity: totalCapacity,
                FillRatePercent: overallFillRate,
                TotalEvents: eventStats.Count,
                OpenEventsCount: eventStats.Count(s => s.IsOpen),
                ClosedEventsCount: eventStats.Count(s => !s.IsOpen),
                TotalBookings: totalBookings,
                PendingBookings: pendingBookings,
                ConfirmedBookings: confirmedBookings,
                RejectedBookings: rejectedBookings,
                CancelledBookings: cancelledBookings,
                TopEvents: topEvents));
        })
        .WithName("GetAdminDashboard")
        .WithSummary("Thống kê doanh thu ước tính, tỉ lệ lấp đầy và trạng thái đơn cho trang quản trị")
        .Produces<AdminDashboardDto>(StatusCodes.Status200OK);

        group.MapGet("/events", async (
            TicketingDbContext db,
            string? search,
            string? category,
            bool? isOpen,
            CancellationToken ct) =>
        {
            var query = db.Events.AsNoTracking().AsQueryable();

            if (!string.IsNullOrWhiteSpace(search))
            {
                var keyword = search.Trim().ToLower();
                query = query.Where(e =>
                    e.Title.ToLower().Contains(keyword) ||
                    e.Venue.ToLower().Contains(keyword) ||
                    e.Category.ToLower().Contains(keyword));
            }

            if (!string.IsNullOrWhiteSpace(category))
            {
                var cat = category.Trim().ToLower();
                query = query.Where(e => e.Category.ToLower() == cat);
            }

            if (isOpen.HasValue)
            {
                query = query.Where(e => e.IsOpen == isOpen.Value);
            }

            var events = await query
                .OrderBy(e => e.EventDate)
                .ToListAsync(ct);

            return Results.Ok(events.Select(e => e.ToDetailDto()).ToList());
        })
        .WithName("GetAdminEvents")
        .WithSummary("Lấy danh sách sự kiện đầy đủ kèm mô tả và trạng thái mở/đóng bán cho trang quản trị")
        .Produces<List<EventDetailDto>>(StatusCodes.Status200OK);

        group.MapPost("/events", async (
            UpsertEventRequest req,
            TicketingDbContext db,
            CancellationToken ct) =>
        {
            var validation = ValidateUpsertRequest(req);
            if (!validation.IsValid)
            {
                return Results.BadRequest(new { error = validation.ErrorMessage });
            }

            var ev = new Event
            {
                Id = Guid.NewGuid(),
                Title = req.Title.Trim(),
                Venue = req.Venue.Trim(),
                EventDate = req.EventDate,
                Category = req.Category.Trim(),
                Description = (req.Description ?? string.Empty).Trim(),
                TotalTickets = req.TotalTickets,
                AvailableTickets = req.TotalTickets,
                Price = req.Price,
                ImageUrl = validation.ResolvedImageUrl,
                IsOpen = req.IsOpen,
                MaxTicketsPerUser = req.MaxTicketsPerUser,
                CreatedAt = DateTimeOffset.UtcNow
            };

            db.Events.Add(ev);
            await db.SaveChangesAsync(ct);

            return Results.Created($"/events/{ev.Id}", ev.ToDetailDto());
        })
        .WithName("CreateAdminEvent")
        .WithSummary("Tạo sự kiện mới từ trang quản trị")
        .Produces<EventDetailDto>(StatusCodes.Status201Created)
        .Produces(StatusCodes.Status400BadRequest);

        group.MapPut("/events/{id:guid}", async (
            Guid id,
            UpsertEventRequest req,
            TicketingDbContext db,
            IHubContext<TicketHub> hub,
            CancellationToken ct) =>
        {
            var validation = ValidateUpsertRequest(req);
            if (!validation.IsValid)
            {
                return Results.BadRequest(new { error = validation.ErrorMessage });
            }

            const int maxAttempts = 3;
            for (var attempt = 1; attempt <= maxAttempts; attempt++)
            {
                var ev = await db.Events.FirstOrDefaultAsync(e => e.Id == id, ct);
                if (ev is null)
                {
                    return Results.NotFound(new { error = $"Không tìm thấy sự kiện với ID '{id}'." });
                }

                var allocatedTickets = Math.Max(0, ev.TotalTickets - ev.AvailableTickets);
                if (req.TotalTickets < allocatedTickets)
                {
                    return Results.BadRequest(new
                    {
                        error = $"Tổng số vé ({req.TotalTickets}) không được nhỏ hơn số vé đã bán/đang giữ ({allocatedTickets})."
                    });
                }

                ev.Title = req.Title.Trim();
                ev.Venue = req.Venue.Trim();
                ev.EventDate = req.EventDate;
                ev.Category = req.Category.Trim();
                ev.Description = (req.Description ?? string.Empty).Trim();
                ev.TotalTickets = req.TotalTickets;
                ev.AvailableTickets = req.TotalTickets - allocatedTickets;
                ev.Price = req.Price;
                ev.ImageUrl = validation.ResolvedImageUrl;
                ev.IsOpen = req.IsOpen;
                ev.MaxTicketsPerUser = req.MaxTicketsPerUser;

                try
                {
                    await db.SaveChangesAsync(ct);
                    await BroadcastEventStateAsync(hub, ev, ct);
                    return Results.Ok(ev.ToDetailDto());
                }
                catch (DbUpdateConcurrencyException) when (attempt < maxAttempts)
                {
                    db.ChangeTracker.Clear();
                }
                catch (DbUpdateConcurrencyException)
                {
                    return Results.Conflict(new
                    {
                        error = "Sự kiện vừa thay đổi số vé đồng thời bởi giao dịch khác. Vui lòng thử lưu lại."
                    });
                }
            }

            return Results.Conflict(new { error = "Không thể cập nhật sự kiện do xung đột đồng thời." });
        })
        .WithName("UpdateAdminEvent")
        .WithSummary("Cập nhật thông tin sự kiện và phát tín hiệu đồng bộ realtime")
        .Produces<EventDetailDto>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status400BadRequest)
        .Produces(StatusCodes.Status404NotFound)
        .Produces(StatusCodes.Status409Conflict);

        group.MapPatch("/events/{id:guid}/toggle-open", async (
            Guid id,
            TicketingDbContext db,
            IHubContext<TicketHub> hub,
            CancellationToken ct) =>
        {
            Event? ev;
            if (db.Database.IsRelational())
            {
                var updatedCount = await db.Events
                    .Where(e => e.Id == id)
                    .ExecuteUpdateAsync(s => s.SetProperty(e => e.IsOpen, e => !e.IsOpen), ct);

                if (updatedCount == 0)
                {
                    return Results.NotFound(new { error = $"Không tìm thấy sự kiện với ID '{id}'." });
                }

                ev = await db.Events.AsNoTracking().FirstOrDefaultAsync(e => e.Id == id, ct);
                if (ev is null)
                {
                    return Results.NotFound(new { error = $"Không tìm thấy sự kiện với ID '{id}'." });
                }
            }
            else
            {
                ev = await db.Events.FirstOrDefaultAsync(e => e.Id == id, ct);
                if (ev is null)
                {
                    return Results.NotFound(new { error = $"Không tìm thấy sự kiện với ID '{id}'." });
                }

                ev.IsOpen = !ev.IsOpen;
                await db.SaveChangesAsync(ct);
            }

            await hub.Clients.All.SendAsync("EventSaleStatusUpdated", ev.Id, ev.IsOpen, ct);
            await hub.Clients.All.SendAsync("EventPolicyUpdated", ev.Id, ev.IsOpen, ev.MaxTicketsPerUser, ct);
            return Results.Ok(ev.ToDetailDto());
        })
        .WithName("ToggleAdminEventOpen")
        .WithSummary("Đóng hoặc mở bán vé sự kiện tức thời")
        .Produces<EventDetailDto>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status404NotFound);

        group.MapPatch("/events/{id:guid}/purchase-limit", async (
            Guid id,
            UpdatePurchaseLimitRequest req,
            TicketingDbContext db,
            IHubContext<TicketHub> hub,
            CancellationToken ct) =>
        {
            if (req.MaxTicketsPerUser is < 0 or > 50)
            {
                return Results.BadRequest(new
                {
                    error = "Giới hạn vé mỗi tài khoản phải từ 0 đến 50 (0 = khóa mua mới)."
                });
            }

            Event? ev;
            if (db.Database.IsRelational())
            {
                var updatedCount = await db.Events
                    .Where(e => e.Id == id)
                    .ExecuteUpdateAsync(s => s.SetProperty(e => e.MaxTicketsPerUser, req.MaxTicketsPerUser), ct);

                if (updatedCount == 0)
                {
                    return Results.NotFound(new { error = $"Không tìm thấy sự kiện với ID '{id}'." });
                }

                ev = await db.Events.AsNoTracking().FirstOrDefaultAsync(e => e.Id == id, ct);
                if (ev is null)
                {
                    return Results.NotFound(new { error = $"Không tìm thấy sự kiện với ID '{id}'." });
                }
            }
            else
            {
                ev = await db.Events.FirstOrDefaultAsync(e => e.Id == id, ct);
                if (ev is null)
                {
                    return Results.NotFound(new { error = $"Không tìm thấy sự kiện với ID '{id}'." });
                }

                ev.MaxTicketsPerUser = req.MaxTicketsPerUser;
                await db.SaveChangesAsync(ct);
            }

            await hub.Clients.All.SendAsync("EventPolicyUpdated", ev.Id, ev.IsOpen, ev.MaxTicketsPerUser, ct);
            return Results.Ok(ev.ToDetailDto());
        })
        .WithName("UpdateAdminEventPurchaseLimit")
        .WithSummary("Chỉnh hạn mức vé tối đa mỗi khách hàng cho sự kiện (0 = khóa mua mới)")
        .Produces<EventDetailDto>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status400BadRequest)
        .Produces(StatusCodes.Status404NotFound);

        group.MapGet("/users", async (
            TicketingDbContext db,
            CancellationToken ct) =>
        {
            var users = await db.Users
                .AsNoTracking()
                .OrderByDescending(u => u.CreatedAt)
                .ThenBy(u => u.FullName)
                .ToListAsync(ct);

            var bookingCounts = await db.Bookings
                .AsNoTracking()
                .GroupBy(b => b.UserId)
                .Select(g => new { UserId = g.Key, Count = g.Count() })
                .ToDictionaryAsync(x => x.UserId, x => x.Count, ct);

            var adminRoleIds = await db.Roles
                .AsNoTracking()
                .Where(r => r.NormalizedName == UserRoles.Admin.ToUpperInvariant())
                .Select(r => r.Id)
                .ToListAsync(ct);

            var adminUserIds = (await db.UserRoles
                .AsNoTracking()
                .Where(ur => adminRoleIds.Contains(ur.RoleId))
                .Select(ur => ur.UserId)
                .ToListAsync(ct))
                .ToHashSet();

            var result = users.Select(u =>
            {
                var role = adminUserIds.Contains(u.Id) ? UserRoles.Admin : UserRoles.Customer;
                return u.ToAdminUserDto(role, bookingCounts.GetValueOrDefault(u.Id, 0));
            }).ToList();

            return Results.Ok(result);
        })
        .WithName("GetAdminUsers")
        .WithSummary("Lấy danh sách tài khoản, vai trò, trạng thái khóa và số đơn đã đặt")
        .Produces<List<AdminUserDto>>(StatusCodes.Status200OK);

        group.MapPatch("/users/{id:guid}/toggle-lock", async (
            Guid id,
            HttpContext httpContext,
            TicketingDbContext db,
            UserManager<User> userManager,
            CancellationToken ct) =>
        {
            var currentAdminId = httpContext.User.GetUserId();
            if (currentAdminId == id)
            {
                return Results.BadRequest(new { error = "Không thể tự khóa chính tài khoản quản trị đang đăng nhập." });
            }

            var user = await userManager.FindByIdAsync(id.ToString());
            if (user is null)
            {
                return Results.NotFound(new { error = $"Không tìm thấy người dùng với ID '{id}'." });
            }

            var currentlyLocked = await userManager.IsLockedOutAsync(user);
            if (!user.LockoutEnabled)
            {
                await userManager.SetLockoutEnabledAsync(user, true);
            }

            await userManager.SetLockoutEndDateAsync(
                user,
                currentlyLocked ? null : DateTimeOffset.UtcNow.AddYears(100));

            await userManager.ResetAccessFailedCountAsync(user);
            await userManager.UpdateSecurityStampAsync(user);

            var roles = await userManager.GetRolesAsync(user);
            var role = roles.Contains(UserRoles.Admin, StringComparer.OrdinalIgnoreCase)
                ? UserRoles.Admin
                : UserRoles.Customer;
            var count = await db.Bookings.AsNoTracking().CountAsync(b => b.UserId == user.Id, ct);

            return Results.Ok(user.ToAdminUserDto(role, count));
        })
        .WithName("ToggleAdminUserLock")
        .WithSummary("Khóa hoặc mở khóa tài khoản người dùng (thu hồi JWT ngay lập tức)")
        .Produces<AdminUserDto>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status400BadRequest)
        .Produces(StatusCodes.Status404NotFound);

        group.MapPut("/users/{id:guid}/role", async (
            Guid id,
            UpdateUserRoleRequest req,
            HttpContext httpContext,
            TicketingDbContext db,
            UserManager<User> userManager,
            RoleManager<IdentityRole<Guid>> roleManager,
            CancellationToken ct) =>
        {
            var targetRole = req.Role?.Trim();
            string normalizedRole;
            if (string.Equals(targetRole, UserRoles.Admin, StringComparison.OrdinalIgnoreCase))
            {
                normalizedRole = UserRoles.Admin;
            }
            else if (string.Equals(targetRole, UserRoles.Customer, StringComparison.OrdinalIgnoreCase))
            {
                normalizedRole = UserRoles.Customer;
            }
            else
            {
                return Results.BadRequest(new { error = "Vai trò chỉ chấp nhận 'Admin' hoặc 'Customer'." });
            }

            var currentAdminId = httpContext.User.GetUserId();
            if (currentAdminId == id && normalizedRole != UserRoles.Admin)
            {
                return Results.BadRequest(new { error = "Không thể tự hạ quyền quản trị của chính mình." });
            }

            var user = await userManager.FindByIdAsync(id.ToString());
            if (user is null)
            {
                return Results.NotFound(new { error = $"Không tìm thấy người dùng với ID '{id}'." });
            }

            if (!await roleManager.RoleExistsAsync(normalizedRole))
            {
                await roleManager.CreateAsync(new IdentityRole<Guid>(normalizedRole));
            }

            var existingRoles = await userManager.GetRolesAsync(user);
            if (existingRoles.Count > 0)
            {
                await userManager.RemoveFromRolesAsync(user, existingRoles);
            }

            await userManager.AddToRoleAsync(user, normalizedRole);
            await userManager.UpdateSecurityStampAsync(user);

            var count = await db.Bookings.AsNoTracking().CountAsync(b => b.UserId == user.Id, ct);
            return Results.Ok(user.ToAdminUserDto(normalizedRole, count));
        })
        .WithName("UpdateAdminUserRole")
        .WithSummary("Đổi vai trò tài khoản (Customer <-> Admin) và thu hồi JWT cũ")
        .Produces<AdminUserDto>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status400BadRequest)
        .Produces(StatusCodes.Status404NotFound);

        group.MapGet("/bookings", async (
            TicketingDbContext db,
            string? status,
            Guid? eventId,
            string? search,
            int? take,
            CancellationToken ct) =>
        {
            var limit = Math.Clamp(take ?? 200, 1, 1000);
            var rows = await BuildBookingsQuery(db, status, eventId, search)
                .OrderByDescending(b => b.RequestedAt)
                .Take(limit)
                .ToListAsync(ct);

            return Results.Ok(rows.Select(b => b.ToDetailDto(includeQrDetails: false)).ToList());
        })
        .WithName("GetAdminBookings")
        .WithSummary("Tra cứu danh sách đơn đặt vé toàn hệ thống theo trạng thái, sự kiện hoặc từ khóa")
        .Produces<List<BookingDetailDto>>(StatusCodes.Status200OK);

        group.MapGet("/bookings/export", async (
            TicketingDbContext db,
            string? status,
            Guid? eventId,
            string? search,
            CancellationToken ct) =>
        {
            var rows = await BuildBookingsQuery(db, status, eventId, search)
                .OrderByDescending(b => b.RequestedAt)
                .Take(5000)
                .ToListAsync(ct);

            var sb = new StringBuilder();
            sb.AppendLine("BookingId,CorrelationId,EventTitle,Venue,Category,UserFullName,UserEmail,Quantity,UnitPrice,TotalAmount,Status,RejectionReason,RequestedAt,PaidAt,ProcessedAt");

            foreach (var b in rows)
            {
                var unitPrice = b.Event?.Price ?? 0m;
                var totalAmount = b.TotalAmount > 0m ? b.TotalAmount : unitPrice * b.Quantity;
                var row = new[]
                {
                    EscapeCsv(b.Id.ToString()),
                    EscapeCsv(b.CorrelationId),
                    EscapeCsv(b.Event?.Title ?? string.Empty),
                    EscapeCsv(b.Event?.Venue ?? string.Empty),
                    EscapeCsv(b.Event?.Category ?? string.Empty),
                    EscapeCsv(b.User?.FullName ?? string.Empty),
                    EscapeCsv(b.User?.Email ?? string.Empty),
                    b.Quantity.ToString(CultureInfo.InvariantCulture),
                    unitPrice.ToString("F0", CultureInfo.InvariantCulture),
                    totalAmount.ToString("F0", CultureInfo.InvariantCulture),
                    EscapeCsv(b.Status.ToString()),
                    EscapeCsv(b.RejectionReason ?? string.Empty),
                    EscapeCsv(b.RequestedAt.ToString("O", CultureInfo.InvariantCulture)),
                    EscapeCsv(b.PaidAt?.ToString("O", CultureInfo.InvariantCulture) ?? string.Empty),
                    EscapeCsv(b.ProcessedAt?.ToString("O", CultureInfo.InvariantCulture) ?? string.Empty)
                };
                sb.AppendLine(string.Join(',', row));
            }

            var preamble = Encoding.UTF8.GetPreamble();
            var contentBytes = Encoding.UTF8.GetBytes(sb.ToString());
            var payload = new byte[preamble.Length + contentBytes.Length];
            Buffer.BlockCopy(preamble, 0, payload, 0, preamble.Length);
            Buffer.BlockCopy(contentBytes, 0, payload, preamble.Length, contentBytes.Length);

            var fileName = $"bookings-export-{DateTimeOffset.UtcNow:yyyyMMdd-HHmmss}.csv";
            return Results.File(payload, "text/csv; charset=utf-8", fileName);
        })
        .WithName("ExportAdminBookingsCsv")
        .WithSummary("Xuất báo cáo đơn đặt vé ra CSV (UTF-8 BOM, chống CSV Injection)")
        .Produces(StatusCodes.Status200OK);

        return app;
    }

    private static IQueryable<Booking> BuildBookingsQuery(
        TicketingDbContext db,
        string? status,
        Guid? eventId,
        string? search)
    {
        var query = db.Bookings
            .AsNoTracking()
            .Include(b => b.Event)
            .Include(b => b.User)
            .Include(b => b.TicketPasses)
            .AsQueryable();

        if (!string.IsNullOrWhiteSpace(status) &&
            Enum.TryParse<BookingStatus>(status.Trim(), ignoreCase: true, out var parsedStatus))
        {
            query = query.Where(b => b.Status == parsedStatus);
        }

        if (eventId.HasValue && eventId.Value != Guid.Empty)
        {
            query = query.Where(b => b.EventId == eventId.Value);
        }

        if (!string.IsNullOrWhiteSpace(search))
        {
            var keyword = search.Trim().ToLower();
            query = query.Where(b =>
                b.CorrelationId.ToLower().Contains(keyword) ||
                b.Id.ToString().ToLower().Contains(keyword) ||
                (b.User != null && (b.User.FullName.ToLower().Contains(keyword) || (b.User.Email ?? string.Empty).ToLower().Contains(keyword))) ||
                (b.Event != null && b.Event.Title.ToLower().Contains(keyword)));
        }

        return query;
    }

    private static async Task BroadcastEventStateAsync(IHubContext<TicketHub> hub, Event ev, CancellationToken ct)
    {
        await hub.Clients.All.SendAsync("InventoryUpdated", ev.Id, ev.AvailableTickets, ev.TotalTickets, ct);
        await hub.Clients.All.SendAsync("EventSaleStatusUpdated", ev.Id, ev.IsOpen, ct);
        await hub.Clients.All.SendAsync("EventPolicyUpdated", ev.Id, ev.IsOpen, ev.MaxTicketsPerUser, ct);
    }

    private static (bool IsValid, string? ErrorMessage, string ResolvedImageUrl) ValidateUpsertRequest(UpsertEventRequest req)
    {
        if (string.IsNullOrWhiteSpace(req.Title) || req.Title.Trim().Length > 200)
        {
            return (false, "Tên sự kiện không được để trống và tối đa 200 ký tự.", string.Empty);
        }

        if (string.IsNullOrWhiteSpace(req.Venue) || req.Venue.Trim().Length > 200)
        {
            return (false, "Địa điểm tổ chức không được để trống và tối đa 200 ký tự.", string.Empty);
        }

        if (string.IsNullOrWhiteSpace(req.Category) || req.Category.Trim().Length > 100)
        {
            return (false, "Thể loại sự kiện không được để trống và tối đa 100 ký tự.", string.Empty);
        }

        if ((req.Description ?? string.Empty).Trim().Length > 1000)
        {
            return (false, "Mô tả sự kiện tối đa 1.000 ký tự.", string.Empty);
        }

        if (req.EventDate == default || req.EventDate.Year is < 1900 or > 2100)
        {
            return (false, "Thời gian diễn ra sự kiện phải trong giai đoạn 1900–2100.", string.Empty);
        }

        if (req.TotalTickets is < 1 or > 1_000_000)
        {
            return (false, "Tổng số vé phải nằm trong khoảng từ 1 đến 1.000.000.", string.Empty);
        }

        if (req.Price is < 0 or > 1_000_000_000m)
        {
            return (false, "Giá vé phải nằm trong khoảng từ 0 đến 1.000.000.000 VNĐ.", string.Empty);
        }

        if (req.MaxTicketsPerUser is < 0 or > 50)
        {
            return (false, "Số vé tối đa mỗi tài khoản phải từ 0 đến 50 (0 = khóa mua mới).", string.Empty);
        }

        if (!string.IsNullOrWhiteSpace(req.ImageUrl))
        {
            var normalized = EventImageCatalog.NormalizeSafeUrl(req.ImageUrl);
            if (normalized is null)
            {
                return (false, "Đường dẫn ảnh phải bắt đầu bằng '/', 'https://', hoặc 'http://'.", string.Empty);
            }

            if (normalized.Length > 500)
            {
                return (false, "Đường dẫn ảnh tối đa 500 ký tự.", string.Empty);
            }

            return (true, null, normalized);
        }

        var fallback = EventImageCatalog.ResolveFallbackUrl(null, req.Category);
        return (true, null, fallback);
    }

    private static string EscapeCsv(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return "\"\"";
        }

        var trimmed = value.TrimStart();
        var needsNeutralize =
            (trimmed.Length > 0 && trimmed[0] is '=' or '+' or '-' or '@') ||
            value[0] is '\t' or '\r';

        var safe = needsNeutralize ? "'" + value : value;
        return $"\"{safe.Replace("\"", "\"\"")}\"";
    }
}
