using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Ticket.Shared.Data;
using Ticket.Shared.DTOs;
using Ticket.Shared.Entities;
using Ticket.Shared.Messaging;

namespace Ticket.Api.Tests;

public class PaymentLifecycleTests : IClassFixture<TicketApiFactory>
{
    private readonly TicketApiFactory _factory;
    private const string TestWebhookSecret = "TestOnly-WebhookSecret-2026";
    private static readonly Guid PaidEventId = Guid.Parse("22222222-2222-2222-2222-222222222201");
    private static readonly Guid User1Id = Guid.Parse("11111111-1111-1111-1111-111111111101");

    public PaymentLifecycleTests(TicketApiFactory factory)
    {
        _factory = factory;
    }

    private async Task<HttpClient> CreateClientForAsync(
        string email = "an.nv@ictu.edu.vn",
        string password = "User@Test2026!",
        WebApplicationFactory<Program>? customFactory = null)
    {
        var factory = customFactory ?? _factory;
        using var loginClient = factory.CreateClient();
        var res = await loginClient.PostAsJsonAsync("/auth/login", new LoginRequest(email, password));
        res.EnsureSuccessStatusCode();
        var auth = await res.Content.ReadFromJsonAsync<AuthResponse>()
            ?? throw new InvalidOperationException("Missing auth payload");

        var authed = factory.CreateClient();
        authed.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.AccessToken);
        return authed;
    }

    [Fact]
    public void QrCodeHelper_GeneratesValidEmvCoVietQrPayloadAndSvgDataUri()
    {
        var code = QrCodeHelper.GeneratePaymentCode();
        Assert.StartsWith("TN", code);
        Assert.Equal(8, code.Length);

        var payload = QrCodeHelper.BuildVietQrPayload("970422", "08889992026", 350000m, code);
        Assert.StartsWith("000201010212", payload);
        Assert.Contains("A000000727", payload);
        Assert.Contains("5303704", payload);
        Assert.Contains("5406350000", payload);
        Assert.Contains(code, payload);
        Assert.Contains("6304", payload);

        var svgDataUri = QrCodeHelper.BuildQrSvgDataUri(payload);
        Assert.StartsWith("data:image/svg+xml;base64,", svgDataUri);
    }

    [Fact]
    public async Task GetBookingById_AndMockPay_ConfirmPaidBookingAndIssueSingleUseTicketPasses()
    {
        var bookingId = Guid.NewGuid();
        var paymentCode = $"TN{Guid.NewGuid():N}"[..8].ToUpperInvariant();

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TicketingDbContext>();
            var ev = await db.Events.FirstAsync(e => e.Id == PaidEventId);
            ev.AvailableTickets -= 2;

            db.Bookings.Add(new Booking
            {
                Id = bookingId,
                EventId = PaidEventId,
                UserId = User1Id,
                Quantity = 2,
                TotalAmount = ev.Price * 2,
                Status = BookingStatus.AwaitingPayment,
                PaymentCode = paymentCode,
                PaymentExpiresAt = DateTimeOffset.UtcNow.AddMinutes(5),
                CorrelationId = $"mockpay-{bookingId:N}"[..16],
                RequestedAt = DateTimeOffset.UtcNow.AddSeconds(-5),
                ProcessedAt = DateTimeOffset.UtcNow
            });
            await db.SaveChangesAsync();
        }

        try
        {
            using var ownerClient = await CreateClientForAsync("an.nv@ictu.edu.vn");
            using var otherClient = await CreateClientForAsync("binh.tt@ictu.edu.vn");

            // AwaitingPayment returns VietQR SVG + BankInfo + CanMockPay
            var detail = await ownerClient.GetFromJsonAsync<BookingDetailDto>($"/bookings/{bookingId}");
            Assert.NotNull(detail);
            Assert.Equal("AwaitingPayment", detail.Status);
            Assert.Equal(paymentCode, detail.PaymentCode);
            Assert.NotNull(detail.BankInfo);
            Assert.Equal(paymentCode, detail.BankInfo.TransferContent);
            Assert.StartsWith("data:image/svg+xml;base64,", detail.VietQrSvgDataUri);
            Assert.True(detail.CanMockPay);

            // Another customer cannot mock-pay
            var forbiddenMock = await otherClient.PostAsJsonAsync($"/bookings/{bookingId}/mock-pay", new MockPaymentRequest());
            Assert.Equal(HttpStatusCode.Forbidden, forbiddenMock.StatusCode);

            // Negative mock amount rejected with 400 BadRequest
            var negativeMock = await ownerClient.PostAsJsonAsync($"/bookings/{bookingId}/mock-pay", new MockPaymentRequest(-100m));
            Assert.Equal(HttpStatusCode.BadRequest, negativeMock.StatusCode);

            // Owner clicks mock-pay (0 mimics Swagger UI default example -> uses exact total amount) -> Confirmed + 2 unique QR passes
            var payRes = await ownerClient.PostAsJsonAsync($"/bookings/{bookingId}/mock-pay", new MockPaymentRequest(0m));
            Assert.Equal(HttpStatusCode.OK, payRes.StatusCode);
            var payData = await payRes.Content.ReadFromJsonAsync<PaymentProcessResponse>();
            Assert.NotNull(payData);
            Assert.Equal("Confirmed", payData.BookingStatus);
            Assert.Equal("Matched", payData.Outcome);

            var confirmedDetail = await ownerClient.GetFromJsonAsync<BookingDetailDto>($"/bookings/{bookingId}");
            Assert.NotNull(confirmedDetail);
            Assert.Equal("Confirmed", confirmedDetail.Status);
            Assert.NotNull(confirmedDetail.PaidAt);
            Assert.NotNull(confirmedDetail.Tickets);
            Assert.Equal(2, confirmedDetail.Tickets.Count);
            Assert.All(confirmedDetail.Tickets, t =>
            {
                Assert.StartsWith("TK-", t.TicketCode);
                Assert.StartsWith("data:image/svg+xml;base64,", t.QrSvgDataUri);
                Assert.Null(t.CheckedInAt);
                Assert.False(t.IsVoided);
            });

            // Customer cannot call Admin QR check-in
            var ticketCode = confirmedDetail.Tickets[0].TicketCode;
            var custScan = await ownerClient.PostAsJsonAsync("/admin/tickets/check-in", new CheckInTicketRequest(ticketCode));
            Assert.Equal(HttpStatusCode.Forbidden, custScan.StatusCode);

            // Admin scans ticket #1 -> 200 OK first time, 409 Conflict second time
            using var adminClient = await CreateClientForAsync("admin@eventticket.local", "Admin@Test2026!");
            var firstScan = await adminClient.PostAsJsonAsync("/admin/tickets/check-in", new CheckInTicketRequest(ticketCode));
            Assert.Equal(HttpStatusCode.OK, firstScan.StatusCode);
            var checkInResp = await firstScan.Content.ReadFromJsonAsync<CheckInTicketResponse>();
            Assert.NotNull(checkInResp);
            Assert.Equal(ticketCode, checkInResp.TicketCode);

            var secondScan = await adminClient.PostAsJsonAsync("/admin/tickets/check-in", new CheckInTicketRequest(ticketCode));
            Assert.Equal(HttpStatusCode.Conflict, secondScan.StatusCode);
        }
        finally
        {
            using var scope = _factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<TicketingDbContext>();
            var b = await db.Bookings.Include(x => x.Event).FirstOrDefaultAsync(x => x.Id == bookingId);
            if (b is not null)
            {
                if (b.Event is not null) b.Event.AvailableTickets = Math.Min(b.Event.TotalTickets, b.Event.AvailableTickets + b.Quantity);
                db.Bookings.Remove(b);
                await db.SaveChangesAsync();
            }
        }
    }

    [Fact]
    public async Task MockPay_ReturnsForbidden_WhenAllowMockPaymentIsDisabled()
    {
        await using var prodFactory = _factory.WithWebHostBuilder(b => b.UseSetting("Payment:AllowMockPayment", "false"));
        var bookingId = Guid.NewGuid();

        using (var scope = prodFactory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TicketingDbContext>();
            db.Bookings.Add(new Booking
            {
                Id = bookingId,
                EventId = PaidEventId,
                UserId = User1Id,
                Quantity = 1,
                TotalAmount = 300000m,
                Status = BookingStatus.AwaitingPayment,
                PaymentCode = "TNNOMOCK",
                PaymentExpiresAt = DateTimeOffset.UtcNow.AddMinutes(5),
                CorrelationId = "nomock-1"
            });
            await db.SaveChangesAsync();
        }

        using var ownerClient = await CreateClientForAsync("an.nv@ictu.edu.vn", "User@Test2026!", prodFactory);
        var res = await ownerClient.PostAsJsonAsync($"/bookings/{bookingId}/mock-pay", new MockPaymentRequest());
        Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
    }

    [Fact]
    public async Task Webhook_EnforcesSecret_IsIdempotentOnDuplicateTx_AndHandlesMismatchAndLateExpiry()
    {
        var bookingOkId = Guid.NewGuid();
        var bookingUnderId = Guid.NewGuid();
        var bookingLateId = Guid.NewGuid();
        var codeOk = $"TN{Guid.NewGuid():N}"[..8].ToUpperInvariant();
        var codeUnder = $"TN{Guid.NewGuid():N}"[..8].ToUpperInvariant();
        var codeLate = $"TN{Guid.NewGuid():N}"[..8].ToUpperInvariant();
        decimal unitPrice;

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TicketingDbContext>();
            var ev = await db.Events.FirstAsync(e => e.Id == PaidEventId);
            unitPrice = ev.Price;
            ev.AvailableTickets -= 3;

            db.Bookings.AddRange(
                new Booking
                {
                    Id = bookingOkId,
                    EventId = PaidEventId,
                    UserId = User1Id,
                    Quantity = 1,
                    TotalAmount = unitPrice,
                    Status = BookingStatus.AwaitingPayment,
                    PaymentCode = codeOk,
                    PaymentExpiresAt = DateTimeOffset.UtcNow.AddMinutes(5),
                    CorrelationId = "wh-ok"
                },
                new Booking
                {
                    Id = bookingUnderId,
                    EventId = PaidEventId,
                    UserId = User1Id,
                    Quantity = 1,
                    TotalAmount = unitPrice,
                    Status = BookingStatus.AwaitingPayment,
                    PaymentCode = codeUnder,
                    PaymentExpiresAt = DateTimeOffset.UtcNow.AddMinutes(5),
                    CorrelationId = "wh-under"
                },
                new Booking
                {
                    Id = bookingLateId,
                    EventId = PaidEventId,
                    UserId = User1Id,
                    Quantity = 1,
                    TotalAmount = unitPrice,
                    Status = BookingStatus.AwaitingPayment,
                    PaymentCode = codeLate,
                    PaymentExpiresAt = DateTimeOffset.UtcNow.AddMinutes(-1),
                    CorrelationId = "wh-late"
                });
            await db.SaveChangesAsync();
        }

        try
        {
            using var anonClient = _factory.CreateClient();

            // 1. Missing/wrong secret -> 401
            var badSecretRes = await anonClient.PostAsJsonAsync(
                "/payments/webhook",
                new PaymentWebhookRequest(codeOk, unitPrice, "TX-BAD"));
            Assert.Equal(HttpStatusCode.Unauthorized, badSecretRes.StatusCode);

            // 2. Valid webhook -> Confirmed + idempotent duplicate replay
            anonClient.DefaultRequestHeaders.Add("X-Webhook-Secret", TestWebhookSecret);
            var okRes1 = await anonClient.PostAsJsonAsync(
                "/payments/webhook",
                new PaymentWebhookRequest(codeOk, unitPrice, "TX-IDEMP-001", "VietQRWebhook"));
            Assert.Equal(HttpStatusCode.OK, okRes1.StatusCode);
            var p1 = await okRes1.Content.ReadFromJsonAsync<PaymentProcessResponse>();
            Assert.NotNull(p1);
            Assert.False(p1.AlreadyProcessed);
            Assert.Equal("Confirmed", p1.BookingStatus);

            var okRes2 = await anonClient.PostAsJsonAsync(
                "/payments/webhook",
                new PaymentWebhookRequest(codeOk, unitPrice, "TX-IDEMP-001", "VietQRWebhook"));
            Assert.Equal(HttpStatusCode.OK, okRes2.StatusCode);
            var p2 = await okRes2.Content.ReadFromJsonAsync<PaymentProcessResponse>();
            Assert.NotNull(p2);
            Assert.True(p2.AlreadyProcessed);

            // 3. Safeguard #4: Underpaid -> RefundRequired & ticket restored!
            var underRes = await anonClient.PostAsJsonAsync(
                "/payments/webhook",
                new PaymentWebhookRequest(codeUnder, unitPrice - 50000m, "TX-UNDER-001", "VietQRWebhook"));
            Assert.Equal(HttpStatusCode.OK, underRes.StatusCode);
            var pUnder = await underRes.Content.ReadFromJsonAsync<PaymentProcessResponse>();
            Assert.NotNull(pUnder);
            Assert.Equal("RefundRequired", pUnder.BookingStatus);
            Assert.Equal("Underpaid", pUnder.Outcome);

            // 4. Safeguard #1: Late payment after 5-min expiry -> RefundRequired, no ticket passes, ticket returned!
            var lateRes = await anonClient.PostAsJsonAsync(
                "/payments/webhook",
                new PaymentWebhookRequest(codeLate, unitPrice, "TX-LATE-001", "VietQRWebhook"));
            Assert.Equal(HttpStatusCode.OK, lateRes.StatusCode);
            var pLate = await lateRes.Content.ReadFromJsonAsync<PaymentProcessResponse>();
            Assert.NotNull(pLate);
            Assert.Equal("RefundRequired", pLate.BookingStatus);
            Assert.Equal("LateAfterExpiry", pLate.Outcome);

            // Verify DB state + Admin payment issues resolution
            using var adminClient = await CreateClientForAsync("admin@eventticket.local", "Admin@Test2026!");
            var issues = await adminClient.GetFromJsonAsync<List<BookingDetailDto>>("/admin/payments/issues");
            Assert.NotNull(issues);
            Assert.Contains(issues, i => i.Id == bookingUnderId);
            Assert.Contains(issues, i => i.Id == bookingLateId);

            var resolveUnder = await adminClient.PostAsJsonAsync(
                $"/admin/bookings/{bookingUnderId}/resolve-refund",
                new ResolveRefundRequest("Đã hoàn tiền chuyển thiếu"));
            Assert.Equal(HttpStatusCode.OK, resolveUnder.StatusCode);
            var resolvedDto = await resolveUnder.Content.ReadFromJsonAsync<BookingDetailDto>();
            Assert.NotNull(resolvedDto);
            Assert.Equal("Cancelled", resolvedDto.Status);
        }
        finally
        {
            using var scope = _factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<TicketingDbContext>();
            var ev = await db.Events.FirstAsync(e => e.Id == PaidEventId);
            var created = await db.Bookings
                .Where(b => b.Id == bookingOkId || b.Id == bookingUnderId || b.Id == bookingLateId)
                .ToListAsync();
            if (created.Any(b => b.Id == bookingOkId && b.Status == BookingStatus.Confirmed))
            {
                ev.AvailableTickets = Math.Min(ev.TotalTickets, ev.AvailableTickets + 1);
            }
            db.Bookings.RemoveRange(created);
            await db.SaveChangesAsync();
        }
    }

    [Fact]
    public async Task CreateBooking_CountsAwaitingPaymentTowardLimit_AndCancelPaidConfirmedMovesToRefundRequiredAndVoidsPasses()
    {
        var holdBookingId = Guid.NewGuid();
        var paidConfirmedId = Guid.NewGuid();
        var secondUserId = Guid.Parse("11111111-1111-1111-1111-111111111103");

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TicketingDbContext>();
            var ev = await db.Events.FirstAsync(e => e.Id == PaidEventId);
            ev.AvailableTickets -= 4;

            db.Bookings.AddRange(
                new Booking
                {
                    Id = holdBookingId,
                    EventId = PaidEventId,
                    UserId = secondUserId,
                    Quantity = 3,
                    TotalAmount = ev.Price * 3,
                    Status = BookingStatus.AwaitingPayment,
                    PaymentCode = "TNHOLD99",
                    PaymentExpiresAt = DateTimeOffset.UtcNow.AddMinutes(5),
                    CorrelationId = "quota-hold"
                },
                new Booking
                {
                    Id = paidConfirmedId,
                    EventId = PaidEventId,
                    UserId = User1Id,
                    Quantity = 1,
                    TotalAmount = ev.Price,
                    Status = BookingStatus.Confirmed,
                    PaymentCode = "TNPAID88",
                    PaidAt = DateTimeOffset.UtcNow,
                    CorrelationId = "paid-cancel"
                });
            db.TicketPasses.AddRange(TicketPassFactory.CreateForBooking(paidConfirmedId, PaidEventId, User1Id, 1, DateTimeOffset.UtcNow));
            await db.SaveChangesAsync();
        }

        try
        {
            // Safeguard #2: User3 has 3 tickets in AwaitingPayment on a max-4 event -> requesting 2 must fail 409!
            using var user3Client = await CreateClientForAsync("cuong.lh@ictu.edu.vn");
            var overLimitRes = await user3Client.PostAsJsonAsync("/bookings", new CreateBookingRequest(PaidEventId, null, 2));
            Assert.Equal(HttpStatusCode.Conflict, overLimitRes.StatusCode);

            // Safeguard #3a: Cancelling AwaitingPayment -> Cancelled + restores tickets cleanly
            var cancelHoldRes = await user3Client.PostAsync($"/bookings/{holdBookingId}/cancel", null);
            Assert.Equal(HttpStatusCode.OK, cancelHoldRes.StatusCode);
            var cancelledHold = await cancelHoldRes.Content.ReadFromJsonAsync<BookingDetailDto>();
            Assert.NotNull(cancelledHold);
            Assert.Equal("Cancelled", cancelledHold.Status);

            // Safeguard #3b: Cancelling paid Confirmed -> RefundRequired + restores tickets + voids passes
            using var user1Client = await CreateClientForAsync("an.nv@ictu.edu.vn");
            var cancelPaidRes = await user1Client.PostAsync($"/bookings/{paidConfirmedId}/cancel", null);
            Assert.Equal(HttpStatusCode.OK, cancelPaidRes.StatusCode);
            var cancelledPaid = await cancelPaidRes.Content.ReadFromJsonAsync<BookingDetailDto>();
            Assert.NotNull(cancelledPaid);
            Assert.Equal("RefundRequired", cancelledPaid.Status);
            Assert.NotNull(cancelledPaid.Tickets);
            Assert.All(cancelledPaid.Tickets, t => Assert.True(t.IsVoided));

            // Voided pass rejected by check-in
            using var adminClient = await CreateClientForAsync("admin@eventticket.local", "Admin@Test2026!");
            var voidScan = await adminClient.PostAsJsonAsync(
                "/admin/tickets/check-in",
                new CheckInTicketRequest(cancelledPaid.Tickets[0].TicketCode));
            Assert.Equal(HttpStatusCode.Conflict, voidScan.StatusCode);
        }
        finally
        {
            using var scope = _factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<TicketingDbContext>();
            var b1 = await db.Bookings.FindAsync(holdBookingId);
            if (b1 is not null) db.Bookings.Remove(b1);
            var b2 = await db.Bookings.FindAsync(paidConfirmedId);
            if (b2 is not null) db.Bookings.Remove(b2);
            await db.SaveChangesAsync();
        }
    }

    [Fact]
    public async Task SubmitRefundInfo_And_DismissBookingNotifications_WorkSafelyWithoutTouchingAdminOrQuota()
    {
        var refundBookingId = Guid.NewGuid();
        var activeHoldId = Guid.NewGuid();
        var expiredId = Guid.NewGuid();
        var rejectedId = Guid.NewGuid();

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TicketingDbContext>();
            var ev = await db.Events.FirstAsync(e => e.Id == PaidEventId);

            db.Bookings.AddRange(
                new Booking
                {
                    Id = refundBookingId,
                    EventId = PaidEventId,
                    UserId = User1Id,
                    Quantity = 1,
                    TotalAmount = ev.Price,
                    Status = BookingStatus.RefundRequired,
                    PaymentCode = "TNREFUND1",
                    RejectionReason = "Khách hàng hủy đơn sau khi đã thanh toán — chờ Admin đối soát hoàn tiền.",
                    CorrelationId = "refund-info-test"
                },
                new Booking
                {
                    Id = activeHoldId,
                    EventId = PaidEventId,
                    UserId = User1Id,
                    Quantity = 1,
                    TotalAmount = ev.Price,
                    Status = BookingStatus.AwaitingPayment,
                    PaymentCode = "TNHOLD22",
                    PaymentExpiresAt = DateTimeOffset.UtcNow.AddMinutes(5),
                    CorrelationId = "active-hold-test"
                },
                new Booking
                {
                    Id = expiredId,
                    EventId = PaidEventId,
                    UserId = User1Id,
                    Quantity = 1,
                    TotalAmount = ev.Price,
                    Status = BookingStatus.Expired,
                    PaymentCode = "TNEXP33",
                    RejectionReason = "Hết hạn giữ vé 5 phút.",
                    CorrelationId = "expired-dismiss-test"
                },
                new Booking
                {
                    Id = rejectedId,
                    EventId = PaidEventId,
                    UserId = User1Id,
                    Quantity = 1,
                    TotalAmount = ev.Price,
                    Status = BookingStatus.Rejected,
                    RejectionReason = "Không đủ vé.",
                    CorrelationId = "rejected-dismiss-test"
                });
            await db.SaveChangesAsync();
        }

        try
        {
            using var user1Client = await CreateClientForAsync("an.nv@ictu.edu.vn");
            using var user2Client = await CreateClientForAsync("cuong.lh@ictu.edu.vn");
            using var adminClient = await CreateClientForAsync("admin@eventticket.local", "Admin@Test2026!");

            // 1. Other user cannot submit refund info or dismiss User1's bookings
            var otherRefundRes = await user2Client.PostAsJsonAsync(
                $"/bookings/{refundBookingId}/refund-info",
                new SubmitRefundInfoRequest("VCB", "0123456789", "LE HUNG CUONG"));
            Assert.Equal(HttpStatusCode.Forbidden, otherRefundRes.StatusCode);

            var otherDismissRes = await user2Client.PostAsync($"/bookings/{expiredId}/dismiss", null);
            Assert.Equal(HttpStatusCode.Forbidden, otherDismissRes.StatusCode);

            // 2. Non-RefundRequired booking rejects refund-info submission (409)
            var wrongStateRes = await user1Client.PostAsJsonAsync(
                $"/bookings/{activeHoldId}/refund-info",
                new SubmitRefundInfoRequest("VCB", "0123456789", "NGUYEN VAN AN"));
            Assert.Equal(HttpStatusCode.Conflict, wrongStateRes.StatusCode);

            // 3. Valid customer refund-info submit & update
            var submitRes = await user1Client.PostAsJsonAsync(
                $"/bookings/{refundBookingId}/refund-info",
                new SubmitRefundInfoRequest("Vietcombank", "1029384756", "NGUYEN VAN AN", "Hoàn giúp mình"));
            Assert.Equal(HttpStatusCode.OK, submitRes.StatusCode);
            var refundDto = await submitRes.Content.ReadFromJsonAsync<BookingDetailDto>();
            Assert.NotNull(refundDto);
            Assert.NotNull(refundDto.Transactions);
            Assert.Contains(refundDto.Transactions, t => t.Outcome == "RefundAccountInfo" && t.Note!.Contains("1029384756"));

            // Admin payment issues list receives submitted STK info
            var issues = await adminClient.GetFromJsonAsync<List<BookingDetailDto>>("/admin/payments/issues");
            Assert.NotNull(issues);
            var refundIssue = Assert.Single(issues, i => i.Id == refundBookingId);
            Assert.Contains(refundIssue.Transactions!, t => t.Outcome == "RefundAccountInfo" && t.Note!.Contains("Vietcombank"));

            // 4. Cannot dismiss active AwaitingPayment or RefundRequired booking
            var dismissActiveRes = await user1Client.PostAsync($"/bookings/{activeHoldId}/dismiss", null);
            Assert.Equal(HttpStatusCode.Conflict, dismissActiveRes.StatusCode);
            var dismissRefundRes = await user1Client.PostAsync($"/bookings/{refundBookingId}/dismiss", null);
            Assert.Equal(HttpStatusCode.Conflict, dismissRefundRes.StatusCode);

            // 5. Dismiss one (Expired) -> hidden from /bookings/mine
            var dismissOneRes = await user1Client.PostAsync($"/bookings/{expiredId}/dismiss", null);
            Assert.Equal(HttpStatusCode.OK, dismissOneRes.StatusCode);

            var mineAfterOne = await user1Client.GetFromJsonAsync<List<BookingDetailDto>>("/bookings/mine");
            Assert.NotNull(mineAfterOne);
            Assert.DoesNotContain(mineAfterOne, b => b.Id == expiredId);
            Assert.Contains(mineAfterOne, b => b.Id == rejectedId);
            Assert.Contains(mineAfterOne, b => b.Id == activeHoldId);

            // Admin resolves refund -> RefundRequired becomes Cancelled -> now dismissible by DismissCompleted!
            var resolveRes = await adminClient.PostAsJsonAsync(
                $"/admin/bookings/{refundBookingId}/resolve-refund",
                new ResolveRefundRequest("Đã chuyển khoản hoàn"));
            Assert.Equal(HttpStatusCode.OK, resolveRes.StatusCode);

            // 6. Dismiss all completed/old notifications -> hides Rejected & resolved Cancelled while keeping activeHoldId!
            var dismissAllRes = await user1Client.PostAsync("/bookings/dismiss-completed", null);
            Assert.Equal(HttpStatusCode.OK, dismissAllRes.StatusCode);
            var dismissAllBody = await dismissAllRes.Content.ReadFromJsonAsync<DismissBookingsResponse>();
            Assert.NotNull(dismissAllBody);
            Assert.True(dismissAllBody.DismissedCount >= 2);

            var mineAfterAll = await user1Client.GetFromJsonAsync<List<BookingDetailDto>>("/bookings/mine");
            Assert.NotNull(mineAfterAll);
            Assert.DoesNotContain(mineAfterAll, b => b.Id == rejectedId || b.Id == refundBookingId || b.Id == expiredId);
            Assert.Contains(mineAfterAll, b => b.Id == activeHoldId);

            // Admin still retains full audit/history visibility!
            var adminBookings = await adminClient.GetFromJsonAsync<List<BookingDetailDto>>("/admin/bookings");
            Assert.NotNull(adminBookings);
            Assert.Contains(adminBookings, b => b.Id == expiredId);
            Assert.Contains(adminBookings, b => b.Id == rejectedId);
            Assert.Contains(adminBookings, b => b.Id == refundBookingId);
        }
        finally
        {
            using var scope = _factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<TicketingDbContext>();
            var toRemove = await db.Bookings
                .Where(b => b.Id == refundBookingId || b.Id == activeHoldId || b.Id == expiredId || b.Id == rejectedId)
                .ToListAsync();
            db.Bookings.RemoveRange(toRemove);
            await db.SaveChangesAsync();
        }
    }
}
