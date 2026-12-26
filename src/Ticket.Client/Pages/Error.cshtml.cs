using System.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Ticket.Client.Pages;

[ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
[IgnoreAntiforgeryToken]
public class ErrorModel : PageModel
{
    public int? OriginalStatusCode { get; private set; }
    public string? RequestId { get; set; }

    public bool ShowRequestId => !string.IsNullOrEmpty(RequestId);

    public void OnGet(int? statusCode = null)
    {
        OriginalStatusCode = statusCode ?? (Response.StatusCode >= 400 ? Response.StatusCode : null);
        RequestId = Activity.Current?.Id ?? HttpContext.TraceIdentifier;
    }

    public void OnPost(int? statusCode = null) => OnGet(statusCode);
}

