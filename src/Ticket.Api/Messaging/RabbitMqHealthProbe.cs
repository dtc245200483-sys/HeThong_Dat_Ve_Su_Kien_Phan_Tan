using Microsoft.Extensions.Options;
using RabbitMQ.Client;
using Ticket.Shared.Messaging;

namespace Ticket.Api.Messaging;

public record RabbitMqHealthResult(bool IsHealthy, string? Error);

public interface IRabbitMqHealthProbe
{
    Task<RabbitMqHealthResult> CheckAsync(CancellationToken cancellationToken = default);
}

public sealed class RabbitMqHealthProbe(IOptions<RabbitMqOptions> options) : IRabbitMqHealthProbe
{
    private readonly RabbitMqOptions _options = options.Value;

    public async Task<RabbitMqHealthResult> CheckAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var factory = new ConnectionFactory
            {
                HostName = _options.Host,
                Port = _options.Port,
                UserName = _options.UserName,
                Password = _options.Password,
                VirtualHost = _options.VirtualHost,
                RequestedConnectionTimeout = TimeSpan.FromSeconds(3),
                SocketReadTimeout = TimeSpan.FromSeconds(3),
                SocketWriteTimeout = TimeSpan.FromSeconds(3)
            };

            await using var connection = await factory.CreateConnectionAsync(cancellationToken);
            await using var channel = await connection.CreateChannelAsync(cancellationToken: cancellationToken);
            return new RabbitMqHealthResult(true, null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            return new RabbitMqHealthResult(false, ex.Message);
        }
    }
}
