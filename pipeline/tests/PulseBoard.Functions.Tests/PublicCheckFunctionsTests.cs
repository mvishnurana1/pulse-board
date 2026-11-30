using Microsoft.Azure.Functions.Worker;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using PulseBoard.Functions.Checks;
using PulseBoard.Monitoring.Application.Checks;
using PulseBoard.Monitoring.Infrastructure;
using PulseBoard.Monitoring.Infrastructure.Persistence;
using PulseBoard.SharedKernel;
using PulseBoard.SharedKernel.Messaging;

namespace PulseBoard.Functions.Tests;

public sealed class PublicCheckFunctionsTests
{
    private const string PublicConnection = "Host=localhost;Database=pulseboard_public;Username=pulseboard_public";

    [Fact]
    public async Task Disabled_public_monitoring_never_uses_the_private_database()
    {
        using var services = new PublicMonitoringServices(Configuration());
        var function = new PublicCheckFunctions(services, NullLogger<PublicCheckFunctions>.Instance);

        Assert.Null(services.CreateScope());
        Assert.Empty(await function.Schedule(new TimerInfo(), CancellationToken.None));
        await function.Run(new CheckRequest(PublicMonitor.CheckId), CancellationToken.None);
    }

    [Fact]
    public async Task Public_handlers_use_the_separate_connection_and_block_private_networks()
    {
        using var services = new PublicMonitoringServices(Configuration(PublicConnection));
        await using var scope = Assert.IsType<AsyncServiceScope>(services.CreateScope());

        var configuration = scope.ServiceProvider.GetRequiredService<IConfiguration>();
        var db = scope.ServiceProvider.GetRequiredService<MonitoringDbContext>();
        Assert.Equal(PublicConnection, db.Database.GetConnectionString());
        Assert.False(configuration.GetValue<bool>(MonitoringModule.AllowPrivateNetworksKey));
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<
            ICommandHandler<ScheduleDueChecksCommand, Result<IReadOnlyList<Guid>>>>());
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<
            ICommandHandler<RunCheckCommand, Result<CheckResultResponse>>>());
    }

    [Fact]
    public async Task Public_worker_ignores_other_check_ids_before_accessing_the_database()
    {
        using var services = new PublicMonitoringServices(Configuration(PublicConnection));
        var function = new PublicCheckFunctions(services, NullLogger<PublicCheckFunctions>.Instance);

        await function.Run(new CheckRequest(Guid.NewGuid()), new CancellationToken(canceled: true));
    }

    [Theory]
    [InlineData("pulseboard", "pulseboard_public")]
    [InlineData("pulseboard_public", "pulseboard")]
    [InlineData("pulseboard_demo", "pulseboard_demo")]
    public void Public_connection_requires_the_public_database_and_role(string database, string username)
    {
        var connection = $"Host=localhost;Database={database};Username={username}";
        Assert.Throws<InvalidOperationException>(() => new PublicMonitoringServices(Configuration(connection)));
    }

    private static IConfiguration Configuration(string? publicConnection = null) =>
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:pulseboard-db"] = "Host=localhost;Database=pulseboard;Username=private",
            [$"ConnectionStrings:{PublicMonitor.ConnectionName}"] = publicConnection,
            [MonitoringModule.AllowPrivateNetworksKey] = "true",
        }).Build();
}
