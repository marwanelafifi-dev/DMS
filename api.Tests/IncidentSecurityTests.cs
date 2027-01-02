using DMS.Api.Controllers;
using DMS.Api.Middleware;
using DMS.Api.Models;
using DMS.Api.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DMS.Api.Tests;

public class IncidentSecurityTests
{
    [Fact]
    public void MvcExcludesRestoreAndPasswordSetupAndFiltersEveryUserAction()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddMvcCore().AddApplicationPart(typeof(AuthController).Assembly);
        using var provider = services.BuildServiceProvider();
        var actions = provider.GetRequiredService<IActionDescriptorCollectionProvider>()
            .ActionDescriptors.Items.OfType<ControllerActionDescriptor>().ToList();
        Assert.DoesNotContain(actions, a => a.AttributeRouteInfo?.Template is "api/database-backup/restore" or "api/auth/set-initial-password");
        var accounts = actions.Where(a => a.ControllerTypeInfo.AsType() == typeof(UsersController)).ToList();
        Assert.Contains(accounts, a => a.ActionName == "ImportUsers");
        Assert.All(accounts, a => Assert.Contains(a.FilterDescriptors,
            f => f.Filter.GetType().Name == "ControllerActionFilter"));
    }

    [Theory]
    [InlineData("/api/auth/set-initial-password", "POST", false)]
    [InlineData("/api/branding/header", "PUT", false)]
    [InlineData("/api/branding/header", "GET", true)]
    [InlineData("/api/auth/logout", "POST", false)]
    [InlineData("/api/auth/google/callback", "POST", true)]
    public void PublicRouteRequiresCorrectMethod(string route, string method, bool allowed) =>
        Assert.Equal(allowed, RBACMiddleware.IsPublicEndpoint(route, method));

    [Fact]
    public async Task MiddlewareRejectsUnverifiedIdentityOnProtectedAction()
    {
        var http = new DefaultHttpContext();
        http.Request.Method = "POST";
        http.Request.Path = "/api/users/import";
        http.Request.Headers["X-User-Id"] = Guid.NewGuid().ToString();
        var middleware = new JwtAuthMiddleware(_ => throw new InvalidOperationException("unexpected continuation"),
            null!, NullLogger<JwtAuthMiddleware>.Instance);
        await middleware.InvokeAsync(http);
        Assert.Equal(401, http.Response.StatusCode);
        Assert.False(http.Request.Headers.ContainsKey("X-User-Id"));
    }

    [Fact]
    public void IdentitiesMustMatchManagedWorkspace()
    {
        Assert.False(AuthController.IsWorkspaceIdentity(true, "user@si-ware.com", null));
        Assert.False(AuthController.IsWorkspaceIdentity(false, "user@si-ware.com", "si-ware.com"));
        Assert.True(AuthController.IsWorkspaceIdentity(true, "user@si-ware.com", "si-ware.com"));
        Assert.False(AuthController.AllowsLocalPassword(new DmsUser { UserId = Guid.NewGuid(), SsoSubject = "linked" }));
    }

    [Fact]
    public void CredentialsFollowExpiryAndDestinationRules()
    {
        var now = DateTime.UtcNow;
        Assert.True(JwtTokenService.PasswordExpired(null, now));
        Assert.True(JwtTokenService.PasswordExpired(now.AddDays(-90), now));
        Assert.False(JwtTokenService.PasswordExpired(now.AddDays(-89), now));
        Assert.Throws<InvalidOperationException>(() => JwtTokenService.RequireSigningSecret("short"));
        var config = new ConfigurationBuilder().Build();
        Assert.True(AiProviderDestination.IsAllowed("anthropic", new Uri(AiProviderDestination.AnthropicEndpoint), config));
        Assert.False(AiProviderDestination.IsAllowed("anthropic", new Uri("https://example.org/v1/messages"), config));
    }
}
