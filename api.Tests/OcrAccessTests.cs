using DMS.Api.Controllers;
using DMS.Api.Middleware;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DMS.Api.Tests;

public class OcrAccessTests
{
    [Theory]
    [InlineData("/api/ocr/search")]
    [InlineData("/api/ocr/status")]
    [InlineData("/api/ocr/convert")]
    [InlineData("/api/ocr/convert-to-pdf")]
    public async Task BrowserRoutesRequireASession(string path)
    {
        var http = new DefaultHttpContext();
        http.Request.Path = path;
        var nextCalled = false;
        var middleware = new JwtAuthMiddleware(_ => { nextCalled = true; return Task.CompletedTask; },
            null!, NullLogger<JwtAuthMiddleware>.Instance);
        await middleware.InvokeAsync(http);
        Assert.Equal(StatusCodes.Status401Unauthorized, http.Response.StatusCode);
        Assert.False(nextCalled);
    }

    [Fact]
    public async Task SearchReturnsOnlyCurrentVersionsWithDocumentReadAccess()
    {
        var folder = Guid.NewGuid();
        var allowed = new OcrController.SearchDocument(Guid.NewGuid(), folder, Guid.NewGuid());
        var denied = new OcrController.SearchDocument(Guid.NewGuid(), folder, Guid.NewGuid());
        var docs = new[] { allowed, denied }.ToDictionary(d => d.DocumentId);
        OcrController.OcrSearchRow Row(int id, Guid? document, Guid? version) =>
            new(id, "same-name.pdf", "sample text", "2027-01-01", document, version);

        var rows = new[] {
            Row(1, allowed.DocumentId, allowed.CurrentVersionId),
            Row(2, denied.DocumentId, denied.CurrentVersionId),
            Row(3, allowed.DocumentId, Guid.NewGuid()),
            Row(4, Guid.NewGuid(), Guid.NewGuid()),
            Row(5, null, null)
        };
        var visible = await OcrController.FilterReadableRowsAsync(rows, docs, d => Task.FromResult(d == allowed));
        Assert.Equal(rows[0], Assert.Single(visible));
    }
}
