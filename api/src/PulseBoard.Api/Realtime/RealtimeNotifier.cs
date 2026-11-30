using System.Globalization;
using Microsoft.AspNetCore.SignalR;
using PulseBoard.Api.Auth;
using PulseBoard.Monitoring.Contracts;
using PulseBoard.SharedKernel.Messaging;

namespace PulseBoard.Api.Realtime;

/// <summary>
/// Forwards Monitoring's integration events to connected dashboards. Just another subscriber of the
/// outbox, alongside the Incidents module, so the domain knows nothing about SignalR.
/// </summary>
internal sealed class RealtimeNotifier(IHubContext<ChecksHub, IChecksClient> hub, AdminAuthentication? auth = null) :
    IIntegrationEventHandler<CheckResultRecordedIntegrationEvent>,
    IIntegrationEventHandler<CheckWentDownIntegrationEvent>,
    IIntegrationEventHandler<CheckRecoveredIntegrationEvent>
{
    public Task HandleAsync(CheckResultRecordedIntegrationEvent integrationEvent, CancellationToken cancellationToken) =>
        Recipients(integrationEvent.OwnerGitHubId).CheckResultRecorded(integrationEvent);

    public Task HandleAsync(CheckWentDownIntegrationEvent integrationEvent, CancellationToken cancellationToken) =>
        Recipients(integrationEvent.OwnerGitHubId).CheckWentDown(integrationEvent);

    public Task HandleAsync(CheckRecoveredIntegrationEvent integrationEvent, CancellationToken cancellationToken) =>
        Recipients(integrationEvent.OwnerGitHubId).CheckRecovered(integrationEvent);

    private IChecksClient Recipients(long? ownerId)
    {
        if (auth is null)
        {
            return ownerId is null ? hub.Clients.All : hub.Clients.Users([]);
        }

        return ownerId is { } id
            ? hub.Clients.User(id.ToString(CultureInfo.InvariantCulture))
            : hub.Clients.Users(auth.LegacyOwnerUserIds);
    }
}
