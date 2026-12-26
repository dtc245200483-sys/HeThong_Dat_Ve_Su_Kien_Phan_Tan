using System.ComponentModel.DataAnnotations;
using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Ticket.Client.Services;
using Ticket.Shared.DTOs;
using Ticket.Shared.Messaging;

namespace Ticket.Client.Pages.AdminPanel;

public class IndexModel(TicketApiClient apiClient) : PageModel
{
    public AdminDashboardDto? Dashboard { get; private set; }
    public List<EventSummaryDto> Events { get; private set; } = [];
    public List<EventSummaryDto> AllEventChoices { get; private set; } = [];
    public List<BookingDetailDto> Bookings { get; private set; } = [];
    public string? ConnectionWarning { get; private set; }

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

    public async Task OnGetAsync(CancellationToken ct)
    {
        await LoadAdminDataAsync(ct);
    }

    public async Task<IActionResult> OnGetEventJsonAsync(Guid id, CancellationToken ct)
    {
        var result = await apiClient.GetEventByIdAsync(id, ct);
        if (!result.IsSuccess || result.Data is null)
        {
            return new JsonResult(new { found = false, description = string.Empty });
        }

        return new JsonResult(new
        {
            found = true,
            description = result.Data.Description
        });
    }

    public async Task<IActionResult> OnPostSaveEventAsync(CancellationToken ct)
    {
        if (!ModelState.IsValid)
        {
            TempData["ErrorMessage"] = "Vui lòng kiểm tra đầy đủ thông tin bắt buộc của sự kiện.";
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
            IsOpen: EventForm.IsOpen);

        if (!EventForm.Id.HasValue || EventForm.Id == Guid.Empty)
        {
            var createResult = await apiClient.CreateAdminEventAsync(request, ct);
            if (!createResult.IsSuccess || createResult.Data is null)
            {
                TempData["ErrorMessage"] = createResult.ErrorMessage ?? "Không thể tạo sự kiện mới.";
                return RedirectToAdmin();
            }

            TempData["SuccessMessage"] = $"Đã tạo sự kiện \"{createResult.Data.Title}\" thành công.";
            return RedirectToAdmin();
        }

        var updateResult = await apiClient.UpdateAdminEventAsync(EventForm.Id.Value, request, ct);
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
        if (!result.IsSuccess || result.Data is null)
        {
            TempData["ErrorMessage"] = result.ErrorMessage ?? "Không thể đổi trạng thái mở/đóng bán vé.";
            return RedirectToAdmin();
        }

        var statusVerb = result.Data.IsOpen ? "MỞ BÁN" : "TẠM ĐÓNG BÁN";
        TempData["SuccessMessage"] = $"Đã chuyển sự kiện \"{result.Data.Title}\" sang trạng thái {statusVerb}.";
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

    private async Task LoadAdminDataAsync(CancellationToken ct)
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

        await Task.WhenAll(dashTask, eventsTask, allEventsTask, bookingsTask);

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
    [MaxLength(300)]
    public string Venue { get; set; } = string.Empty;

    public DateTime EventDateLocal { get; set; } = DateTime.Today.AddDays(30).AddHours(19);

    [Required]
    [MaxLength(100)]
    public string Category { get; set; } = "Âm nhạc";

    [MaxLength(2000)]
    public string? Description { get; set; }

    [Range(1, 1_000_000)]
    public int TotalTickets { get; set; } = 50;

    [Range(0, 1_000_000_000)]
    public decimal Price { get; set; } = 150_000m;

    [MaxLength(500)]
    public string? ImageUrl { get; set; }

    public bool IsOpen { get; set; } = true;
}
