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

    public Task<ApiResult<List<UserSummaryDto>>> GetUsersAsync(CancellationToken ct = default) =>
        SendGetAsync<List<UserSummaryDto>>("users", ct);

    public Task<ApiResult<BookingDetailDto>> GetBookingByIdAsync(Guid id, CancellationToken ct = default) =>
        SendGetAsync<BookingDetailDto>($"bookings/{id}", ct);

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
