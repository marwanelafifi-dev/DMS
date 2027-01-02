using System.Net.Http.Json;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using DMS.Api.Data;
using DMS.Api.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.EntityFrameworkCore;

namespace DMS.Api.Controllers;

[ApiController]
[Route("api/ocr")]
public class OcrController(DmsContext context, AccessOverrideService access,
    IHttpClientFactory clients) : BaseController
{
    private const long MaxRequestBytes = 100L * 1024 * 1024;

    [HttpGet("status")]
    public async Task<IActionResult> Status(CancellationToken cancellationToken)
    {
        using var client = clients.CreateClient("OcrRag");
        using var response = await client.GetAsync("health", cancellationToken);
        return StatusCode((int)response.StatusCode);
    }

    [HttpPost("convert")]
    [OcrConversionLimit]
    [RequestSizeLimit(MaxRequestBytes)]
    public Task<IActionResult> ConvertFile(IFormFile file, CancellationToken cancellationToken) =>
        ConvertAsync(file, "api/documents/convert", "application/json", cancellationToken);

    [HttpPost("convert-to-pdf")]
    [OcrConversionLimit]
    [RequestSizeLimit(MaxRequestBytes)]
    public Task<IActionResult> ConvertToPdf(IFormFile file, CancellationToken cancellationToken) =>
        ConvertAsync(file, "api/documents/convert-to-pdf", "application/pdf", cancellationToken);

    private async Task<IActionResult> ConvertAsync(IFormFile file, string route, string mediaType, CancellationToken cancellationToken)
    {
        if (file.Length == 0) return BadRequest(new { error = "A nonempty file is required." });
        using var client = clients.CreateClient("OcrRag");
        using var request = new HttpRequestMessage(HttpMethod.Post, route);
        var multipart = new MultipartFormDataContent();
        request.Content = multipart;
        multipart.Add(new StreamContent(file.OpenReadStream()), "file", Path.GetFileName(file.FileName));
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (!response.IsSuccessStatusCode)
            return StatusCode((int)response.StatusCode, new { error = "The parser could not convert this file." });

        Response.ContentType = mediaType;
        Response.Headers.CacheControl = "no-store";
        await response.Content.CopyToAsync(Response.Body, cancellationToken);
        return new EmptyResult();
    }

    [HttpGet("search")]
    [ResponseCache(NoStore = true)]
    public async Task<IActionResult> Search([FromQuery] string q, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(q) || q.Length > 256)
            return BadRequest(new { error = "Enter a search term of up to 256 characters." });

        using var client = clients.CreateClient("OcrRag");
        var rows = await client.GetFromJsonAsync<List<OcrSearchRow>>(
            $"api/documents/search?q={Uri.EscapeDataString(q.Trim())}", cancellationToken) ?? [];
        var ids = rows.Select(row => row.DocumentId).OfType<Guid>().Distinct().ToList();
        var docs = await context.Documents.AsNoTracking()
            .Where(d => d.DeletedAt == null && ids.Contains(d.DocumentId))
            .Select(d => new SearchDocument(d.DocumentId, d.FolderId, d.CurrentVersionId))
            .ToDictionaryAsync(d => d.DocumentId, cancellationToken);
        var userId = GetCurrentUserId();
        return Ok(await FilterReadableRowsAsync(rows, docs, d => access.HasDocumentReadAccessAsync(userId, d.DocumentId, d.FolderId)));
    }

    internal sealed record SearchDocument(Guid DocumentId, Guid FolderId, Guid? CurrentVersionId);

    internal static async Task<List<OcrSearchRow>> FilterReadableRowsAsync(IEnumerable<OcrSearchRow> rows,
        IReadOnlyDictionary<Guid, SearchDocument> docs, Func<SearchDocument, Task<bool>> hasReadAccess)
    {
        var visible = new List<OcrSearchRow>();
        foreach (var row in rows)
        {
            if (row.DocumentId is Guid id && row.VersionId.HasValue && docs.TryGetValue(id, out var doc)
                && row.VersionId == doc.CurrentVersionId && await hasReadAccess(doc))
                visible.Add(row);
        }
        return visible;
    }

    public sealed record OcrSearchRow(long Id, string Filename, string Content,
        [property: JsonPropertyName("created_at")] string CreatedAt,
        [property: JsonPropertyName("document_id")] Guid? DocumentId,
        [property: JsonPropertyName("version_id")] Guid? VersionId);
}

// Resource filters run after DMS authentication and before multipart model binding.
internal sealed class OcrConversionLimitAttribute : Attribute, IAsyncResourceFilter
{
    private static readonly ConcurrencyLimiter Capacity = new(new() { PermitLimit = 6, QueueLimit = 0 });
    private static readonly PartitionedRateLimiter<Guid> Accounts = PartitionedRateLimiter.Create<Guid, Guid>(
        id => RateLimitPartition.GetTokenBucketLimiter(id, _ => new TokenBucketRateLimiterOptions
        {
            TokenLimit = 12, TokensPerPeriod = 12, ReplenishmentPeriod = TimeSpan.FromMinutes(1),
            AutoReplenishment = true, QueueLimit = 0
        }));

    public async Task OnResourceExecutionAsync(ResourceExecutingContext context, ResourceExecutionDelegate next)
    {
        if (context.HttpContext.Items["UserId"] is not Guid id)
        {
            context.Result = new UnauthorizedResult();
            return;
        }
        using var userLease = Accounts.AttemptAcquire(id);
        using var slot = Capacity.AttemptAcquire();
        if (!userLease.IsAcquired || !slot.IsAcquired)
        {
            context.Result = new StatusCodeResult(StatusCodes.Status429TooManyRequests);
            return;
        }
        await next();
    }
}
