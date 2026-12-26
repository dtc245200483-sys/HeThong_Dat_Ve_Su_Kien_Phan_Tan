using Ticket.Client.Services;

var builder = WebApplication.CreateBuilder(args);

var apiBaseUrl = builder.Configuration["TicketApi:BaseUrl"];
if (string.IsNullOrWhiteSpace(apiBaseUrl))
{
    apiBaseUrl = "http://localhost:5000";
}

builder.Services.AddRazorPages();
builder.Services.AddHttpClient<TicketApiClient>(client =>
{
    client.BaseAddress = new Uri(apiBaseUrl.TrimEnd('/') + "/");
    client.Timeout = TimeSpan.FromSeconds(10);
});

var app = builder.Build();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error");
}

app.UseRouting();
app.UseAuthorization();

app.MapGet("/health", () => Results.Ok(new { status = "Healthy" }));
app.MapStaticAssets();
app.MapRazorPages()
   .WithStaticAssets();

app.Run();
