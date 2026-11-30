using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using PulseBoard.Monitoring.Application.Abstractions;
using PulseBoard.Monitoring.Infrastructure;

namespace PulseBoard.Functions.Tests;

public sealed class OwnedEndpointProberTests
{
    [Fact]
    public async Task Owned_transport_blocks_private_networks_redirects_proxies_and_cookies()
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true });
        builder.Configuration[$"ConnectionStrings:{MonitoringModule.ConnectionName}"] = "Host=localhost;Database=pulseboard";
        builder.Configuration[MonitoringModule.AllowPrivateNetworksKey] = "true";
        builder.AddMonitoringModule();
        using var host = builder.Build();

        var handlerFactory = host.Services.GetRequiredService<IHttpMessageHandlerFactory>();
        var handler = handlerFactory.CreateHandler(nameof(IOwnedEndpointProber));
        while (handler is DelegatingHandler { InnerHandler: { } inner })
        {
            handler = inner;
        }

        var transport = Assert.IsType<SocketsHttpHandler>(handler);
        Assert.False(transport.AllowAutoRedirect);
        Assert.False(transport.UseProxy);
        Assert.False(transport.UseCookies);

        var prober = host.Services.GetRequiredService<IOwnedEndpointProber>();
        var outcome = await prober.ProbeAsync(new Uri("http://127.0.0.1:1/"), CancellationToken.None);
        Assert.False(outcome.IsSuccess);
        Assert.StartsWith("Blocked:", outcome.Error);
    }
}
