using Microsoft.EntityFrameworkCore;
using PulseBoard.Monitoring.Infrastructure.Persistence;
using PulseBoard.SharedKernel;

namespace PulseBoard.Monitoring.Tests.Persistence;

public sealed class WorkspaceFilterTests
{
    private static readonly DbContextOptions<MonitoringDbContext> Options =
        new DbContextOptionsBuilder<MonitoringDbContext>()
            .UseNpgsql("Host=localhost;Database=pulseboard")
            .Options;

    [Fact]
    public void Cached_queries_enforce_the_current_workspace_and_legacy_flag()
    {
        using var first = new MonitoringDbContext(Options, new WorkspaceScope(true, 7117, false));
        using var legacyOwner = new MonitoringDbContext(Options, new WorkspaceScope(true, 8228, true));

        var firstChecks = first.Checks.ToQueryString();
        var legacyChecks = legacyOwner.Checks.ToQueryString();
        Assert.Contains("7117", firstChecks);
        Assert.DoesNotContain("8228", firstChecks);
        Assert.Contains("8228", legacyChecks);
        Assert.DoesNotContain("7117", legacyChecks);
        Assert.Contains("\"OwnerGitHubId\" IS NULL", legacyChecks);
        AssertLegacyParameter(firstChecks, false);
        AssertLegacyParameter(legacyChecks, true);

        var firstResults = first.CheckResults.ToQueryString();
        var legacyResults = legacyOwner.CheckResults.ToQueryString();
        Assert.Contains("7117", firstResults);
        Assert.Contains("8228", legacyResults);
        AssertLegacyParameter(firstResults, false);
        AssertLegacyParameter(legacyResults, true);
    }

    private static void AssertLegacyParameter(string sql, bool expected)
    {
        var parameter = Assert.Single(sql.Split('\n'), line => line.StartsWith("--") && line.Contains("IncludeLegacy"));
        Assert.Contains(expected.ToString(), parameter, StringComparison.OrdinalIgnoreCase);
    }
}
