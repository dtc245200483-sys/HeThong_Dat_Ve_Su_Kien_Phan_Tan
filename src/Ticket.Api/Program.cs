using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi;
using Serilog;
using Ticket.Api.Auth;
using Ticket.Api.Endpoints;
using Ticket.Api.Hubs;
using Ticket.Api.Messaging;
using Ticket.Api.Middleware;
using Ticket.Api.Services;
using Ticket.Shared.Data;
using Ticket.Shared.Entities;
using Ticket.Shared.Messaging;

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

builder.Services.Configure<JwtOptions>(
    builder.Configuration.GetSection(JwtOptions.SectionName));
builder.Services.Configure<SeedOptions>(
    builder.Configuration.GetSection(SeedOptions.SectionName));
builder.Services.Configure<AuthSecurityOptions>(
    builder.Configuration.GetSection(AuthSecurityOptions.SectionName));
builder.Services.Configure<PaymentOptions>(
    builder.Configuration.GetSection(PaymentOptions.SectionName));
builder.Services.AddScoped<JwtTokenService>();
builder.Services.AddScoped<PaymentService>();

var jwtSection = builder.Configuration.GetSection(JwtOptions.SectionName);
var jwtKey = jwtSection["Key"] ?? string.Empty;
var jwtIssuer = jwtSection["Issuer"] ?? "Ticket.Api";
var jwtAudience = jwtSection["Audience"] ?? "Ticket.Client";

var seedSection = builder.Configuration.GetSection(SeedOptions.SectionName);
if (!builder.Environment.IsDevelopment() && !builder.Environment.IsEnvironment("Testing"))
{
    if (Encoding.UTF8.GetByteCount(jwtKey) < 32)
    {
        throw new InvalidOperationException("Jwt:Key must be at least 32 bytes in non-development environments.");
    }

    if (string.IsNullOrWhiteSpace(seedSection["DemoPassword"]) ||
        string.IsNullOrWhiteSpace(seedSection["AdminPassword"]))
    {
        throw new InvalidOperationException("Seed:DemoPassword and Seed:AdminPassword must be configured in non-development environments.");
    }
}

if (Encoding.UTF8.GetByteCount(jwtKey) < 32)
{
    throw new InvalidOperationException("Jwt:Key must be configured and at least 32 bytes long.");
}

builder.Services
    .AddIdentityCore<User>(options =>
    {
        options.Password.RequireDigit = true;
        options.Password.RequireLowercase = true;
        options.Password.RequireUppercase = false;
        options.Password.RequireNonAlphanumeric = false;
        options.Password.RequiredLength = 6;
        options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
        options.Lockout.MaxFailedAccessAttempts = 5;
        options.Lockout.AllowedForNewUsers = true;
        options.User.RequireUniqueEmail = true;
    })
    .AddRoles<IdentityRole<Guid>>()
    .AddEntityFrameworkStores<TicketingDbContext>()
    .AddDefaultTokenProviders();

builder.Services
    .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = jwtIssuer,
            ValidateAudience = true,
            ValidAudience = jwtAudience,
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtKey)),
            ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
            ClockSkew = TimeSpan.FromMinutes(1)
        };

        options.Events = new JwtBearerEvents
        {
            OnMessageReceived = context =>
            {
                if (context.Request.Query.TryGetValue("access_token", out var accessToken) &&
                    !string.IsNullOrWhiteSpace(accessToken) &&
                    context.HttpContext.Request.Path.StartsWithSegments("/hubs/tickets"))
                {
                    context.Token = accessToken;
                }

                return Task.CompletedTask;
            },
            OnTokenValidated = async context =>
            {
                var tokenUse = context.Principal?.FindFirstValue("token_use");
                if (string.Equals(tokenUse, "signalr", StringComparison.OrdinalIgnoreCase) &&
                    !context.HttpContext.Request.Path.StartsWithSegments("/hubs/tickets"))
                {
                    context.Fail("Token chỉ có hiệu lực cho kết nối SignalR.");
                    return;
                }

                var userId = context.Principal?.GetUserId();
                var stampClaim = context.Principal?.FindFirstValue("security_stamp");
                if (!userId.HasValue || string.IsNullOrEmpty(stampClaim))
                {
                    context.Fail("Token thiếu thông tin định danh.");
                    return;
                }

                var userManager = context.HttpContext.RequestServices.GetRequiredService<UserManager<User>>();
                var user = await userManager.FindByIdAsync(userId.Value.ToString());
                if (user is null ||
                    !string.Equals(user.SecurityStamp ?? string.Empty, stampClaim, StringComparison.Ordinal) ||
                    await userManager.IsLockedOutAsync(user))
                {
                    context.Fail("Tài khoản đã bị khóa hoặc phiên đăng nhập đã bị thu hồi.");
                }
            }
        };
    });

builder.Services.AddAuthorizationBuilder()
    .AddPolicy("AdminOnly", policy => policy.RequireRole(UserRoles.Admin));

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

    options.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
    {
        Type = SecuritySchemeType.Http,
        Scheme = "bearer",
        BearerFormat = "JWT",
        In = ParameterLocation.Header,
        Name = "Authorization",
        Description = "Dán chuỗi accessToken nhận từ POST /auth/login (không cần gõ thêm chữ Bearer)."
    });

    options.AddSecurityRequirement(document => new OpenApiSecurityRequirement
    {
        [new OpenApiSecuritySchemeReference("Bearer", document)] = []
    });
});

var allowedOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>();
builder.Services.AddCors(options =>
{
    options.AddDefaultPolicy(policy =>
    {
        if (allowedOrigins is { Length: > 0 })
        {
            policy.WithOrigins(allowedOrigins)
                  .AllowAnyMethod()
                  .AllowAnyHeader()
                  .AllowCredentials();
        }
        else if (builder.Environment.IsDevelopment() || builder.Environment.IsEnvironment("Testing"))
        {
            policy.SetIsOriginAllowed(_ => true)
                  .AllowAnyMethod()
                  .AllowAnyHeader()
                  .AllowCredentials();
        }
        else
        {
            policy.WithOrigins("http://localhost:5001", "http://ticket-client:8080")
                  .AllowAnyMethod()
                  .AllowAnyHeader()
                  .AllowCredentials();
        }
    });
});

var app = builder.Build();

await SeedDatabaseWithRetryAsync(app);

app.UseCors();
app.UseMiddleware<CorrelationIdMiddleware>();
app.UseAuthentication();
app.UseAuthorization();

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

app.MapAuthEndpoints();
app.MapEventEndpoints();
app.MapUserEndpoints();
app.MapBookingEndpoints();
app.MapPaymentEndpoints();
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
    var userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
    var roleManager = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>();
    var seedOptions = scope.ServiceProvider.GetRequiredService<IOptions<SeedOptions>>().Value;

    for (var attempt = 1; attempt <= maxAttempts; attempt++)
    {
        try
        {
            await DatabaseSeeder.SeedAsync(db, userManager, roleManager, seedOptions);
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
            if (app.Environment.IsEnvironment("Testing") || !app.Environment.IsDevelopment())
            {
                throw;
            }
            return;
        }
    }
}

public partial class Program;
