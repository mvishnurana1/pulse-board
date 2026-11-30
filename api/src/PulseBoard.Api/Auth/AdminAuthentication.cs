using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OAuth;
using Microsoft.AspNetCore.DataProtection;
using PulseBoard.Monitoring.Infrastructure;
using PulseBoard.SharedKernel;

namespace PulseBoard.Api.Auth;

internal sealed class AdminAuthentication(Uri publicOrigin, HashSet<long> legacyOwnerIds)
{
    private const string SessionScheme = "PulseBoardAdmin";
    private const string GitHubScheme = "GitHub";
    private const string AdminPath = "/admin";

    private readonly string origin = publicOrigin.GetLeftPart(UriPartial.Authority);

    public IReadOnlyList<string> LegacyOwnerUserIds { get; } =
        [.. legacyOwnerIds.Select(id => id.ToString(CultureInfo.InvariantCulture))];

    public static AdminAuthentication? Configure(WebApplicationBuilder builder, bool publicDashboard)
    {
        var settings = builder.Configuration.GetSection("AdminAuth");
        if (!settings.GetValue<bool>("Enabled"))
        {
            return null;
        }

        if (publicDashboard)
        {
            throw new InvalidOperationException("GitHub admin sign-in requires the private PulseBoard API.");
        }

        var github = settings.GetSection("GitHub");
        var clientId = github["ClientId"];
        var clientSecret = github["ClientSecret"];
        var keyPath = settings["DataProtectionPath"];
        if (string.IsNullOrWhiteSpace(clientId) ||
            string.IsNullOrWhiteSpace(clientSecret) ||
            string.IsNullOrWhiteSpace(keyPath) ||
            !Path.IsPathFullyQualified(keyPath))
        {
            throw new InvalidOperationException("GitHub admin sign-in requires credentials and an absolute data protection path.");
        }

        if (!Uri.TryCreate(settings["PublicOrigin"], UriKind.Absolute, out var publicOrigin) ||
            publicOrigin.Scheme != Uri.UriSchemeHttps ||
            string.IsNullOrEmpty(publicOrigin.Host) ||
            publicOrigin.AbsolutePath != "/" ||
            publicOrigin.Query.Length != 0 ||
            publicOrigin.Fragment.Length != 0 ||
            publicOrigin.UserInfo.Length != 0)
        {
            throw new InvalidOperationException("GitHub admin sign-in requires an HTTPS public origin.");
        }

        if (builder.Configuration.GetValue<bool>(MonitoringModule.AllowPrivateNetworksKey))
        {
            throw new InvalidOperationException("GitHub workspaces require private-network probing to be disabled.");
        }

        var legacyOwners = settings.GetSection("LegacyOwnerIds");
        if (!legacyOwners.Exists())
        {
            legacyOwners = github.GetSection("AllowedUserIds");
        }

        var legacyOwnerIds = new HashSet<long>();
        foreach (var value in legacyOwners.Get<string[]>() ?? [])
        {
            if (!long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var id) || id <= 0)
            {
                throw new InvalidOperationException("Legacy workspace owners must be positive numeric GitHub account IDs.");
            }

            legacyOwnerIds.Add(id);
        }

        var auth = new AdminAuthentication(publicOrigin, legacyOwnerIds);
        builder.Services.AddSingleton(auth);
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddScoped(services =>
        {
            var request = services.GetRequiredService<IHttpContextAccessor>().HttpContext;
            if (request is null)
            {
                // Outbox and other background work must process all workspaces.
                return new WorkspaceScope(IsRestricted: false, OwnerId: null, IncludeLegacy: false);
            }

            var ownerId = GitHubAccountId(request.User);
            return new WorkspaceScope(
                IsRestricted: true,
                OwnerId: ownerId,
                IncludeLegacy: ownerId is { } id && legacyOwnerIds.Contains(id));
        });
        builder.Logging.AddFilter("Microsoft.AspNetCore.Hosting.Diagnostics", LogLevel.Warning);
        builder.Services.AddDataProtection()
            .SetApplicationName("PulseBoard.Admin")
            .PersistKeysToFileSystem(new DirectoryInfo(keyPath));
        builder.Services.AddAuthentication(SessionScheme)
            .AddCookie(SessionScheme, ConfigureCookie)
            .AddOAuth(GitHubScheme, options => ConfigureGitHub(options, clientId, clientSecret));
        return auth;
    }

    public void Use(WebApplication app)
    {
        app.UsePathBase(AdminPath);
        app.Use(async (context, next) =>
        {
            var request = context.Request;
            if (request.PathBase != AdminPath)
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }

            // The private listener is reached through the TLS reverse proxy. Use the configured
            // public origin for OAuth redirects and cookies, independent of forwarded headers.
            request.Scheme = publicOrigin.Scheme;
            request.Host = new HostString(publicOrigin.Authority);
            context.Response.Headers.CacheControl = "no-store";

            var requestOrigin = request.Headers.Origin;
            var requiresOrigin = !HttpMethods.IsGet(request.Method) && !HttpMethods.IsHead(request.Method);
            if ((requiresOrigin || requestOrigin.Count > 0) &&
                (requestOrigin.Count != 1 || !string.Equals(requestOrigin[0], origin, StringComparison.OrdinalIgnoreCase)))
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }

            await next(context);
        });
        app.UseRouting();
        app.UseAuthentication();
    }

    public static void MapEndpoints(WebApplication app)
    {
        app.MapGet("/auth/login", () =>
            Results.Challenge(new AuthenticationProperties { RedirectUri = "/admin/" }, [GitHubScheme]));
        app.MapMethods("/auth/session", [HttpMethods.Get, HttpMethods.Head], () => Results.NoContent())
            .RequireAuthorization();
        app.MapPost("/auth/logout", () =>
            Results.SignOut(new AuthenticationProperties { RedirectUri = "/" }, [SessionScheme]))
            .RequireAuthorization();
    }

    private static void ConfigureCookie(CookieAuthenticationOptions options)
    {
        options.Cookie.Name = "__Secure-PulseBoardAdmin";
        options.Cookie.Path = AdminPath;
        options.Cookie.HttpOnly = true;
        options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
        options.Cookie.SameSite = SameSiteMode.Lax;
        options.ExpireTimeSpan = TimeSpan.FromHours(8);
        options.SlidingExpiration = false;
        options.Events.OnRedirectToLogin = context =>
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return Task.CompletedTask;
        };
        options.Events.OnRedirectToAccessDenied = context =>
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return Task.CompletedTask;
        };
        options.Events.OnValidatePrincipal = context =>
        {
            if (GitHubAccountId(context.Principal) is null)
            {
                context.RejectPrincipal();
            }

            return Task.CompletedTask;
        };
    }

    private static void ConfigureGitHub(OAuthOptions options, string clientId, string clientSecret)
    {
        options.SignInScheme = SessionScheme;
        options.ClientId = clientId;
        options.ClientSecret = clientSecret;
        options.CallbackPath = "/auth/callback";
        options.AuthorizationEndpoint = "https://github.com/login/oauth/authorize";
        options.TokenEndpoint = "https://github.com/login/oauth/access_token";
        options.UserInformationEndpoint = "https://api.github.com/user";
        options.UsePkce = true;
        options.SaveTokens = false;
        options.Events.OnCreatingTicket = ReadGitHubAccountAsync;
        options.Events.OnTicketReceived = context =>
        {
            if (GitHubAccountId(context.Principal) is not null)
            {
                return Task.CompletedTask;
            }

            context.HandleResponse();
            return DenySignInAsync(context.Response);
        };
        options.Events.OnRemoteFailure = context =>
        {
            context.HandleResponse();
            return DenySignInAsync(context.Response);
        };
    }

    private static long? GitHubAccountId(ClaimsPrincipal? principal)
    {
        if (principal?.Identity?.IsAuthenticated == true &&
            long.TryParse(principal.FindFirstValue(ClaimTypes.NameIdentifier), NumberStyles.None,
                CultureInfo.InvariantCulture, out var id) && id > 0)
        {
            return id;
        }

        return null;
    }

    private static async Task ReadGitHubAccountAsync(OAuthCreatingTicketContext context)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, context.Options.UserInformationEndpoint);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", context.AccessToken);
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        request.Headers.UserAgent.ParseAdd("PulseBoard/1.0");

        using var response = await context.Backchannel.SendAsync(request, context.HttpContext.RequestAborted);
        response.EnsureSuccessStatusCode();
        using var account = await JsonDocument.ParseAsync(
            await response.Content.ReadAsStreamAsync(context.HttpContext.RequestAborted),
            cancellationToken: context.HttpContext.RequestAborted);
        if (account.RootElement.ValueKind == JsonValueKind.Object &&
            account.RootElement.TryGetProperty("id", out var id) &&
            id.ValueKind == JsonValueKind.Number && id.TryGetInt64(out var userId) && userId > 0)
        {
            context.Identity!.AddClaim(new Claim(ClaimTypes.NameIdentifier, userId.ToString(CultureInfo.InvariantCulture)));
        }
    }

    private static Task DenySignInAsync(HttpResponse response)
    {
        response.StatusCode = StatusCodes.Status403Forbidden;
        response.ContentType = "text/plain; charset=utf-8";
        return response.WriteAsync("GitHub sign-in could not be completed. Return to /login and try again.");
    }
}
