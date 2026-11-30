using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using DnsClient;
using Microsoft.EntityFrameworkCore;
using PulseBoard.Monitoring.Application.Checks;
using PulseBoard.Monitoring.Domain.Checks;
using PulseBoard.Monitoring.Infrastructure.Persistence;
using PulseBoard.SharedKernel;
using PulseBoard.SharedKernel.Messaging;

namespace PulseBoard.Api.Workspace;

public sealed class WorkspaceCheckPolicy(
    WorkspaceScope workspace,
    MonitoringDbContext database,
    ILookupClient dns,
    IConfiguration configuration)
{
    private const int MaxPerWorkspace = 3;
    private const int MaxAcrossWorkspaces = 20;
    private const long CreateLock = 0x50554c5345424f41;

    public async Task<Result<CheckResponse>> CreateAsync(
        CreateCheckCommand command,
        ICommandHandler<CreateCheckCommand, Result<CheckResponse>> handler,
        CancellationToken cancellationToken)
    {
        var error = await ValidateAsync(command.Url, command.IntervalSeconds, cancellationToken);
        if (error is not null)
        {
            return error;
        }

        var ownerId = workspace.OwnerId;
        var strategy = database.Database.CreateExecutionStrategy();
        Result<CheckResponse>? created = null;
        return await strategy.ExecuteAsync<Result<CheckResponse>>(async ct =>
        {
            database.ChangeTracker.Clear();
            await using var transaction = await database.Database.BeginTransactionAsync(ct);
            await database.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock({CreateLock})", ct);

            // The connection can fail after commit. Return the recorded row on a retry.
            if (created is { IsSuccess: true } &&
                await database.Checks.AnyAsync(check => check.Id == created.Value.Id, ct))
            {
                return created;
            }

            var ownedChecks = database.Checks.IgnoreQueryFilters().Where(check => check.OwnerGitHubId != null);
            if (await ownedChecks.CountAsync(check => check.OwnerGitHubId == ownerId, ct) >= MaxPerWorkspace)
            {
                return Error.Conflict("Workspace.CheckLimit", $"Each workspace can have up to {MaxPerWorkspace} checks.");
            }

            if (await ownedChecks.CountAsync(ct) >= MaxAcrossWorkspaces)
            {
                return Error.Conflict("Workspace.Capacity", "All check slots are in use. Try again later.");
            }

            created = await handler.HandleAsync(command, ct);
            await transaction.CommitAsync(ct);
            return created;
        }, cancellationToken);
    }

    public async Task<Result<CheckResponse>> UpdateAsync(
        UpdateCheckCommand command,
        ICommandHandler<UpdateCheckCommand, Result<CheckResponse>> handler,
        CancellationToken cancellationToken)
    {
        if (!await database.Checks.AnyAsync(check => check.Id == command.Id, cancellationToken))
        {
            return CheckErrors.NotFound(command.Id);
        }

        var error = await ValidateAsync(command.Url, command.IntervalSeconds, cancellationToken);
        return error is null ? await handler.HandleAsync(command, cancellationToken) : error;
    }

    private async Task<Error?> ValidateAsync(string url, int intervalSeconds, CancellationToken cancellationToken)
    {
        if (workspace.OwnerId is not > 0)
        {
            return Error.Failure("Workspace.IdentityRequired", "A signed-in GitHub account is required.");
        }

        if (intervalSeconds is < 60 or > 3600)
        {
            return Error.Validation("Workspace.Interval", "Choose a check interval between one minute and one hour.");
        }

        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
            !uri.IsDefaultPort || uri.UserInfo.Length != 0 || uri.HostNameType != UriHostNameType.Dns)
        {
            return Error.Validation("Workspace.Endpoint", "Enter an HTTP or HTTPS URL on a public hostname and use the standard port.");
        }

        var host = uri.IdnHost.TrimEnd('.').ToLowerInvariant();
        if (!host.Contains('.') || host.Length > 242)
        {
            return Error.Validation("Workspace.Hostname", "Enter a publicly resolvable hostname you control.");
        }

        var recordName = $"_pulseboard.{host}";
        var secret = configuration["AdminAuth:GitHub:ClientSecret"]!;
        var message = FormattableString.Invariant($"pulseboard-domain-v1:{workspace.OwnerId}:{host}");
        var token = "pulseboard=" + Convert.ToHexStringLower(
            HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(message)));

        try
        {
            var response = await dns.QueryAsync(recordName + ".", QueryType.TXT, cancellationToken: cancellationToken);
            if (!response.HasError && response.Answers.TxtRecords().Any(record => string.Concat(record.Text) == token))
            {
                return null;
            }
        }
        catch (Exception exception) when (exception is DnsResponseException or SocketException or TimeoutException)
        {
            return Error.Validation("Workspace.DnsUnavailable", "Could not read DNS records. Try again in a moment.");
        }

        return Error.Validation(
            "Workspace.DomainVerification",
            $"Add a DNS TXT record named {recordName} with the value {token}, then submit the check again.");
    }
}
