using Microsoft.AspNetCore.SignalR;
using Ticket.Shared.Messaging;

namespace Ticket.Api.Hubs;

public class TicketHub : Hub
{
    public const string AdminsGroup = "Admins";

    public override async Task OnConnectedAsync()
    {
        if (Context.User?.IsInRole(UserRoles.Admin) == true)
        {
            await Groups.AddToGroupAsync(Context.ConnectionId, AdminsGroup);
        }

        await base.OnConnectedAsync();
    }
}
