using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace DMS.Api.Middleware;

// DMS authenticates bearer sessions in middleware. Return a plain 403 for MVC's default Forbid().
internal sealed class DmsForbiddenResultFilter : IAlwaysRunResultFilter
{
    public void OnResultExecuting(ResultExecutingContext context)
    {
        if (context.Result is ForbidResult { AuthenticationSchemes.Count: 0 })
            context.Result = new StatusCodeResult(StatusCodes.Status403Forbidden);
    }

    public void OnResultExecuted(ResultExecutedContext context) { }
}
