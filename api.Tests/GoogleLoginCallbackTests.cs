using DMS.Api.Controllers;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DMS.Api.Tests;

public class GoogleLoginCallbackTests
{
    [Fact]
    public async Task UnexpectedFailureReturnsToLoginWithSupportReference()
    {
        using var config = new ConfigurationRoot([new UnavailableConfigurationProvider()]);
        var controller = CreateController(config);

        var result = await controller.GoogleLoginCallback("test-credential", "matching-token");

        var url = Assert.IsType<RedirectResult>(result).Url!;
        Assert.StartsWith("/login?error=google_signin_failed&reason=", url);
        Assert.Contains(controller.HttpContext.TraceIdentifier, Uri.UnescapeDataString(url));
        Assert.DoesNotContain("internal error", Uri.UnescapeDataString(url));
        Assert.DoesNotContain("test-credential", url);
    }

    [Fact]
    public async Task MismatchedCsrfTokenIsRejectedBeforeVerification()
    {
        using var config = new ConfigurationRoot([new UnavailableConfigurationProvider()]);
        var result = await CreateController(config).GoogleLoginCallback("test-credential", "different-token");
        Assert.Equal("/login?error=google_signin_failed", Assert.IsType<RedirectResult>(result).Url);
    }

    private static AuthController CreateController(IConfiguration config)
    {
        var http = new DefaultHttpContext { TraceIdentifier = "test-request-123" };
        http.Request.Headers.Cookie = "g_csrf_token=matching-token";
        return new AuthController(null!, null!, null!, config, null!, NullLogger<AuthController>.Instance)
        {
            ControllerContext = new ControllerContext { HttpContext = http },
        };
    }

    private sealed class UnavailableConfigurationProvider : ConfigurationProvider
    {
        public override bool TryGet(string key, out string? value)
            => throw new InvalidOperationException("internal error");
    }
}
