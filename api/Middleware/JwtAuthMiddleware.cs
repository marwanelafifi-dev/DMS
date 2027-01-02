using DMS.Api.Services;

namespace DMS.Api.Middleware;

// Validates the JWT issued by AuthController.Login and forwards the resulting
// user id into the existing X-User-Id-based RBAC pipeline (RBACMiddleware,
// BaseController.GetCurrentUserId) — so login is enforced without having to
// rewrite the permission-checking logic that already trusts that header.
public class JwtAuthMiddleware(RequestDelegate next, JwtTokenService jwtTokenService, ILogger<JwtAuthMiddleware> logger)
{
    public async Task InvokeAsync(HttpContext context)
    {
        var path = context.Request.Path.Value ?? string.Empty;

        context.Request.Headers.Remove("X-User-Id");
        if (RBACMiddleware.IsPublicEndpoint(path, context.Request.Method))
        {
            await next(context);
            return;
        }

        var authHeader = context.Request.Headers.Authorization.ToString();
        if (string.IsNullOrEmpty(authHeader) || !authHeader.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            logger.LogWarning("Missing or invalid Authorization header for {Path}", path);
            context.Response.StatusCode = 401;
            await context.Response.WriteAsJsonAsync(new { success = false, error = "Login required" });
            return;
        }

        var token = authHeader["Bearer ".Length..].Trim();
        var session = await jwtTokenService.ValidateAsync(token);

        if (session == null)
        {
            logger.LogWarning("Invalid or expired session token for {Path}", path);
            context.Response.StatusCode = 401;
            await context.Response.WriteAsJsonAsync(new { success = false, error = "Session expired — please log in again" });
            return;
        }

        // RBACMiddleware (next in the pipeline) resolves the current user from this
        // header — overwrite whatever the client sent so the validated token is the
        // only source of truth, not anything the client could spoof.
        context.Request.Headers["X-User-Id"] = session.UserId.ToString();
        context.Items[typeof(JwtTokenService.ValidatedSession)] = session;

        await next(context);
    }
}
