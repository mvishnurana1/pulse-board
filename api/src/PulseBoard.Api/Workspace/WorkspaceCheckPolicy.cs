using Microsoft.EntityFrameworkCore;
using PulseBoard.Monitoring.Application.Checks;
using PulseBoard.Monitoring.Domain.Checks;
using PulseBoard.Monitoring.Infrastructure.Persistence;
using PulseBoard.SharedKernel;
using PulseBoard.SharedKernel.Messaging;

namespace PulseBoard.Api.Workspace;

public sealed class WorkspaceCheckPolicy(WorkspaceScope workspace, MonitoringDbContext database)
{
    private const int MaxPerWorkspace = 3;
    private const int MaxAcrossWorkspaces = 20;
    private const long CreateLock = 0x50554c5345424f41;

    public async Task<Result<CheckResponse>> CreateAsync(
        CreateCheckCommand command,
        ICommandHandler<CreateCheckCommand, Result<CheckResponse>> handler,
        CancellationToken cancellationToken)
    {
        var endpoint = ParseEndpoint(command.Url, command.IntervalSeconds);
        if (endpoint.IsFailure)
        {
            return endpoint.Error;
        }

        command = command with { Url = endpoint.Value.AbsoluteUri };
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

        var endpoint = ParseEndpoint(command.Url, command.IntervalSeconds);
        return endpoint.IsFailure
            ? endpoint.Error
            : await handler.HandleAsync(command with { Url = endpoint.Value.AbsoluteUri }, cancellationToken);
    }

    private Result<Uri> ParseEndpoint(string address, int intervalSeconds)
    {
        if (workspace.OwnerId is not > 0)
        {
            return Error.Failure("Workspace.IdentityRequired", "A signed-in GitHub account is required.");
        }

        if (intervalSeconds is < 60 or > 3600)
        {
            return Error.Validation("Workspace.Interval", "Choose a check interval between one minute and one hour.");
        }

        var url = address.Trim();
        var schemeDelimiter = url.IndexOf("://", StringComparison.Ordinal);
        var hasScheme = schemeDelimiter >= 0 && url.AsSpan(0, schemeDelimiter).IndexOfAny('/', '?', '#') < 0;
        if (url.Length == 0 || url[0] == '/' || url.Contains('\\') || url.Any(char.IsWhiteSpace) ||
            !Uri.TryCreate(hasScheme ? url : $"https://{url}", UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
            !uri.IsDefaultPort || uri.UserInfo.Length != 0 || uri.HostNameType != UriHostNameType.Dns ||
            uri.AbsoluteUri.Length > Check.UrlMaxLength)
        {
            return Error.Validation(
                "Workspace.Endpoint", "Double-check the website address. Use a public HTTP or HTTPS URL on the standard port.");
        }

        var host = uri.IdnHost.TrimEnd('.');
        if (!host.Contains('.') || host.Length > 253 || uri.IsLoopback)
        {
            return Error.Validation("Workspace.Hostname", "Double-check the website address. Enter a public hostname such as example.com.");
        }

        // Resolve and check the address in the worker at the point of connection.
        return uri;
    }
}
