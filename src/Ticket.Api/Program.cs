using Ticket.Api.Endpoints;
using Ticket.Api.Hubs;
using Ticket.Api.Messaging;
using Ticket.Api.Middleware;
using Ticket.Shared.Data;
using Ticket.Shared.Messaging;
using Microsoft.EntityFrameworkCore;
using Microsoft.OpenApi;
using Serilog;

if (args.Contains("--healthcheck", StringComparer.OrdinalIgnoreCase))
{
    using var hc = new HttpClient { Timeout = TimeSpan.FromSeconds(4) };
    using var resp = await hc.GetAsync("http://127.0.0.1:8080/health");
    return resp.IsSuccessStatusCode ? 0 : 1;
}

var builder = WebApplication.CreateBuilder(args);

builder.Host.UseSerilog((context, configuration) => configuration
    .ReadFrom.Configuration(context.Configuration)
    .MinimumLevel.Override("Microsoft.EntityFrameworkCore", Serilog.Events.LogEventLevel.Warning)
    .Enrich.FromLogContext()
    .WriteTo.Console(outputTemplate: "[{Timestamp:HH:mm:ss} {Level:u3}] {SourceContext} {CorrelationId} {Message:lj}{NewLine}{Exception}"));

var connectionString = builder.Configuration.GetConnectionString("DefaultConnection");
if (!builder.Environment.IsEnvironment("Testing") && string.IsNullOrWhiteSpace(connectionString))
{
    throw new InvalidOperationException(
        "Missing ConnectionStrings:DefaultConnection configuration. Set it via environment variables or appsettings.");
}

builder.Services.AddDbContext<TicketingDbContext>(options =>
    options.UseSqlServer(connectionString ?? "Server=localhost;", sqlOptions =>
        sqlOptions.EnableRetryOnFailure(
            maxRetryCount: 5,
            maxRetryDelay: TimeSpan.FromSeconds(10),
            errorNumbersToAdd: null)));

builder.Services.Configure<RabbitMqOptions>(
    builder.Configuration.GetSection(RabbitMqOptions.SectionName));
builder.Services.AddSingleton<IRabbitMqPublisher, RabbitMqPublisher>();
builder.Services.AddSingleton<IRabbitMqHealthProbe, RabbitMqHealthProbe>();
builder.Services.AddSingleton<IDlqAdminService, RabbitMqDlqAdminService>();

if (builder.Configuration.GetValue("Outbox:Enabled", true) &&
    !builder.Environment.IsEnvironment("Testing"))
{
    builder.Services.AddHostedService<OutboxPublisherWorker>();
}

if (!builder.Environment.IsEnvironment("Testing"))
{
    builder.Services.AddHostedService<RealtimeNotificationWorker>();
}

builder.Services.AddSignalR();

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options =>
{
    options.SwaggerDoc("v1", new OpenApiInfo
    {
        Title = "Event Ticketing API",
        Version = "v1",
        Description = "API tra cứu sự kiện và gửi yêu cầu đặt vé bất đồng bộ."
    });
});

builder.Services.AddCors(options =>
{
    options.AddDefaultPolicy(policy =>
        policy.SetIsOriginAllowed(_ => true)
              .AllowAnyMethod()
              .AllowAnyHeader()
              .AllowCredentials());
});

var app = builder.Build();

await SeedDatabaseWithRetryAsync(app);

app.UseCors();
app.UseMiddleware<CorrelationIdMiddleware>();

if (app.Configuration.GetValue("Swagger:Enabled", true))
{
    app.UseSwagger();
    app.UseSwaggerUI(options =>
    {
        options.SwaggerEndpoint("/swagger/v1/swagger.json", "Event Ticketing API v1");
    });
}

app.MapGet("/", () => Results.Redirect("/swagger")).ExcludeFromDescription();
app.MapGet("/health", async (
    TicketingDbContext db,
    IRabbitMqHealthProbe rabbitProbe,
    CancellationToken ct) =>
{
    var canConnectDb = await db.Database.CanConnectAsync(ct);
    var rabbitHealth = await rabbitProbe.CheckAsync(ct);

    if (!canConnectDb || !rabbitHealth.IsHealthy)
    {
        return Results.Json(
            new
            {
                status = "Unhealthy",
                database = canConnectDb ? "Connected" : "Disconnected",
                rabbitMq = rabbitHealth.IsHealthy ? "Connected" : $"Disconnected: {rabbitHealth.Error}"
            },
            statusCode: StatusCodes.Status503ServiceUnavailable);
    }

    var pendingOutbox = await db.OutboxMessages.CountAsync(m => m.PublishedAt == null && !m.IsFailed, ct);
    var failedOutbox = await db.OutboxMessages.CountAsync(m => m.IsFailed, ct);
    return Results.Ok(new
    {
        status = "Healthy",
        database = "Connected",
        rabbitMq = "Connected",
        pendingOutboxMessages = pendingOutbox,
        failedOutboxMessages = failedOutbox
    });
})
.WithTags("Health")
.WithSummary("Kiểm tra tình trạng kết nối SQL Server, RabbitMQ và hàng đợi Outbox");

app.MapEventEndpoints();
app.MapUserEndpoints();
app.MapBookingEndpoints();
app.MapSystemEndpoints();
app.MapAdminEndpoints();
app.MapHub<TicketHub>("/hubs/tickets");

await app.RunAsync();
return 0;

static async Task SeedDatabaseWithRetryAsync(WebApplication app)
{
    const int maxAttempts = 10;
    var retryDelay = TimeSpan.FromSeconds(3);

    using var scope = app.Services.CreateScope();
    var logger = scope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("DatabaseSeeder");
    var db = scope.ServiceProvider.GetRequiredService<TicketingDbContext>();

    for (var attempt = 1; attempt <= maxAttempts; attempt++)
    {
        try
        {
            await DatabaseSeeder.SeedAsync(db);
            logger.LogInformation("Database initialized and seeded successfully.");
            return;
        }
        catch (Exception ex) when (attempt < maxAttempts && !app.Environment.IsEnvironment("Testing"))
        {
            logger.LogWarning(
                ex,
                "Database seed attempt {Attempt}/{MaxAttempts} failed. Retrying in {DelaySeconds}s...",
                attempt, maxAttempts, retryDelay.TotalSeconds);
            await Task.Delay(retryDelay);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Could not seed database after {Attempts} attempts.", attempt);
            return;
        }
    }
}

public partial class Program;
