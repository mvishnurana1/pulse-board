using System.Text.Json.Serialization;
using DnsClient;
using Npgsql;
using PulseBoard.Api.Auth;
using PulseBoard.Api.Common;
using PulseBoard.Api.Realtime;
using PulseBoard.Api.Workspace;
using PulseBoard.Incidents.Infrastructure;
using PulseBoard.Monitoring.Application.Checks;
using PulseBoard.Monitoring.Infrastructure;
using PulseBoard.SharedKernel;
using PulseBoard.SharedKernel.Messaging;
using Scalar.AspNetCore;

var builder = WebApplication.CreateBuilder(args);

var publicDashboard = builder.Configuration.GetValue<bool>("PublicDashboard:Enabled") ||
    builder.Configuration.GetValue<bool>("Demo:Enabled");
if (publicDashboard)
{
    var connection = new NpgsqlConnectionStringBuilder(
        builder.Configuration.GetConnectionString(MonitoringModule.ConnectionName) ?? string.Empty);
    if (connection.Database != PublicMonitor.DatabaseName ||
        connection.Username != PublicMonitor.DatabaseName ||
        builder.Configuration.GetValue<bool>(MonitoringModule.AllowPrivateNetworksKey))
    {
        throw new InvalidOperationException(
            "The public dashboard requires the pulseboard_public database and user with private-network probing disabled.");
    }
}

var adminAuth = AdminAuthentication.Configure(builder, publicDashboard);
builder.Services.AddSingleton(new WorkspaceOptions(publicDashboard, adminAuth is not null));
if (adminAuth is not null)
{
    builder.Services.AddSingleton<ILookupClient>(_ => new LookupClient(new LookupClientOptions
    {
        Timeout = TimeSpan.FromSeconds(3),
        Retries = 0,
        UseCache = false,
        ContinueOnEmptyResponse = false,
    }));
    builder.Services.AddScoped<WorkspaceCheckPolicy>();
}
else
{
    builder.Services.AddHttpContextAccessor();
    builder.Services.AddScoped(services =>
        services.GetRequiredService<IHttpContextAccessor>().HttpContext is null
            ? new WorkspaceScope(IsRestricted: false, OwnerId: null, IncludeLegacy: false)
            : new WorkspaceScope(IsRestricted: true, OwnerId: null, IncludeLegacy: true));
}
builder.AddServiceDefaults();

// Modules
builder.AddMonitoringModule();
builder.AddMonitoringOutboxProcessor(); // The API hosts the event subscribers, so it publishes the outbox.
builder.AddIncidentsModule();

// Web
builder.Services
    .AddControllers(options =>
    {
        if (publicDashboard)
        {
            options.Filters.Add<PublicDashboardReadOnlyFilter>();
        }
    })
    .AddJsonOptions(options => options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<GlobalExceptionHandler>();
builder.Services.AddOpenApi();

// Real-time: the API's own integration event handlers (the SignalR notifier).
builder.Services.AddSignalR();
builder.Services.AddHandlersFromAssembly(typeof(ChecksHub).Assembly);

var app = builder.Build();

app.UseExceptionHandler();
app.UseStatusCodePages();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
    app.MapScalarApiReference(); // Interactive API docs at /scalar
    await app.Services.MigrateMonitoringDatabaseAsync();
    await app.Services.MigrateIncidentsDatabaseAsync();
}

// In development the Angular dev server proxies plain-HTTP requests to the API. Redirecting them to HTTPS
// sends the browser to a different origin, which fails CORS. TLS is terminated at the edge in production.
if (!app.Environment.IsDevelopment() && adminAuth is null)
{
    app.UseHttpsRedirection();
}

adminAuth?.Use(app);
app.UseAuthorization();

var controllers = app.MapControllers();
var checksHub = app.MapHub<ChecksHub>(ChecksHub.Path, options =>
    options.CloseOnAuthenticationExpiration = adminAuth is not null);
if (adminAuth is not null)
{
    controllers.RequireAuthorization();
    checksHub.RequireAuthorization();
    AdminAuthentication.MapEndpoints(app);
}
app.MapDefaultEndpoints();

app.Run();
