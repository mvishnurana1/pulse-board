using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Mvc;
using PulseBoard.Api.Common;

namespace PulseBoard.Api.Workspace;

public sealed record WorkspaceOptions(
    bool Enabled,
    [property: JsonPropertyName("githubSignInEnabled")] bool GitHubSignInEnabled);

[Route("api/workspace")]
[Route("api/demo")]
public sealed class WorkspaceController(WorkspaceOptions options) : ApiControllerBase
{
    [HttpGet]
    public ActionResult<WorkspaceOptions> GetOptions() => Ok(options);
}
