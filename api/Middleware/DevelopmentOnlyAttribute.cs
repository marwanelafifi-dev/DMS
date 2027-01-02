using Microsoft.AspNetCore.Mvc.ActionConstraints;

namespace DMS.Api.Middleware;

[AttributeUsage(AttributeTargets.Class)]
internal sealed class DevelopmentOnlyAttribute : Attribute, IActionConstraint
{
    public int Order => 0;

    public bool Accept(ActionConstraintContext context) =>
        context.RouteContext.HttpContext.RequestServices.GetRequiredService<IHostEnvironment>().IsDevelopment();
}
