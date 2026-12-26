using System.Net;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Ticket.Client.Services;
using Ticket.Shared.DTOs;
using Ticket.Shared.Messaging;

namespace Ticket.Client.Pages.SystemMonitor;

[Authorize(Roles = UserRoles.Admin)]
public class IndexModel(TicketApiClient apiClient) : PageModel
{
    public SystemOverviewDto? Overview { get; private set; }
    public List<DlqMessageDto> DlqMessages { get; private set; } = [];
    public List<AuditLogDto> AuditLogs { get; private set; } = [];
    public string? ConnectionWarning { get; private set; }

    [BindProperty(SupportsGet = true)]
    public string? ActionFilter { get; set; }

    public async Task<IActionResult> OnGetAsync(CancellationToken ct)
    {
        var overviewTask = apiClient.GetSystemOverviewAsync(ct);
        var dlqTask = apiClient.GetDlqMessagesAsync(take: 25, ct: ct);
        var auditTask = apiClient.GetAuditLogsAsync(ActionFilter, take: 40, ct: ct);

        await Task.WhenAll(overviewTask, dlqTask, auditTask);

        var authStatus = new[]
            {
                overviewTask.Result.StatusCode,
                dlqTask.Result.StatusCode,
                auditTask.Result.StatusCode
            }
            .FirstOrDefault(s => s is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden);

        var authRedirect = await AuthSessionHelper.HandleAuthFailureAsync(
            this,
            authStatus,
            Url.Page("/System/Index", new { ActionFilter }),
            handleForbidden: true);
        if (authRedirect is not null)
        {
            return authRedirect;
        }

        var overviewRes = overviewTask.Result;
        if (overviewRes.IsSuccess && overviewRes.Data is not null)
        {
            Overview = overviewRes.Data;
        }
        else
        {
            ConnectionWarning = overviewRes.ErrorMessage;
        }

        if (dlqTask.Result.IsSuccess && dlqTask.Result.Data is not null)
        {
            DlqMessages = dlqTask.Result.Data;
        }

        if (auditTask.Result.IsSuccess && auditTask.Result.Data is not null)
        {
            AuditLogs = auditTask.Result.Data;
        }

        return Page();
    }

    public async Task<IActionResult> OnPostReplayAsync(string queueName, string? actionFilter, CancellationToken ct)
    {
        var result = await apiClient.ReplayDlqAsync(queueName, maxMessages: 25, ct: ct);
        var authRedirect = await AuthSessionHelper.HandleAuthFailureAsync(
            this,
            result.StatusCode,
            Url.Page("/System/Index", new { ActionFilter = actionFilter }),
            handleForbidden: true);
        if (authRedirect is not null)
        {
            return authRedirect;
        }

        if (result.IsSuccess && result.Data is not null)
        {
            TempData["SuccessMessage"] = result.Data.Message;
        }
        else
        {
            TempData["ErrorMessage"] = result.ErrorMessage ?? "Không thể đẩy lại message từ DLQ.";
        }

        return RedirectToPage("/System/Index", new { ActionFilter = actionFilter });
    }

    public async Task<IActionResult> OnPostRetryOutboxAsync(string? actionFilter, CancellationToken ct)
    {
        var result = await apiClient.RetryFailedOutboxAsync(ct);
        var authRedirect = await AuthSessionHelper.HandleAuthFailureAsync(
            this,
            result.StatusCode,
            Url.Page("/System/Index", new { ActionFilter = actionFilter }),
            handleForbidden: true);
        if (authRedirect is not null)
        {
            return authRedirect;
        }

        if (result.IsSuccess && result.Data is not null)
        {
            TempData["SuccessMessage"] = result.Data.Message;
        }
        else
        {
            TempData["ErrorMessage"] = result.ErrorMessage ?? "Không thể khôi phục Outbox message.";
        }

        return RedirectToPage("/System/Index", new { ActionFilter = actionFilter });
    }
}
