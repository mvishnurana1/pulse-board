using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using PulseBoard.Monitoring.Application.Checks;
using PulseBoard.Monitoring.Infrastructure;

namespace PulseBoard.Functions.Checks;

/// <summary>Keeps public command handlers and their database pool separate from private monitoring.</summary>
public sealed class PublicMonitoringServices : IDisposable
{
    private readonly IHost? _host;

    public PublicMonitoringServices(IConfiguration configuration)
    {
        var connection = configuration.GetConnectionString(PublicMonitor.ConnectionName);
        if (string.IsNullOrWhiteSpace(connection))
        {
            return;
        }

        var connectionSettings = new NpgsqlConnectionStringBuilder(connection);
        if (connectionSettings.Database != PublicMonitor.DatabaseName ||
            connectionSettings.Username != PublicMonitor.DatabaseName)
        {
            throw new InvalidOperationException("Public monitoring requires the dedicated PulseBoard public database and role.");
        }

        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true });
        builder.Configuration[$"ConnectionStrings:{MonitoringModule.ConnectionName}"] = connection;
        builder.Configuration[MonitoringModule.AllowPrivateNetworksKey] = "false";
        builder.AddMonitoringModule();
        _host = builder.Build();
    }

    public AsyncServiceScope? CreateScope() => _host?.Services.CreateAsyncScope();

    public void Dispose() => _host?.Dispose();
}
