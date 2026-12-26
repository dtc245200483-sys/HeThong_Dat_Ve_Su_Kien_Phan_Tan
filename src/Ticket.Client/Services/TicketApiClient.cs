using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Ticket.Shared.DTOs;

namespace Ticket.Client.Services;

public record ApiResult<T>(bool IsSuccess, T? Data, string? ErrorMessage, HttpStatusCode? StatusCode = null)
{
    public static ApiResult<T> Success(T data, HttpStatusCode statusCode = HttpStatusCode.OK) =>
        new(true, data, null, statusCode);

    public static ApiResult<T> Fail(string errorMessage, HttpStatusCode? statusCode = null) =>
        new(false, default, errorMessage, statusCode);
}

public class TicketApiClient(
    HttpClient httpClient,
    IConfiguration configuration,
    ILogger<TicketApiClient> logger)
{
    public string ApiBaseUrl => httpClient.BaseAddress?.ToString().TrimEnd('/') ?? string.Empty;

    public string PublicApiBaseUrl
    {
        get
        {
            var configured = configuration["TicketApi:PublicBaseUrl"];
            return string.IsNullOrWhiteSpace(configured)
                ? ApiBaseUrl
                : configured.TrimEnd('/');
        }
    }

    public Task<ApiResult<List<EventSummaryDto>>> GetEventsAsync(
        string? search = null,
        string? category = null,
        CancellationToken ct = default)
    {
        var query = new List<string>();
        if (!string.IsNullOrWhiteSpace(search))
        {
            query.Add($"search={Uri.EscapeDataString(search.Trim())}");
        }
        if (!string.IsNullOrWhiteSpace(category))
        {
            query.Add($"category={Uri.EscapeDataString(category.Trim())}");
        }

        var path = query.Count > 0 ? $"events?{string.Join("&", query)}" : "events";
        return SendGetAsync<List<EventSummaryDto>>(path, ct);
    }

    public Task<ApiResult<EventDetailDto>> GetEventByIdAsync(Guid id, CancellationToken ct = default) =>
        SendGetAsync<EventDetailDto>($"events/{id}", ct);

    public Task<ApiResult<Dictionary<Guid, int>>> GetMyEventQuotasAsync(CancellationToken ct = default) =>
        SendGetAsync<Dictionary<Guid, int>>("events/my-quotas", ct);

    public Task<ApiResult<EventUserQuotaDto>> GetMyEventQuotaAsync(Guid id, CancellationToken ct = default) =>
        SendGetAsync<EventUserQuotaDto>($"events/{id}/my-quota", ct);

    public async Task<ApiResult<AuthResponse>> RegisterAsync(RegisterRequest request, CancellationToken ct = default) =>
        await SendPostAsync<RegisterRequest, AuthResponse>("auth/register", request, ct);

    public async Task<ApiResult<AuthResponse>> LoginAsync(LoginRequest request, CancellationToken ct = default) =>
        await SendPostAsync<LoginRequest, AuthResponse>("auth/login", request, ct);

    public async Task<ApiResult<ForgotPasswordResponse>> ForgotPasswordAsync(ForgotPasswordRequest request, CancellationToken ct = default) =>
        await SendPostAsync<ForgotPasswordRequest, ForgotPasswordResponse>("auth/forgot-password", request, ct);

    public async Task<ApiResult<string>> ResetPasswordAsync(ResetPasswordRequest request, CancellationToken ct = default)
    {
        try
        {
            using var response = await httpClient.PostAsJsonAsync("auth/reset-password", request, ct);
            if (response.IsSuccessStatusCode)
            {
                return ApiResult<string>.Success("Đã đặt lại mật khẩu thành công.", response.StatusCode);
            }

            var raw = await response.Content.ReadAsStringAsync(ct);
            return ApiResult<string>.Fail(TryExtractError(raw) ?? $"Lỗi HTTP {(int)response.StatusCode}.", response.StatusCode);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            logger.LogWarning(ex, "Could not reach Ticket.Api at {BaseUrl} for POST /auth/reset-password.", ApiBaseUrl);
            return ApiResult<string>.Fail($"Không kết nối được tới Ticket API ({ApiBaseUrl}).");
        }
    }

    public Task<ApiResult<UserProfileDto>> GetProfileAsync(CancellationToken ct = default) =>
        SendGetAsync<UserProfileDto>("auth/me", ct);

    public async Task<ApiResult<UserProfileDto>> UpdateProfileAsync(UpdateProfileRequest request, CancellationToken ct = default)
    {
        try
        {
            using var response = await httpClient.PutAsJsonAsync("auth/me", request, ct);
            return await ReadResponseAsync<UserProfileDto>(response, ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            logger.LogWarning(ex, "Could not reach Ticket.Api at {BaseUrl} for PUT /auth/me.", ApiBaseUrl);
            return ApiResult<UserProfileDto>.Fail($"Không kết nối được tới Ticket API ({ApiBaseUrl}).");
        }
    }

    public async Task<ApiResult<string>> ChangePasswordAsync(ChangePasswordRequest request, CancellationToken ct = default)
    {
        try
        {
            using var response = await httpClient.PostAsJsonAsync("auth/change-password", request, ct);
            if (response.IsSuccessStatusCode)
            {
                return ApiResult<string>.Success("Đã đổi mật khẩu thành công.", response.StatusCode);
            }

            var raw = await response.Content.ReadAsStringAsync(ct);
            return ApiResult<string>.Fail(TryExtractError(raw) ?? $"Lỗi HTTP {(int)response.StatusCode}.", response.StatusCode);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            logger.LogWarning(ex, "Could not reach Ticket.Api at {BaseUrl} for POST /auth/change-password.", ApiBaseUrl);
            return ApiResult<string>.Fail($"Không kết nối được tới Ticket API ({ApiBaseUrl}).");
        }
    }

    public Task<ApiResult<List<UserSummaryDto>>> GetUsersAsync(CancellationToken ct = default) =>
        SendGetAsync<List<UserSummaryDto>>("users", ct);

    public Task<ApiResult<BookingDetailDto>> GetBookingByIdAsync(Guid id, CancellationToken ct = default) =>
        SendGetAsync<BookingDetailDto>($"bookings/{id}", ct);

    public Task<ApiResult<List<BookingDetailDto>>> GetMyBookingsAsync(
        string? status = null,
        CancellationToken ct = default)
    {
        var path = string.IsNullOrWhiteSpace(status)
            ? "bookings/mine"
            : $"bookings/mine?status={Uri.EscapeDataString(status.Trim())}";
        return SendGetAsync<List<BookingDetailDto>>(path, ct);
    }

    public Task<ApiResult<List<BookingDetailDto>>> GetUserBookingsAsync(
        Guid userId,
        string? status = null,
        CancellationToken ct = default)
    {
        var path = string.IsNullOrWhiteSpace(status)
            ? $"users/{userId}/bookings"
            : $"users/{userId}/bookings?status={Uri.EscapeDataString(status.Trim())}";
        return SendGetAsync<List<BookingDetailDto>>(path, ct);
    }

    public async Task<ApiResult<CreateBookingResponse>> CreateBookingAsync(
        CreateBookingRequest request,
        CancellationToken ct = default)
    {
        try
        {
            using var response = await httpClient.PostAsJsonAsync("bookings", request, ct);
            return await ReadResponseAsync<CreateBookingResponse>(response, ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            logger.LogWarning(ex, "Could not reach Ticket.Api at {BaseUrl} for POST /bookings.", ApiBaseUrl);
            return ApiResult<CreateBookingResponse>.Fail(
                $"Không kết nối được tới Ticket API ({ApiBaseUrl}). Hãy đảm bảo Ticket.Api đang chạy.");
        }
    }

    public async Task<ApiResult<BookingDetailDto>> CancelBookingAsync(Guid id, CancellationToken ct = default)
    {
        try
        {
            using var response = await httpClient.PostAsync($"bookings/{id}/cancel", null, ct);
            return await ReadResponseAsync<BookingDetailDto>(response, ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            logger.LogWarning(ex, "Could not reach Ticket.Api at {BaseUrl} for cancel booking {BookingId}.", ApiBaseUrl, id);
            return ApiResult<BookingDetailDto>.Fail(
                $"Không kết nối được tới Ticket API ({ApiBaseUrl}). Hãy đảm bảo Ticket.Api đang chạy.");
        }
    }

    public async Task<ApiResult<PaymentProcessResponse>> MockPayBookingAsync(
        Guid id,
        MockPaymentRequest? request = null,
        CancellationToken ct = default)
    {
        try
        {
            using var response = await httpClient.PostAsJsonAsync(
                $"bookings/{id}/mock-pay",
                request ?? new MockPaymentRequest(),
                ct);
            return await ReadResponseAsync<PaymentProcessResponse>(response, ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            logger.LogWarning(ex, "Could not reach Ticket.Api at {BaseUrl} for mock-pay booking {BookingId}.", ApiBaseUrl, id);
            return ApiResult<PaymentProcessResponse>.Fail(
                $"Không kết nối được tới Ticket API ({ApiBaseUrl}). Hãy đảm bảo Ticket.Api đang chạy.");
        }
    }

    public async Task<ApiResult<BookingDetailDto>> SubmitBookingRefundInfoAsync(
        Guid id,
        SubmitRefundInfoRequest request,
        CancellationToken ct = default)
    {
        try
        {
            using var response = await httpClient.PostAsJsonAsync(
                $"bookings/{id}/refund-info",
                request,
                ct);
            return await ReadResponseAsync<BookingDetailDto>(response, ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            logger.LogWarning(ex, "Could not reach Ticket.Api at {BaseUrl} for refund-info booking {BookingId}.", ApiBaseUrl, id);
            return ApiResult<BookingDetailDto>.Fail($"Không kết nối được tới Ticket API ({ApiBaseUrl}).");
        }
    }

    public async Task<ApiResult<DismissBookingsResponse>> DismissBookingAsync(Guid id, CancellationToken ct = default)
    {
        try
        {
            using var response = await httpClient.PostAsync($"bookings/{id}/dismiss", null, ct);
            return await ReadResponseAsync<DismissBookingsResponse>(response, ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            logger.LogWarning(ex, "Could not reach Ticket.Api at {BaseUrl} for dismiss booking {BookingId}.", ApiBaseUrl, id);
            return ApiResult<DismissBookingsResponse>.Fail($"Không kết nối được tới Ticket API ({ApiBaseUrl}).");
        }
    }

    public async Task<ApiResult<DismissBookingsResponse>> DismissCompletedBookingsAsync(CancellationToken ct = default)
    {
        try
        {
            using var response = await httpClient.PostAsync("bookings/dismiss-completed", null, ct);
            return await ReadResponseAsync<DismissBookingsResponse>(response, ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            logger.LogWarning(ex, "Could not reach Ticket.Api at {BaseUrl} for dismiss-completed bookings.", ApiBaseUrl);
            return ApiResult<DismissBookingsResponse>.Fail($"Không kết nối được tới Ticket API ({ApiBaseUrl}).");
        }
    }

    public Task<ApiResult<List<BookingDetailDto>>> GetAdminPaymentIssuesAsync(CancellationToken ct = default) =>
        SendGetAsync<List<BookingDetailDto>>("admin/payments/issues", ct);

    public async Task<ApiResult<BookingDetailDto>> ResolveAdminRefundAsync(
        Guid bookingId,
        string? note = null,
        CancellationToken ct = default)
    {
        try
        {
            using var response = await httpClient.PostAsJsonAsync(
                $"admin/bookings/{bookingId}/resolve-refund",
                new ResolveRefundRequest(note),
                ct);
            return await ReadResponseAsync<BookingDetailDto>(response, ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            logger.LogWarning(ex, "Could not reach Ticket.Api at {BaseUrl} for resolve-refund {BookingId}.", ApiBaseUrl, bookingId);
            return ApiResult<BookingDetailDto>.Fail($"Không kết nối được tới Ticket API ({ApiBaseUrl}).");
        }
    }

    public async Task<ApiResult<CheckInTicketResponse>> CheckInAdminTicketAsync(
        string ticketCode,
        CancellationToken ct = default)
    {
        try
        {
            using var response = await httpClient.PostAsJsonAsync(
                "admin/tickets/check-in",
                new CheckInTicketRequest(ticketCode),
                ct);
            return await ReadResponseAsync<CheckInTicketResponse>(response, ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            logger.LogWarning(ex, "Could not reach Ticket.Api at {BaseUrl} for ticket check-in.", ApiBaseUrl);
            return ApiResult<CheckInTicketResponse>.Fail($"Không kết nối được tới Ticket API ({ApiBaseUrl}).");
        }
    }

    public Task<ApiResult<SystemOverviewDto>> GetSystemOverviewAsync(CancellationToken ct = default) =>
        SendGetAsync<SystemOverviewDto>("system/overview", ct);

    public Task<ApiResult<List<DlqMessageDto>>> GetDlqMessagesAsync(
        string? queue = null,
        int take = 20,
        CancellationToken ct = default)
    {
        var path = string.IsNullOrWhiteSpace(queue)
            ? $"system/dlq?take={take}"
            : $"system/dlq?queue={Uri.EscapeDataString(queue.Trim())}&take={take}";
        return SendGetAsync<List<DlqMessageDto>>(path, ct);
    }

    public async Task<ApiResult<DlqReplayResponse>> ReplayDlqAsync(
        string queueName,
        int maxMessages = 20,
        CancellationToken ct = default)
    {
        try
        {
            using var response = await httpClient.PostAsJsonAsync(
                "system/dlq/replay",
                new DlqReplayRequest(queueName, maxMessages),
                ct);
            return await ReadResponseAsync<DlqReplayResponse>(response, ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            logger.LogWarning(ex, "Could not reach Ticket.Api at {BaseUrl} for DLQ replay.", ApiBaseUrl);
            return ApiResult<DlqReplayResponse>.Fail(
                $"Không kết nối được tới Ticket API ({ApiBaseUrl}). Hãy đảm bảo Ticket.Api đang chạy.");
        }
    }

    public Task<ApiResult<List<AuditLogDto>>> GetAuditLogsAsync(
        string? action = null,
        int take = 50,
        CancellationToken ct = default)
    {
        var path = string.IsNullOrWhiteSpace(action)
            ? $"system/audit-logs?take={take}"
            : $"system/audit-logs?action={Uri.EscapeDataString(action.Trim())}&take={take}";
        return SendGetAsync<List<AuditLogDto>>(path, ct);
    }

    public async Task<ApiResult<OutboxRetryResponse>> RetryFailedOutboxAsync(CancellationToken ct = default)
    {
        try
        {
            using var response = await httpClient.PostAsync("system/outbox/retry-failed", null, ct);
            return await ReadResponseAsync<OutboxRetryResponse>(response, ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            logger.LogWarning(ex, "Could not reach Ticket.Api at {BaseUrl} for outbox retry.", ApiBaseUrl);
            return ApiResult<OutboxRetryResponse>.Fail(
                $"Không kết nối được tới Ticket API ({ApiBaseUrl}). Hãy đảm bảo Ticket.Api đang chạy.");
        }
    }

    public Task<ApiResult<PagedEventsDto>> GetPagedEventsAsync(
        string? search = null,
        string? category = null,
        string? location = null,
        decimal? minPrice = null,
        decimal? maxPrice = null,
        DateTimeOffset? fromDate = null,
        DateTimeOffset? toDate = null,
        bool? onlyAvailable = null,
        bool? onlyOpen = null,
        string? sortBy = null,
        int page = 1,
        int pageSize = 6,
        CancellationToken ct = default)
    {
        var query = new List<string>
        {
            $"page={Math.Max(1, page)}",
            $"pageSize={Math.Clamp(pageSize, 1, 50)}"
        };
        if (!string.IsNullOrWhiteSpace(search))
            query.Add($"search={Uri.EscapeDataString(search.Trim())}");
        if (!string.IsNullOrWhiteSpace(category))
            query.Add($"category={Uri.EscapeDataString(category.Trim())}");
        if (!string.IsNullOrWhiteSpace(location))
            query.Add($"location={Uri.EscapeDataString(location.Trim())}");
        if (minPrice.HasValue)
            query.Add($"minPrice={minPrice.Value.ToString(CultureInfo.InvariantCulture)}");
        if (maxPrice.HasValue)
            query.Add($"maxPrice={maxPrice.Value.ToString(CultureInfo.InvariantCulture)}");
        if (fromDate.HasValue)
            query.Add($"fromDate={Uri.EscapeDataString(fromDate.Value.ToString("O", CultureInfo.InvariantCulture))}");
        if (toDate.HasValue)
            query.Add($"toDate={Uri.EscapeDataString(toDate.Value.ToString("O", CultureInfo.InvariantCulture))}");
        if (onlyAvailable.HasValue)
            query.Add($"onlyAvailable={onlyAvailable.Value.ToString().ToLowerInvariant()}");
        if (onlyOpen.HasValue)
            query.Add($"onlyOpen={onlyOpen.Value.ToString().ToLowerInvariant()}");
        if (!string.IsNullOrWhiteSpace(sortBy))
            query.Add($"sortBy={Uri.EscapeDataString(sortBy.Trim())}");

        return SendGetAsync<PagedEventsDto>($"events/paged?{string.Join('&', query)}", ct);
    }

    public Task<ApiResult<AdminDashboardDto>> GetAdminDashboardAsync(CancellationToken ct = default) =>
        SendGetAsync<AdminDashboardDto>("admin/dashboard", ct);

    public Task<ApiResult<List<EventDetailDto>>> GetAdminEventsAsync(
        string? search = null,
        string? category = null,
        bool? isOpen = null,
        CancellationToken ct = default)
    {
        var query = new List<string>();
        if (!string.IsNullOrWhiteSpace(search))
            query.Add($"search={Uri.EscapeDataString(search.Trim())}");
        if (!string.IsNullOrWhiteSpace(category))
            query.Add($"category={Uri.EscapeDataString(category.Trim())}");
        if (isOpen.HasValue)
            query.Add($"isOpen={isOpen.Value.ToString().ToLowerInvariant()}");

        var path = query.Count == 0 ? "admin/events" : $"admin/events?{string.Join('&', query)}";
        return SendGetAsync<List<EventDetailDto>>(path, ct);
    }

    public async Task<ApiResult<EventDetailDto>> CreateAdminEventAsync(
        UpsertEventRequest request,
        CancellationToken ct = default)
    {
        try
        {
            using var response = await httpClient.PostAsJsonAsync("admin/events", request, ct);
            return await ReadResponseAsync<EventDetailDto>(response, ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            logger.LogWarning(ex, "Could not reach Ticket.Api at {BaseUrl} for POST /admin/events.", ApiBaseUrl);
            return ApiResult<EventDetailDto>.Fail(
                $"Không kết nối được tới Ticket API ({ApiBaseUrl}). Hãy đảm bảo Ticket.Api đang chạy.");
        }
    }

    public async Task<ApiResult<EventDetailDto>> UpdateAdminEventAsync(
        Guid id,
        UpsertEventRequest request,
        CancellationToken ct = default)
    {
        try
        {
            using var response = await httpClient.PutAsJsonAsync($"admin/events/{id}", request, ct);
            return await ReadResponseAsync<EventDetailDto>(response, ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            logger.LogWarning(ex, "Could not reach Ticket.Api at {BaseUrl} for PUT /admin/events/{EventId}.", ApiBaseUrl, id);
            return ApiResult<EventDetailDto>.Fail(
                $"Không kết nối được tới Ticket API ({ApiBaseUrl}). Hãy đảm bảo Ticket.Api đang chạy.");
        }
    }

    public async Task<ApiResult<EventDetailDto>> ToggleAdminEventOpenAsync(Guid id, CancellationToken ct = default)
    {
        try
        {
            using var response = await httpClient.PatchAsync($"admin/events/{id}/toggle-open", null, ct);
            return await ReadResponseAsync<EventDetailDto>(response, ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            logger.LogWarning(ex, "Could not reach Ticket.Api at {BaseUrl} for PATCH /admin/events/{EventId}/toggle-open.", ApiBaseUrl, id);
            return ApiResult<EventDetailDto>.Fail(
                $"Không kết nối được tới Ticket API ({ApiBaseUrl}). Hãy đảm bảo Ticket.Api đang chạy.");
        }
    }

    public async Task<ApiResult<EventDetailDto>> UpdateAdminEventPurchaseLimitAsync(
        Guid id,
        int maxTicketsPerUser,
        CancellationToken ct = default)
    {
        try
        {
            using var response = await httpClient.PatchAsJsonAsync(
                $"admin/events/{id}/purchase-limit",
                new UpdatePurchaseLimitRequest(maxTicketsPerUser),
                ct);
            return await ReadResponseAsync<EventDetailDto>(response, ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            logger.LogWarning(ex, "Could not reach Ticket.Api at {BaseUrl} for PATCH /admin/events/{EventId}/purchase-limit.", ApiBaseUrl, id);
            return ApiResult<EventDetailDto>.Fail($"Không kết nối được tới Ticket API ({ApiBaseUrl}).");
        }
    }

    public Task<ApiResult<List<AdminUserDto>>> GetAdminUsersAsync(CancellationToken ct = default) =>
        SendGetAsync<List<AdminUserDto>>("admin/users", ct);

    public async Task<ApiResult<AdminUserDto>> ToggleAdminUserLockAsync(Guid id, CancellationToken ct = default)
    {
        try
        {
            using var response = await httpClient.PatchAsync($"admin/users/{id}/toggle-lock", null, ct);
            return await ReadResponseAsync<AdminUserDto>(response, ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            logger.LogWarning(ex, "Could not reach Ticket.Api at {BaseUrl} for PATCH /admin/users/{UserId}/toggle-lock.", ApiBaseUrl, id);
            return ApiResult<AdminUserDto>.Fail($"Không kết nối được tới Ticket API ({ApiBaseUrl}).");
        }
    }

    public async Task<ApiResult<AdminUserDto>> UpdateAdminUserRoleAsync(Guid id, string role, CancellationToken ct = default)
    {
        try
        {
            using var response = await httpClient.PutAsJsonAsync(
                $"admin/users/{id}/role",
                new UpdateUserRoleRequest(role),
                ct);
            return await ReadResponseAsync<AdminUserDto>(response, ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            logger.LogWarning(ex, "Could not reach Ticket.Api at {BaseUrl} for PUT /admin/users/{UserId}/role.", ApiBaseUrl, id);
            return ApiResult<AdminUserDto>.Fail($"Không kết nối được tới Ticket API ({ApiBaseUrl}).");
        }
    }

    public Task<ApiResult<List<BookingDetailDto>>> GetAdminBookingsAsync(
        string? status = null,
        Guid? eventId = null,
        string? search = null,
        int take = 200,
        CancellationToken ct = default)
    {
        var query = new List<string> { $"take={Math.Clamp(take, 1, 1000)}" };
        if (!string.IsNullOrWhiteSpace(status))
            query.Add($"status={Uri.EscapeDataString(status.Trim())}");
        if (eventId.HasValue && eventId.Value != Guid.Empty)
            query.Add($"eventId={eventId.Value}");
        if (!string.IsNullOrWhiteSpace(search))
            query.Add($"search={Uri.EscapeDataString(search.Trim())}");

        return SendGetAsync<List<BookingDetailDto>>($"admin/bookings?{string.Join('&', query)}", ct);
    }

    public async Task<(bool IsSuccess, byte[]? Bytes, string? FileName, string? ErrorMessage, HttpStatusCode? StatusCode)> ExportAdminBookingsCsvAsync(
        string? status = null,
        Guid? eventId = null,
        string? search = null,
        CancellationToken ct = default)
    {
        var query = new List<string>();
        if (!string.IsNullOrWhiteSpace(status))
            query.Add($"status={Uri.EscapeDataString(status.Trim())}");
        if (eventId.HasValue && eventId.Value != Guid.Empty)
            query.Add($"eventId={eventId.Value}");
        if (!string.IsNullOrWhiteSpace(search))
            query.Add($"search={Uri.EscapeDataString(search.Trim())}");

        var path = query.Count == 0 ? "admin/bookings/export" : $"admin/bookings/export?{string.Join('&', query)}";
        try
        {
            using var response = await httpClient.GetAsync(path, ct);
            if (!response.IsSuccessStatusCode)
            {
                var raw = await response.Content.ReadAsStringAsync(ct);
                return (false, null, null, TryExtractError(raw) ?? $"Lỗi HTTP {(int)response.StatusCode}.", response.StatusCode);
            }

            var bytes = await response.Content.ReadAsByteArrayAsync(ct);
            var fileName = response.Content.Headers.ContentDisposition?.FileNameStar
                ?? response.Content.Headers.ContentDisposition?.FileName?.Trim('"')
                ?? $"bookings-export-{DateTimeOffset.UtcNow:yyyyMMdd-HHmmss}.csv";
            return (true, bytes, fileName, null, response.StatusCode);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            logger.LogWarning(ex, "Could not reach Ticket.Api at {BaseUrl} for CSV export.", ApiBaseUrl);
            return (false, null, null, $"Không kết nối được tới Ticket API ({ApiBaseUrl}).", null);
        }
    }

    private async Task<ApiResult<TResponse>> SendPostAsync<TRequest, TResponse>(
        string path,
        TRequest payload,
        CancellationToken ct)
    {
        try
        {
            using var response = await httpClient.PostAsJsonAsync(path, payload, ct);
            return await ReadResponseAsync<TResponse>(response, ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            logger.LogWarning(ex, "Could not reach Ticket.Api at {BaseUrl} for POST /{Path}.", ApiBaseUrl, path);
            return ApiResult<TResponse>.Fail(
                $"Không kết nối được tới Ticket API ({ApiBaseUrl}). Hãy đảm bảo Ticket.Api đang chạy.");
        }
    }

    private async Task<ApiResult<T>> SendGetAsync<T>(string path, CancellationToken ct)
    {
        try
        {
            using var response = await httpClient.GetAsync(path, ct);
            return await ReadResponseAsync<T>(response, ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            logger.LogWarning(ex, "Could not reach Ticket.Api at {BaseUrl} for GET /{Path}.", ApiBaseUrl, path);
            return ApiResult<T>.Fail(
                $"Không kết nối được tới Ticket API ({ApiBaseUrl}). Hãy bật Ticket.Api hoặc chạy Docker Compose để tải dữ liệu.");
        }
    }

    private static async Task<ApiResult<T>> ReadResponseAsync<T>(HttpResponseMessage response, CancellationToken ct)
    {
        if (response.IsSuccessStatusCode)
        {
            var data = await response.Content.ReadFromJsonAsync<T>(cancellationToken: ct);
            return data is null
                ? ApiResult<T>.Fail("Phản hồi từ Ticket API rỗng.", response.StatusCode)
                : ApiResult<T>.Success(data, response.StatusCode);
        }

        var rawBody = await response.Content.ReadAsStringAsync(ct);
        var errorMessage = TryExtractError(rawBody) ?? $"Lỗi HTTP {(int)response.StatusCode} ({response.ReasonPhrase}).";
        return ApiResult<T>.Fail(errorMessage, response.StatusCode);
    }

    private static string? TryExtractError(string rawBody)
    {
        if (string.IsNullOrWhiteSpace(rawBody))
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(rawBody);
            if (doc.RootElement.TryGetProperty("error", out var errorProp))
            {
                return errorProp.GetString();
            }
        }
        catch (JsonException)
        {
            return null;
        }

        return null;
    }
}
