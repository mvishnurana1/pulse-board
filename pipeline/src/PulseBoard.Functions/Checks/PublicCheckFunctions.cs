using System.Text.Json;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using PulseBoard.Monitoring.Application.Checks;
using PulseBoard.SharedKernel;
using PulseBoard.SharedKernel.Messaging;

namespace PulseBoard.Functions.Checks;

public sealed partial class PublicCheckFunctions(
    PublicMonitoringServices monitoring,
    ILogger<PublicCheckFunctions> logger)
{
    [Function("SchedulePublicCheck")]
    [QueueOutput(QueueNames.PublicCheckRequests, Connection = QueueNames.Connection)]
    public async Task<string[]> Schedule(
        [TimerTrigger("*/15 * * * * *")] TimerInfo timer,
        CancellationToken cancellationToken)
    {
        if (monitoring.CreateScope() is not { } scope)
        {
            return [];
        }

        await using var publicScope = scope;
        var handler = publicScope.ServiceProvider
            .GetRequiredService<ICommandHandler<ScheduleDueChecksCommand, Result<IReadOnlyList<Guid>>>>();
        var result = await handler.HandleAsync(
            new ScheduleDueChecksCommand(BatchSize: 1, CheckId: PublicMonitor.CheckId), cancellationToken);
        return result.IsSuccess
            ? result.Value.Select(id => JsonSerializer.Serialize(new CheckRequest(id))).ToArray()
            : [];
    }

    [Function("RunPublicCheck")]
    public async Task Run(
        [QueueTrigger(QueueNames.PublicCheckRequests, Connection = QueueNames.Connection)] CheckRequest request,
        CancellationToken cancellationToken)
    {
        if (request.CheckId != PublicMonitor.CheckId)
        {
            LogUnexpectedCheck(request.CheckId);
            return;
        }

        if (monitoring.CreateScope() is not { } scope)
        {
            LogDisabled(request.CheckId);
            return;
        }

        await using var publicScope = scope;
        var handler = publicScope.ServiceProvider
            .GetRequiredService<ICommandHandler<RunCheckCommand, Result<CheckResultResponse>>>();
        var result = await handler.HandleAsync(
            new RunCheckCommand(request.CheckId, ExpectedUrl: PublicMonitor.CheckUrl), cancellationToken);
        if (result.IsFailure)
        {
            LogSkipped(request.CheckId, result.Error.Code);
            return;
        }

        LogCompleted(request.CheckId, result.Value.IsSuccess, result.Value.ResponseTimeMs);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Discarded unsupported public check {CheckId}")]
    private partial void LogUnexpectedCheck(Guid checkId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Discarded public check {CheckId} because public monitoring is disabled")]
    private partial void LogDisabled(Guid checkId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Skipped public check {CheckId}: {Reason}")]
    private partial void LogSkipped(Guid checkId, string reason);

    [LoggerMessage(Level = LogLevel.Information, Message = "Public check {CheckId} finished: success={IsSuccess} in {ResponseTimeMs} ms")]
    private partial void LogCompleted(Guid checkId, bool isSuccess, int responseTimeMs);
}
