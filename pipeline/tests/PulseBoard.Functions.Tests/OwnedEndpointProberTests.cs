using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using PulseBoard.Monitoring.Application.Abstractions;
using PulseBoard.Monitoring.Infrastructure;
using PulseBoard.Monitoring.Infrastructure.Probing;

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

    [Theory]
    [InlineData(HttpStatusCode.MovedPermanently)]
    [InlineData(HttpStatusCode.Found)]
    [InlineData(HttpStatusCode.TemporaryRedirect)]
    [InlineData(HttpStatusCode.PermanentRedirect)]
    public async Task Owned_check_follows_one_canonical_www_redirect_and_records_the_final_result(HttpStatusCode status)
    {
        var clock = new ProbeClock();
        using var handler = new ProbeHandler(clock,
            (status, "https://www.example.test/health?ready=1"),
            (HttpStatusCode.NoContent, null));
        using var client = new HttpClient(handler);
        var prober = new HttpEndpointProber(client, clock, followCanonicalWww: true);

        var outcome = await prober.ProbeAsync(new Uri("https://example.test/health?ready=1#details"), CancellationToken.None);

        Assert.True(outcome.IsSuccess);
        Assert.Equal(204, outcome.StatusCode);
        Assert.Equal(TimeSpan.FromMilliseconds(50), outcome.ResponseTime);
        Assert.Equal(
            new[] { "https://example.test/health?ready=1#details", "https://www.example.test/health?ready=1" },
            handler.RequestedUrls);
    }

    [Theory]
    [InlineData("http://www.example.test/health?ready=1")]
    [InlineData("https://www.different.test/health?ready=1")]
    [InlineData("https://www.example.test:8443/health?ready=1")]
    [InlineData("https://user@www.example.test/health?ready=1")]
    [InlineData("https://www.example.test/other?ready=1")]
    [InlineData("https://www.example.test/health?ready=2")]
    [InlineData("/other")]
    [InlineData(null)]
    public async Task Owned_check_does_not_follow_other_redirects(string? location)
    {
        var clock = new ProbeClock();
        using var handler = new ProbeHandler(clock, (HttpStatusCode.MovedPermanently, location));
        using var client = new HttpClient(handler);
        var prober = new HttpEndpointProber(client, clock, followCanonicalWww: true);

        var outcome = await prober.ProbeAsync(new Uri("https://example.test/health?ready=1"), CancellationToken.None);

        Assert.False(outcome.IsSuccess);
        Assert.Equal(301, outcome.StatusCode);
        Assert.Single(handler.RequestedUrls);
    }

    [Fact]
    public async Task Owned_check_reports_a_second_redirect_without_following_it()
    {
        var clock = new ProbeClock();
        using var handler = new ProbeHandler(clock,
            (HttpStatusCode.MovedPermanently, "https://www.example.test/"),
            (HttpStatusCode.Found, "https://www.www.example.test/"));
        using var client = new HttpClient(handler);
        var prober = new HttpEndpointProber(client, clock, followCanonicalWww: true);

        var outcome = await prober.ProbeAsync(new Uri("https://example.test/"), CancellationToken.None);

        Assert.False(outcome.IsSuccess);
        Assert.Equal(302, outcome.StatusCode);
        Assert.Equal(2, handler.RequestedUrls.Count);
    }

    private sealed class ProbeClock : TimeProvider
    {
        private long timestamp;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => timestamp;

        public void Advance() => timestamp += TimeSpan.FromMilliseconds(25).Ticks;
    }

    private sealed class ProbeHandler(ProbeClock clock, params (HttpStatusCode Status, string? Location)[] replies)
        : HttpMessageHandler
    {
        public List<string> RequestedUrls { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.True(RequestedUrls.Count < replies.Length, "The probe sent an unexpected request.");
            var (status, location) = replies[RequestedUrls.Count];
            RequestedUrls.Add(request.RequestUri!.AbsoluteUri);
            clock.Advance();

            var response = new HttpResponseMessage(status);
            if (location is not null)
            {
                response.Headers.Location = new Uri(location, UriKind.RelativeOrAbsolute);
            }

            return Task.FromResult(response);
        }
    }
}
