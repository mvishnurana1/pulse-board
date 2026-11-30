namespace PulseBoard.Monitoring.Application.Checks;

public static class PublicMonitor
{
    public const string ConnectionName = "pulseboard-public-db";
    public const string DatabaseName = "pulseboard_public";
    public const string CheckUrl = "https://mood-flicks.vishnurana.online/";

    public static readonly Guid CheckId = new("e6b9a723-86cd-4a83-8874-c1c04d644c1c");
}
