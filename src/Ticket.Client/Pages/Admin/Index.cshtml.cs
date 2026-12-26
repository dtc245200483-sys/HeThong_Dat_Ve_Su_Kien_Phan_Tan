using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Net;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Ticket.Client.Services;
using Ticket.Shared.DTOs;
using Ticket.Shared.Messaging;

namespace Ticket.Client.Pages.AdminPanel;

[Authorize(Roles = UserRoles.Admin)]
public class IndexModel(TicketApiClient apiClient) : PageModel
{
    public AdminDashboardDto? Dashboard { get; private set; }
    public List<EventDetailDto> Events { get; private set; } = [];
    public List<EventDetailDto> AllEventChoices { get; private set; } = [];
    public List<BookingDetailDto> Bookings { get; private set; } = [];
    public List<AdminUserDto> Users { get; private set; } = [];
    public List<BookingDetailDto> PaymentIssues { get; private set; } = [];
    public Guid? CurrentAdminId => User.GetCurrentUserId();
    public string? ConnectionWarning { get; private set; }

    [BindProperty]
    public string? CheckInCode { get; set; }

    [BindProperty(SupportsGet = true)]
    public string? EventSearch { get; set; }

    [BindProperty(SupportsGet = true)]
    public string? BookingStatus { get; set; }

    [BindProperty(SupportsGet = true)]
    public Guid? BookingEventId { get; set; }

    [BindProperty(SupportsGet = true)]
    public string? BookingSearch { get; set; }

    [BindProperty]
    public EventFormInput EventForm { get; set; } = new();

    public async Task<IActionResult> OnGetAsync(CancellationToken ct)
    {
        var authStatus = await LoadAdminDataAsync(ct);
        var authRedirect = await AuthSessionHelper.HandleAuthFailureAsync(
            this,
            authStatus,
            Url.Page("/Admin/Index", new { EventSearch, BookingStatus, BookingEventId, BookingSearch }),
            handleForbidden: true);
        if (authRedirect is not null)
        {
            return authRedirect;
        }

        return Page();
    }

    public async Task<IActionResult> OnPostSaveEventAsync(CancellationToken ct)
    {
        if (!ModelState.IsValid)
        {
            TempData["ErrorMessage"] = "Vui lòng kiểm tra đầy đủ thông tin bắt buộc của sự kiện.";
            return RedirectToAdmin();
        }

        if (EventForm.EventDateLocal.Year is < 1900 or > 2100)
        {
            TempData["ErrorMessage"] = "Thời gian diễn ra sự kiện phải trong giai đoạn 1900–2100.";
            return RedirectToAdmin();
        }

        var vnOffset = TimeSpan.FromHours(7);
        var eventDateOffset = new DateTimeOffset(
            DateTime.SpecifyKind(EventForm.EventDateLocal, DateTimeKind.Unspecified),
            vnOffset);

        var request = new UpsertEventRequest(
            Title: EventForm.Title.Trim(),
            Venue: EventForm.Venue.Trim(),
            EventDate: eventDateOffset,
            Category: EventForm.Category.Trim(),
            Description: (EventForm.Description ?? string.Empty).Trim(),
            TotalTickets: EventForm.TotalTickets,
            Price: EventForm.Price,
            ImageUrl: string.IsNullOrWhiteSpace(EventForm.ImageUrl) ? null : EventForm.ImageUrl.Trim(),
            IsOpen: EventForm.IsOpen,
            MaxTicketsPerUser: EventForm.MaxTicketsPerUser);

        if (!EventForm.Id.HasValue || EventForm.Id == Guid.Empty)
        {
            var createResult = await apiClient.CreateAdminEventAsync(request, ct);
            var createAuth = await AuthSessionHelper.HandleAuthFailureAsync(this, createResult.StatusCode, Url.Page("/Admin/Index"), handleForbidden: true);
            if (createAuth is not null) return createAuth;

            if (!createResult.IsSuccess || createResult.Data is null)
            {
                TempData["ErrorMessage"] = createResult.ErrorMessage ?? "Không thể tạo sự kiện mới.";
                return RedirectToAdmin();
            }

            TempData["SuccessMessage"] = $"Đã tạo sự kiện \"{createResult.Data.Title}\" thành công.";
            return RedirectToAdmin();
        }

        var updateResult = await apiClient.UpdateAdminEventAsync(EventForm.Id.Value, request, ct);
        var updateAuth = await AuthSessionHelper.HandleAuthFailureAsync(this, updateResult.StatusCode, Url.Page("/Admin/Index"), handleForbidden: true);
        if (updateAuth is not null) return updateAuth;

        if (!updateResult.IsSuccess || updateResult.Data is null)
        {
            TempData["ErrorMessage"] = updateResult.ErrorMessage ?? "Không thể cập nhật thông tin sự kiện.";
            return RedirectToAdmin();
        }

        TempData["SuccessMessage"] = $"Đã cập nhật sự kiện \"{updateResult.Data.Title}\".";
        return RedirectToAdmin();
    }

    public async Task<IActionResult> OnPostToggleOpenAsync(Guid id, CancellationToken ct)
    {
        var result = await apiClient.ToggleAdminEventOpenAsync(id, ct);
        var authRedirect = await AuthSessionHelper.HandleAuthFailureAsync(this, result.StatusCode, Url.Page("/Admin/Index"), handleForbidden: true);
        if (authRedirect is not null) return authRedirect;

        if (!result.IsSuccess || result.Data is null)
        {
            TempData["ErrorMessage"] = result.ErrorMessage ?? "Không thể đổi trạng thái mở/đóng bán vé.";
            return RedirectToAdmin();
        }

        var statusVerb = result.Data.IsOpen ? "MỞ BÁN" : "TẠM ĐÓNG BÁN";
        TempData["SuccessMessage"] = $"Đã chuyển sự kiện \"{result.Data.Title}\" sang trạng thái {statusVerb}.";
        return RedirectToAdmin();
    }

    public async Task<IActionResult> OnPostUpdatePurchaseLimitAsync(Guid id, int? maxTicketsPerUser, CancellationToken ct)
    {
        if (ModelState.GetFieldValidationState(nameof(maxTicketsPerUser)) == ModelValidationState.Invalid ||
            !maxTicketsPerUser.HasValue ||
            maxTicketsPerUser.Value is < 0 or > 50)
        {
            TempData["ErrorMessage"] = "Giới hạn vé mỗi tài khoản phải nằm trong khoảng 0 đến 50 (0 = khóa mua mới).";
            return RedirectToAdmin();
        }

        var result = await apiClient.UpdateAdminEventPurchaseLimitAsync(id, maxTicketsPerUser.Value, ct);
        var authRedirect = await AuthSessionHelper.HandleAuthFailureAsync(this, result.StatusCode, Url.Page("/Admin/Index"), handleForbidden: true);
        if (authRedirect is not null) return authRedirect;

        if (!result.IsSuccess || result.Data is null)
        {
            TempData["ErrorMessage"] = result.ErrorMessage ?? "Không thể cập nhật hạn mức vé cho sự kiện.";
            return RedirectToAdmin();
        }

        TempData["SuccessMessage"] = result.Data.MaxTicketsPerUser == 0
            ? $"Đã khóa quyền mua mới cho sự kiện \"{result.Data.Title}\"."
            : $"Đã cập nhật giới hạn tối đa {result.Data.MaxTicketsPerUser} vé/tài khoản cho \"{result.Data.Title}\".";
        return RedirectToAdmin();
    }

    public async Task<IActionResult> OnPostToggleUserLockAsync(Guid id, CancellationToken ct)
    {
        var result = await apiClient.ToggleAdminUserLockAsync(id, ct);
        var authRedirect = await AuthSessionHelper.HandleAuthFailureAsync(this, result.StatusCode, Url.Page("/Admin/Index"), handleForbidden: true);
        if (authRedirect is not null) return authRedirect;

        if (!result.IsSuccess || result.Data is null)
        {
            TempData["ErrorMessage"] = result.ErrorMessage ?? "Không thể cập nhật trạng thái khóa tài khoản.";
            return RedirectToAdmin();
        }

        TempData["SuccessMessage"] = result.Data.IsLocked
            ? $"Đã khóa tài khoản {result.Data.Email}."
            : $"Đã mở khóa tài khoản {result.Data.Email}.";
        return RedirectToAdmin();
    }

    public async Task<IActionResult> OnPostChangeUserRoleAsync(Guid id, string role, CancellationToken ct)
    {
        var result = await apiClient.UpdateAdminUserRoleAsync(id, role, ct);
        var authRedirect = await AuthSessionHelper.HandleAuthFailureAsync(this, result.StatusCode, Url.Page("/Admin/Index"), handleForbidden: true);
        if (authRedirect is not null) return authRedirect;

        if (!result.IsSuccess || result.Data is null)
        {
            TempData["ErrorMessage"] = result.ErrorMessage ?? "Không thể thay đổi vai trò tài khoản.";
            return RedirectToAdmin();
        }

        TempData["SuccessMessage"] = $"Đã chuyển vai trò của {result.Data.Email} thành {result.Data.Role}.";
        return RedirectToAdmin();
    }

    public async Task<IActionResult> OnPostCheckInTicketAsync(CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(CheckInCode))
        {
            TempData["CheckInError"] = "Vui lòng nhập hoặc quét mã vé điện tử (VD: TK-8F3K2A9P4M).";
            return RedirectToAdmin();
        }

        var result = await apiClient.CheckInAdminTicketAsync(CheckInCode.Trim(), ct);
        var authRedirect = await AuthSessionHelper.HandleAuthFailureAsync(this, result.StatusCode, Url.Page("/Admin/Index"), handleForbidden: true);
        if (authRedirect is not null) return authRedirect;

        if (!result.IsSuccess || result.Data is null)
        {
            TempData["CheckInError"] = result.ErrorMessage ?? "Soát vé thất bại.";
            TempData["ErrorMessage"] = result.ErrorMessage ?? "Soát vé thất bại.";
            return RedirectToAdmin();
        }

        var data = result.Data;
        var vnTime = data.CheckedInAt.ToOffset(TimeSpan.FromHours(7));
        var msg = $"HỢP LỆ · Vé #{data.TicketIndex}/{data.TotalQuantityInBooking} ({data.TicketCode}) · Khách: {data.AttendeeName} ({data.AttendeeEmail}) · Sự kiện: {data.EventTitle} · Soát lúc {vnTime:HH:mm:ss dd/MM/yyyy}.";
        TempData["CheckInSuccess"] = msg;
        TempData["SuccessMessage"] = data.Message;
        return RedirectToAdmin();
    }

    public async Task<IActionResult> OnPostResolveRefundAsync(Guid id, string? resolvedNote, CancellationToken ct)
    {
        var result = await apiClient.ResolveAdminRefundAsync(id, resolvedNote, ct);
        var authRedirect = await AuthSessionHelper.HandleAuthFailureAsync(this, result.StatusCode, Url.Page("/Admin/Index"), handleForbidden: true);
        if (authRedirect is not null) return authRedirect;

        if (!result.IsSuccess || result.Data is null)
        {
            TempData["ErrorMessage"] = result.ErrorMessage ?? "Không thể xác nhận hoàn tiền cho đơn này.";
            return RedirectToAdmin();
        }

        TempData["SuccessMessage"] = $"Đã xác nhận đối soát/hoàn tiền xong cho đơn {UiFormatters.ShortId(id.ToString(), 8)}.";
        return RedirectToAdmin();
    }

    public async Task<IActionResult> OnGetExportCsvAsync(
        string? bookingStatus,
        Guid? bookingEventId,
        string? bookingSearch,
        CancellationToken ct)
    {
        var export = await apiClient.ExportAdminBookingsCsvAsync(
            status: bookingStatus,
            eventId: bookingEventId,
            search: bookingSearch,
            ct: ct);

        var authRedirect = await AuthSessionHelper.HandleAuthFailureAsync(this, export.StatusCode, Url.Page("/Admin/Index"), handleForbidden: true);
        if (authRedirect is not null) return authRedirect;

        if (!export.IsSuccess || export.Bytes is null)
        {
            TempData["ErrorMessage"] = export.ErrorMessage ?? "Không thể xuất báo cáo CSV.";
            return RedirectToPage(new
            {
                EventSearch,
                BookingStatus = bookingStatus,
                BookingEventId = bookingEventId,
                BookingSearch = bookingSearch
            });
        }

        return File(export.Bytes, "text/csv; charset=utf-8", export.FileName ?? "bookings-export.csv");
    }

    private RedirectToPageResult RedirectToAdmin() => RedirectToPage(new
    {
        EventSearch,
        BookingStatus,
        BookingEventId,
        BookingSearch
    });

    private async Task<HttpStatusCode?> LoadAdminDataAsync(CancellationToken ct)
    {
        var dashTask = apiClient.GetAdminDashboardAsync(ct);
        var eventsTask = apiClient.GetAdminEventsAsync(search: EventSearch, ct: ct);
        var allEventsTask = string.IsNullOrWhiteSpace(EventSearch)
            ? eventsTask
            : apiClient.GetAdminEventsAsync(ct: ct);
        var bookingsTask = apiClient.GetAdminBookingsAsync(
            status: BookingStatus,
            eventId: BookingEventId,
            search: BookingSearch,
            take: 200,
            ct: ct);
        var usersTask = apiClient.GetAdminUsersAsync(ct);
        var issuesTask = apiClient.GetAdminPaymentIssuesAsync(ct);

        await Task.WhenAll(dashTask, eventsTask, allEventsTask, bookingsTask, usersTask, issuesTask);

        var authFailure = new[]
            {
                dashTask.Result.StatusCode,
                eventsTask.Result.StatusCode,
                bookingsTask.Result.StatusCode,
                usersTask.Result.StatusCode,
                issuesTask.Result.StatusCode
            }
            .FirstOrDefault(s => s is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden);

        if (authFailure is not null)
        {
            return authFailure;
        }

        if (dashTask.Result.IsSuccess && dashTask.Result.Data is not null)
        {
            Dashboard = dashTask.Result.Data;
        }
        else
        {
            ConnectionWarning ??= dashTask.Result.ErrorMessage;
        }

        if (eventsTask.Result.IsSuccess && eventsTask.Result.Data is not null)
        {
            Events = eventsTask.Result.Data;
        }
        else
        {
            ConnectionWarning ??= eventsTask.Result.ErrorMessage;
        }

        if (allEventsTask.Result.IsSuccess && allEventsTask.Result.Data is not null)
        {
            AllEventChoices = allEventsTask.Result.Data;
        }

        if (bookingsTask.Result.IsSuccess && bookingsTask.Result.Data is not null)
        {
            Bookings = bookingsTask.Result.Data;
        }
        else
        {
            ConnectionWarning ??= bookingsTask.Result.ErrorMessage;
        }

        if (usersTask.Result.IsSuccess && usersTask.Result.Data is not null)
        {
            Users = usersTask.Result.Data;
        }
        else
        {
            ConnectionWarning ??= usersTask.Result.ErrorMessage;
        }

        if (issuesTask.Result.IsSuccess && issuesTask.Result.Data is not null)
        {
            PaymentIssues = issuesTask.Result.Data;
        }

        return null;
    }

    public static string FormatVndExact(decimal amount) =>
        $"{amount.ToString("N0", CultureInfo.GetCultureInfo("vi-VN"))} đ";

    public static IReadOnlyList<EventImagePreset> ImagePresets => EventImageCatalog.DefaultPresets;
}

public class EventFormInput
{
    public Guid? Id { get; set; }

    [Required]
    [MaxLength(200)]
    public string Title { get; set; } = string.Empty;

    [Required]
    [MaxLength(200)]
    public string Venue { get; set; } = string.Empty;

    public DateTime EventDateLocal { get; set; } = DateTime.Today.AddDays(30).AddHours(19);

    [Required]
    [MaxLength(100)]
    public string Category { get; set; } = "Âm nhạc";

    [MaxLength(1000)]
    public string? Description { get; set; }

    [Range(1, 1_000_000)]
    public int TotalTickets { get; set; } = 50;

    [Range(0, 1_000_000_000)]
    public decimal Price { get; set; } = 150_000m;

    [MaxLength(500)]
    public string? ImageUrl { get; set; }

    public bool IsOpen { get; set; } = true;

    [Range(0, 50)]
    public int MaxTicketsPerUser { get; set; } = 4;
}
