using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Ticket.Api.Services;
using Ticket.Shared.DTOs;
using Ticket.Shared.Messaging;

namespace Ticket.Api.Endpoints;

public static class PaymentEndpoints
{
    public static IEndpointRouteBuilder MapPaymentEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/payments").WithTags("Payments");

        group.MapPost("/webhook", async (
            PaymentWebhookRequest request,
            [FromHeader(Name = "X-Webhook-Secret")] string? webhookSecret,
            PaymentService paymentService,
            IOptions<PaymentOptions> paymentOptions,
            CancellationToken ct) =>
        {
            var expectedSecret = paymentOptions.Value.WebhookSecret?.Trim() ?? string.Empty;
            var providedSecret = (webhookSecret ?? string.Empty).Trim();

            if (string.IsNullOrEmpty(expectedSecret) || !SecretsMatch(providedSecret, expectedSecret))
            {
                return Results.Json(
                    new { error = "Chữ ký hoặc khóa xác thực X-Webhook-Secret không hợp lệ." },
                    statusCode: StatusCodes.Status401Unauthorized);
            }

            if (string.IsNullOrWhiteSpace(request.PaymentCode))
            {
                return Results.BadRequest(new { error = "Thiếu mã nội dung chuyển khoản PaymentCode." });
            }

            var result = await paymentService.ProcessPaymentAsync(
                bookingId: null,
                paymentCode: request.PaymentCode,
                paidAmount: request.Amount,
                provider: string.IsNullOrWhiteSpace(request.Provider) ? "PaymentWebhook" : request.Provider.Trim(),
                externalTransactionId: request.TransactionId,
                note: request.Note,
                ct: ct);

            if (result.StatusCode != StatusCodes.Status200OK || result.Response is null)
            {
                return Results.Json(new { error = result.ErrorMessage }, statusCode: result.StatusCode);
            }

            return Results.Ok(result.Response);
        })
        .WithName("PaymentWebhook")
        .WithSummary("Webhook nhận thông báo giao dịch chuyển khoản VietQR (kiểm tra X-Webhook-Secret, chống xử lý trùng TransactionId)")
        .Produces<PaymentProcessResponse>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status400BadRequest)
        .Produces(StatusCodes.Status401Unauthorized)
        .Produces(StatusCodes.Status404NotFound)
        .Produces(StatusCodes.Status409Conflict);

        return app;
    }

    private static bool SecretsMatch(string provided, string expected)
    {
        if (string.IsNullOrEmpty(provided) || string.IsNullOrEmpty(expected))
        {
            return false;
        }

        var providedBytes = Encoding.UTF8.GetBytes(provided);
        var expectedBytes = Encoding.UTF8.GetBytes(expected);
        return CryptographicOperations.FixedTimeEquals(providedBytes, expectedBytes);
    }
}
