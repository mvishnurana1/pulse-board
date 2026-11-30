using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace PulseBoard.Api.Workspace;

internal sealed class PublicDashboardReadOnlyFilter : IResourceFilter
{
    public void OnResourceExecuting(ResourceExecutingContext context)
    {
        var method = context.HttpContext.Request.Method;
        if (HttpMethods.IsGet(method) || HttpMethods.IsHead(method) || HttpMethods.IsOptions(method))
        {
            return;
        }

        context.Result = new ObjectResult(new ProblemDetails
        {
            Status = StatusCodes.Status403Forbidden,
            Title = "Read-only dashboard",
            Detail = "Sign in with GitHub to add and manage your checks.",
        })
        {
            StatusCode = StatusCodes.Status403Forbidden,
        };
    }

    public void OnResourceExecuted(ResourceExecutedContext context)
    {
    }
}
