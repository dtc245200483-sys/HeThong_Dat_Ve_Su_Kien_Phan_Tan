using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Ticket.Shared.Data;
using Ticket.Shared.DTOs;
using Ticket.Shared.Entities;
using Ticket.Shared.Messaging;

namespace Ticket.Api.Tests;

public class TicketPassCheckInAndDismissTests(TicketApiFactory factory) : IClassFixture<TicketApiFactory>
{
    private static readonly Guid PaidEventId = Guid.Parse("22222222-2222-2222-2222-222222222201");
    private static readonly Guid User1Id = Guid.Parse("11111111-1111-1111-1111-111111111101");

    private async Task<HttpClient> CreateClientForAsync(
        string email = "an.nv@ictu.edu.vn",
        string password = "User@Test2026!")
    {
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
    public void QrCodeHelper_GeneratesValidTopUpAndTicketCodesWithSvgDataUri()
    {
        var code = QrCodeHelper.GenerateTopUpCode();
        Assert.StartsWith("NAP", code);
        Assert.Equal(9, code.Length);

        var ticketCode = QrCodeHelper.GenerateTicketCode();
        Assert.StartsWith("TK-", ticketCode);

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
    public async Task TicketPasses_AreIssuedWithQr_AndVoidedUponCancellation()
    {
        var bookingToCancelId = Guid.NewGuid();

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TicketingDbContext>();
            var ev = await db.Events.FirstAsync(e => e.Id == PaidEventId);
            ev.AvailableTickets -= 2;

            db.Bookings.Add(new Booking
            {
                Id = bookingToCancelId,
                EventId = PaidEventId,
                UserId = User1Id,
                Quantity = 2,
                TotalAmount = ev.Price * 2,
                Status = BookingStatus.Confirmed,
                PaidAt = DateTimeOffset.UtcNow,
                CorrelationId = "cancel-void-pass"
            });

            db.TicketPasses.AddRange(
                TicketPassFactory.CreateForBooking(bookingToCancelId, PaidEventId, User1Id, 2, DateTimeOffset.UtcNow));
            await db.SaveChangesAsync();
        }

        try
        {
            using var user1Client = await CreateClientForAsync("an.nv@ictu.edu.vn");

            var detail = await user1Client.GetFromJsonAsync<BookingDetailDto>($"/bookings/{bookingToCancelId}");
            Assert.NotNull(detail?.Tickets);
            Assert.Equal(2, detail.Tickets.Count);
            Assert.All(detail.Tickets, t =>
            {
                Assert.StartsWith("TK-", t.TicketCode);
                Assert.False(t.IsVoided);
                Assert.StartsWith("data:image/svg+xml;base64,", t.QrSvgDataUri);
            });

            var cancelOk = await user1Client.PostAsync($"/bookings/{bookingToCancelId}/cancel", null);
            Assert.Equal(HttpStatusCode.OK, cancelOk.StatusCode);
            var cancelledDto = await cancelOk.Content.ReadFromJsonAsync<BookingDetailDto>();
            Assert.Equal("Cancelled", cancelledDto!.Status);
            Assert.All(cancelledDto.Tickets!, t => Assert.True(t.IsVoided));
        }
        finally
        {
            using var scope = factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<TicketingDbContext>();
            var ev = await db.Events.FirstAsync(e => e.Id == PaidEventId);
            var bCancel = await db.Bookings.FindAsync(bookingToCancelId);
            if (bCancel is not null)
            {
                if (bCancel.Status == BookingStatus.Confirmed) ev.AvailableTickets = Math.Min(ev.TotalTickets, ev.AvailableTickets + bCancel.Quantity);
                db.Bookings.Remove(bCancel);
            }
            await db.SaveChangesAsync();
        }
    }

    [Fact]
    public async Task DismissBookingNotifications_HidesCompletedBookingsSafely_WhilePreservingAdminHistory()
    {
        var activeConfirmedId = Guid.NewGuid();
        var cancelledId = Guid.NewGuid();
        var rejectedId = Guid.NewGuid();

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TicketingDbContext>();
            var ev = await db.Events.FirstAsync(e => e.Id == PaidEventId);

            db.Bookings.AddRange(
                new Booking
                {
                    Id = activeConfirmedId,
                    EventId = PaidEventId,
                    UserId = User1Id,
                    Quantity = 1,
                    TotalAmount = ev.Price,
                    Status = BookingStatus.Confirmed,
                    PaidAt = DateTimeOffset.UtcNow,
                    CorrelationId = "active-dismiss-test"
                },
                new Booking
                {
                    Id = cancelledId,
                    EventId = PaidEventId,
                    UserId = User1Id,
                    Quantity = 1,
                    TotalAmount = ev.Price,
                    Status = BookingStatus.Cancelled,
                    CancelledAt = DateTimeOffset.UtcNow,
                    CorrelationId = "cancelled-dismiss-test"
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

            var otherDismiss = await user2Client.PostAsync($"/bookings/{cancelledId}/dismiss", null);
            Assert.Equal(HttpStatusCode.Forbidden, otherDismiss.StatusCode);

            var dismissActive = await user1Client.PostAsync($"/bookings/{activeConfirmedId}/dismiss", null);
            Assert.Equal(HttpStatusCode.Conflict, dismissActive.StatusCode);

            var dismissOne = await user1Client.PostAsync($"/bookings/{cancelledId}/dismiss", null);
            Assert.Equal(HttpStatusCode.OK, dismissOne.StatusCode);

            var mineAfterOne = await user1Client.GetFromJsonAsync<List<BookingDetailDto>>("/bookings/mine");
            Assert.DoesNotContain(mineAfterOne!, b => b.Id == cancelledId);
            Assert.Contains(mineAfterOne!, b => b.Id == rejectedId);
            Assert.Contains(mineAfterOne!, b => b.Id == activeConfirmedId);

            var dismissAll = await user1Client.PostAsync("/bookings/dismiss-completed", null);
            Assert.Equal(HttpStatusCode.OK, dismissAll.StatusCode);

            var mineAfterAll = await user1Client.GetFromJsonAsync<List<BookingDetailDto>>("/bookings/mine");
            Assert.DoesNotContain(mineAfterAll!, b => b.Id == rejectedId || b.Id == cancelledId);
            Assert.Contains(mineAfterAll!, b => b.Id == activeConfirmedId);

            var adminBookings = await adminClient.GetFromJsonAsync<List<BookingDetailDto>>("/admin/bookings");
            Assert.Contains(adminBookings!, b => b.Id == cancelledId);
            Assert.Contains(adminBookings!, b => b.Id == rejectedId);
        }
        finally
        {
            using var scope = factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<TicketingDbContext>();
            var toRemove = await db.Bookings
                .Where(b => b.Id == activeConfirmedId || b.Id == cancelledId || b.Id == rejectedId)
                .ToListAsync();
            db.Bookings.RemoveRange(toRemove);
            await db.SaveChangesAsync();
        }
    }
}
