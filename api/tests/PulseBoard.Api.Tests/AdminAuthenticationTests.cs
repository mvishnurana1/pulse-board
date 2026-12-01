using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication.OAuth;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PulseBoard.Api.Realtime;
using PulseBoard.Incidents.Domain.Incidents;
using PulseBoard.Incidents.Infrastructure.Persistence;
using PulseBoard.Monitoring.Contracts;
using PulseBoard.Monitoring.Domain.Checks;
using PulseBoard.Monitoring.Infrastructure.Persistence;
using PulseBoard.SharedKernel;
using PulseBoard.SharedKernel.Messaging;
using Testcontainers.PostgreSql;

namespace PulseBoard.Api.Tests;

public sealed class AdminAuthenticationTests
{
    private const string PublicOrigin = "https://pulseboard.example";
    private const string PublicEndpoint = "https://google.com/";

    [Fact]
    public async Task Anonymous_admin_endpoints_require_a_session()
    {
        await using var factory = new AdminApiFactory();
        using var client = CreateClient(factory);

        using var session = await client.GetAsync("/admin/auth/session");
        using var api = await client.GetAsync("/admin/api/demo");
        using var hub = await SendAsync(client, HttpMethod.Post, "/admin/hubs/checks/negotiate", origin: PublicOrigin);

        Assert.Equal(HttpStatusCode.Unauthorized, session.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, api.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, hub.StatusCode);
    }

    [Theory]
    [InlineData("legacy-owner", 42L, true)]
    [InlineData("new-account", 43L, false)]
    public async Task Any_valid_GitHub_account_can_open_its_workspace_and_sign_out(
        string code, long ownerId, bool includeLegacy)
    {
        await using var factory = new AdminApiFactory();
        using var client = CreateClient(factory);
        var challenge = await StartSignInAsync(client);
        using var callback = await SendAsync(client, HttpMethod.Get,
            CallbackUrl(challenge.State, code), challenge.CorrelationCookie);

        Assert.Equal(HttpStatusCode.Redirect, callback.StatusCode);
        Assert.Equal("/admin/", callback.Headers.Location?.OriginalString);
        var cookie = Assert.Single(callback.Headers.GetValues("Set-Cookie"),
            value => value.StartsWith("__Secure-PulseBoardAdmin=", StringComparison.Ordinal));
        Assert.Contains("secure", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("path=/admin", cookie, StringComparison.OrdinalIgnoreCase);
        var sessionCookie = cookie.Split(';')[0];

        using var session = await SendAsync(client, HttpMethod.Get, "/admin/auth/session", sessionCookie);
        using var api = await SendAsync(client, HttpMethod.Get, "/admin/api/workspace", sessionCookie);
        using var wrongOrigin = await SendAsync(
            client, HttpMethod.Post, "/admin/auth/logout", sessionCookie, "https://other.example");
        using var logout = await SendAsync(
            client, HttpMethod.Post, "/admin/auth/logout", sessionCookie, PublicOrigin);

        Assert.Equal(HttpStatusCode.NoContent, session.StatusCode);
        Assert.Equal(new WorkspaceScope(true, ownerId, includeLegacy), Assert.Single(factory.WorkspaceScopes));
        Assert.Equal(HttpStatusCode.OK, api.StatusCode);
        Assert.Contains("\"githubSignInEnabled\":true", await api.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Forbidden, wrongOrigin.StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, logout.StatusCode);
        Assert.Equal("/", logout.Headers.Location?.OriginalString);
        Assert.Contains(logout.Headers.GetValues("Set-Cookie"),
            value => value.StartsWith("__Secure-PulseBoardAdmin=;", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("missing-id", true)]
    [InlineData("invalid-id", true)]
    [InlineData("legacy-owner", false)]
    public async Task Sign_in_requires_a_positive_numeric_identity_and_valid_state(string code, bool validState)
    {
        await using var factory = new AdminApiFactory();
        using var client = CreateClient(factory);
        var challenge = await StartSignInAsync(client);
        using var response = await SendAsync(client, HttpMethod.Get,
            CallbackUrl(validState ? challenge.State : "invalid", code), challenge.CorrelationCookie);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.False(response.Headers.TryGetValues("Set-Cookie", out var cookies) &&
            cookies.Any(value => value.StartsWith("__Secure-PulseBoardAdmin=", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Workspace_realtime_events_are_delivered_only_to_their_owners()
    {
        var hub = new RecordingHub();
        await using var factory = new AdminApiFactory(hub);
        using var scope = factory.Services.CreateScope();
        var services = scope.ServiceProvider;
        var check = Guid.NewGuid();
        var now = DateTimeOffset.UnixEpoch;

        await services.GetRequiredService<IIntegrationEventHandler<CheckResultRecordedIntegrationEvent>>()
            .HandleAsync(new(Guid.NewGuid(), now, check, Guid.NewGuid(), "Check", "Up", true, 200, 1, null, 0, 43),
                CancellationToken.None);
        await services.GetRequiredService<IIntegrationEventHandler<CheckWentDownIntegrationEvent>>()
            .HandleAsync(new(Guid.NewGuid(), now, check, "Check", "https://example.com", 3, "Unavailable", 43),
                CancellationToken.None);
        await services.GetRequiredService<IIntegrationEventHandler<CheckRecoveredIntegrationEvent>>()
            .HandleAsync(new(Guid.NewGuid(), now, check, "Shared check"), CancellationToken.None);

        Assert.Collection(hub.Recipients,
            recipients => Assert.Equal("43", Assert.Single(recipients)),
            recipients => Assert.Equal("43", Assert.Single(recipients)),
            recipients => Assert.Equal("42", Assert.Single(recipients)));
    }

    [Fact]
    public async Task Workspace_requests_can_only_read_and_mutate_their_own_data()
    {
        var suppliedConnection = Environment.GetEnvironmentVariable("PULSEBOARD_WORKSPACE_TEST_CONNECTION");
        await using var container = suppliedConnection is null
            ? new PostgreSqlBuilder("postgres:17-alpine").Build()
            : null;
        if (container is not null)
        {
            await container.StartAsync();
        }

        await using var factory = new AdminApiFactory(
            connection: suppliedConnection ?? container!.GetConnectionString());
        using var client = CreateClient(factory);
        var fixtures = await SeedWorkspacesAsync(factory);
        var legacyOwner = await SignInAsync(client, "legacy-owner");
        var newAccount = await SignInAsync(client, "new-account");

        Assert.Equal(new[] { "Legacy", "Owner" }, await CheckNamesAsync(client, legacyOwner));
        Assert.Equal(new[] { "New" }, await CheckNamesAsync(client, newAccount));

        using var ownResults = await SendAsync(client, HttpMethod.Get, $"/admin/api/checks/{fixtures.OwnedCheck}/results", newAccount);
        using var foreignResults = await SendAsync(client, HttpMethod.Get, $"/admin/api/checks/{fixtures.LegacyCheck}/results", newAccount);
        using var foreignDelete = await SendAsync(client, HttpMethod.Delete, $"/admin/api/checks/{fixtures.OwnedCheck}", legacyOwner, PublicOrigin);
        using var ownUpdate = await SendAsync(
            client, HttpMethod.Put, $"/admin/api/checks/{fixtures.OwnedCheck}", newAccount, PublicOrigin,
            CheckContent("  example.org/health?next=https://example.net/  "));
        using var ownCreate = await SendAsync(
            client, HttpMethod.Post, "/admin/api/checks", newAccount, PublicOrigin, CheckContent("google.com"));
        using var ownIncident = await SendAsync(client, HttpMethod.Get, $"/admin/api/incidents/{fixtures.OwnedIncident}", newAccount);
        using var hiddenIncident = await SendAsync(client, HttpMethod.Get, $"/admin/api/incidents/{fixtures.LegacyIncident}", newAccount);
        using var resolve = await SendAsync(client, HttpMethod.Post, $"/admin/api/incidents/{fixtures.OwnedIncident}/resolve", legacyOwner, PublicOrigin);

        Assert.Equal(HttpStatusCode.OK, ownResults.StatusCode);
        Assert.Single((await ownResults.Content.ReadFromJsonAsync<JsonElement>()).EnumerateArray());
        Assert.Equal(HttpStatusCode.NotFound, foreignResults.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, foreignDelete.StatusCode);
        Assert.Equal(HttpStatusCode.OK, ownUpdate.StatusCode);
        Assert.Equal(
            "https://example.org/health?next=https://example.net/",
            (await ownUpdate.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("url").GetString());
        Assert.Equal(HttpStatusCode.Created, ownCreate.StatusCode);
        Assert.Equal(PublicEndpoint, (await ownCreate.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("url").GetString());
        Assert.Equal(new[] { "Legacy", "Owner" }, await CheckNamesAsync(client, legacyOwner));
        Assert.Equal(HttpStatusCode.OK, ownIncident.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, hiddenIncident.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, resolve.StatusCode);
    }

    [Theory]
    [InlineData("file:///example", 60, "Workspace.Endpoint")]
    [InlineData("//example.org", 60, "Workspace.Endpoint")]
    [InlineData("example.org/health check", 60, "Workspace.Endpoint")]
    [InlineData("https://example.org:8443/", 60, "Workspace.Endpoint")]
    [InlineData("https://name:password@example.org/", 60, "Workspace.Endpoint")]
    [InlineData("http://127.0.0.1/", 60, "Workspace.Endpoint")]
    [InlineData("http://localhost/", 60, "Workspace.Hostname")]
    [InlineData(PublicEndpoint, 30, "Workspace.Interval")]
    public async Task Create_rejects_unsupported_endpoints_and_intervals(string url, int intervalSeconds, string code)
    {
        await using var factory = new AdminApiFactory();
        using var client = CreateClient(factory);
        var cookie = await SignInAsync(client, "new-account");

        using var invalid = await SendAsync(
            client, HttpMethod.Post, "/admin/api/checks", cookie, PublicOrigin, CheckContent(url, intervalSeconds));
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        var problem = await invalid.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(code, problem.GetProperty("code").GetString());
    }

    private static JsonContent CheckContent(string url, int intervalSeconds = 60) =>
        JsonContent.Create(new { name = "Public website", url, intervalSeconds, failureThreshold = 3 });

    private static async Task<(Guid LegacyCheck, Guid OwnedCheck, Guid LegacyIncident, Guid OwnedIncident)> SeedWorkspacesAsync(
        AdminApiFactory factory)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var monitoring = scope.ServiceProvider.GetRequiredService<MonitoringDbContext>();
        var incidents = scope.ServiceProvider.GetRequiredService<IncidentsDbContext>();
        await monitoring.Database.MigrateAsync();
        await incidents.Database.MigrateAsync();

        var now = DateTimeOffset.UtcNow;
        const string url = "https://example.com/";
        var legacy = Check.Create("Legacy", url, TimeSpan.FromMinutes(1), 3, now).Value;
        var owner = Check.Create("Owner", url, TimeSpan.FromMinutes(1), 3, now, 42).Value;
        var newlyOwned = Check.Create("New", url, TimeSpan.FromMinutes(1), 3, now, 43).Value;
        monitoring.Checks.AddRange(legacy, owner, newlyOwned);
        monitoring.CheckResults.Add(newlyOwned.RecordResult(CheckOutcome.Success(200, TimeSpan.FromMilliseconds(10)), now).Value);
        await monitoring.SaveChangesAsync();

        var legacyIncident = Incident.Open(legacy.Id, legacy.Name, url, 3, null, now);
        var ownedIncident = Incident.Open(newlyOwned.Id, newlyOwned.Name, url, 3, null, now, 43);
        incidents.Incidents.AddRange(legacyIncident, ownedIncident);
        await incidents.SaveChangesAsync();
        return (legacy.Id, newlyOwned.Id, legacyIncident.Id, ownedIncident.Id);
    }

    private static async Task<string> SignInAsync(HttpClient client, string code)
    {
        var challenge = await StartSignInAsync(client);
        using var callback = await SendAsync(client, HttpMethod.Get,
            CallbackUrl(challenge.State, code), challenge.CorrelationCookie);
        Assert.Equal(HttpStatusCode.Redirect, callback.StatusCode);
        return Assert.Single(callback.Headers.GetValues("Set-Cookie"),
            value => value.StartsWith("__Secure-PulseBoardAdmin=", StringComparison.Ordinal)).Split(';')[0];
    }

    private static async Task<string[]> CheckNamesAsync(HttpClient client, string cookie)
    {
        using var response = await SendAsync(client, HttpMethod.Get, "/admin/api/checks", cookie);
        response.EnsureSuccessStatusCode();
        var data = await response.Content.ReadFromJsonAsync<JsonElement>();
        return data.EnumerateArray().Select(check => check.GetProperty("name").GetString()!).ToArray();
    }

    private static HttpClient CreateClient(AdminApiFactory factory) =>
        factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("http://private-upstream.example"),
            AllowAutoRedirect = false,
            HandleCookies = false,
        });

    private static async Task<(string State, string CorrelationCookie)> StartSignInAsync(HttpClient client)
    {
        using var response = await client.GetAsync("/admin/auth/login?returnUrl=https://other.example");
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        var redirect = response.Headers.Location;
        Assert.NotNull(redirect);
        Assert.Equal("github.com", redirect.Host);
        var parameters = QueryHelpers.ParseQuery(redirect.Query);
        Assert.Equal(PublicOrigin + "/admin/auth/callback", parameters["redirect_uri"].ToString());
        Assert.Equal("S256", parameters["code_challenge_method"].ToString());
        Assert.NotEmpty(parameters["code_challenge"].ToString());
        var cookie = Assert.Single(response.Headers.GetValues("Set-Cookie"));
        return (parameters["state"].ToString(), cookie.Split(';')[0]);
    }

    private static string CallbackUrl(string state, string code) =>
        QueryHelpers.AddQueryString("/admin/auth/callback", new Dictionary<string, string?>
        {
            ["state"] = state,
            ["code"] = code,
        });

    private static async Task<HttpResponseMessage> SendAsync(
        HttpClient client, HttpMethod method, string path, string? cookie = null, string? origin = null,
        HttpContent? content = null)
    {
        using var request = new HttpRequestMessage(method, path) { Content = content };
        if (cookie is not null)
        {
            request.Headers.Add("Cookie", cookie);
        }

        if (origin is not null)
        {
            request.Headers.Add("Origin", origin);
        }

        return await client.SendAsync(request);
    }

    private sealed class AdminApiFactory(RecordingHub? hub = null, string? connection = null)
        : WebApplicationFactory<Program>
    {
        public ConcurrentQueue<WorkspaceScope> WorkspaceScopes { get; } = new();

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Production");
            builder.UseSetting("AdminAuth:Enabled", "true");
            builder.UseSetting("AdminAuth:PublicOrigin", PublicOrigin);
            builder.UseSetting("AdminAuth:GitHub:ClientId", "test-client-id");
            builder.UseSetting("AdminAuth:GitHub:ClientSecret", "test-client-secret");
            builder.UseSetting("AdminAuth:LegacyOwnerIds:0", "42");
            builder.UseSetting("AdminAuth:DataProtectionPath", Path.GetTempPath());
            builder.UseSetting("ConnectionStrings:pulseboard-db",
                connection ?? "Host=localhost;Port=1;Database=test;Timeout=1");
            builder.ConfigureTestServices(services =>
            {
                services.AddSingleton<IDataProtectionProvider, EphemeralDataProtectionProvider>();
                services.AddSingleton<IStartupFilter>(new CaptureWorkspaceScope(WorkspaceScopes));
                if (hub is not null)
                {
                    services.AddSingleton<IHubContext<ChecksHub, IChecksClient>>(hub);
                }
                services.Configure<OAuthOptions>("GitHub", options =>
                    options.BackchannelHttpHandler = new StubGitHub());
            });
        }
    }

    private sealed class RecordingHub : IHubContext<ChecksHub, IChecksClient>, IHubClients<IChecksClient>, IChecksClient
    {
        public List<IReadOnlyList<string>> Recipients { get; } = [];

        IHubClients<IChecksClient> IHubContext<ChecksHub, IChecksClient>.Clients => this;
        IGroupManager IHubContext<ChecksHub, IChecksClient>.Groups => throw new NotSupportedException();
        public IChecksClient All => throw new InvalidOperationException("Workspace events must never be broadcast.");

        public IChecksClient User(string userId) => Users([userId]);

        public IChecksClient Users(IReadOnlyList<string> userIds)
        {
            Recipients.Add(userIds);
            return this;
        }

        public IChecksClient AllExcept(IReadOnlyList<string> excludedConnectionIds) => throw new NotSupportedException();
        public IChecksClient Client(string connectionId) => throw new NotSupportedException();
        public IChecksClient Clients(IReadOnlyList<string> connectionIds) => throw new NotSupportedException();
        public IChecksClient Group(string groupName) => throw new NotSupportedException();
        public IChecksClient Groups(IReadOnlyList<string> groupNames) => throw new NotSupportedException();
        public IChecksClient GroupExcept(string groupName, IReadOnlyList<string> excludedConnectionIds) =>
            throw new NotSupportedException();

        public Task CheckResultRecorded(CheckResultRecordedIntegrationEvent update) => Task.CompletedTask;
        public Task CheckWentDown(CheckWentDownIntegrationEvent update) => Task.CompletedTask;
        public Task CheckRecovered(CheckRecoveredIntegrationEvent update) => Task.CompletedTask;
    }

    private sealed class CaptureWorkspaceScope(ConcurrentQueue<WorkspaceScope> scopes) : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(async (context, invokeNext) =>
            {
                await invokeNext(context);
                if (context.Request.Path == "/admin/auth/session" && context.Response.StatusCode == 204)
                {
                    scopes.Enqueue(context.RequestServices.GetRequiredService<WorkspaceScope>());
                }
            });
            next(app);
        };
    }

    private sealed class StubGitHub : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string json;
            if (request.RequestUri?.AbsoluteUri == "https://github.com/login/oauth/access_token")
            {
                var body = await request.Content!.ReadAsStringAsync(cancellationToken);
                var form = QueryHelpers.ParseQuery(body);
                Assert.NotEmpty(form["code_verifier"].ToString());
                var token = form["code"].ToString();
                json = $$"""{"access_token":"{{token}}","token_type":"bearer"}""";
            }
            else
            {
                Assert.Equal("https://api.github.com/user", request.RequestUri?.AbsoluteUri);
                json = request.Headers.Authorization?.Parameter switch
                {
                    "legacy-owner" => """{"id":42}""",
                    "new-account" => """{"id":43}""",
                    "invalid-id" => """{"id":0}""",
                    _ => "{}",
                };
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            };
        }
    }
}
