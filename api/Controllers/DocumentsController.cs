using DMS.Api.Data;
using DMS.Api.Models;
using DMS.Api.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using Hangfire;
using static DMS.Api.Services.AuditActions;

namespace DMS.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
public class DocumentsController(
    DmsContext context,
    MinioService minioService,
    AuditService auditService,
    CheckoutService checkoutService,
    ApprovalService approvalService,
    AccessOverrideService accessOverrideService,
    NotificationService notificationService,
    IBackgroundJobClient backgroundJobs,
    IHttpClientFactory httpClientFactory,
    ILogger<DocumentsController> logger) : BaseController
{
    private enum DocumentDeleteStatus
    {
        Deleted,
        NotFound,
    }

    private static readonly HashSet<string> PdfPreviewExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".doc", ".docx", ".docm",
        ".ppt", ".pptx", ".pptm", ".pot", ".potx", ".potm", ".pps", ".ppsx", ".ppsm", ".ppam",
        ".xls", ".xlsm", ".xlsb", ".xlt", ".xltm",
    };

    private IQueryable<DmsApprovalDocument> ActiveVersionReview(Guid documentId) =>
        context.ApprovalDocuments.Where(ad => ad.DocumentId == documentId && (ad.Status == "pending" || ad.Status == "correction_requested"))
            .OrderByDescending(ad => ad.UpdatedAt).ThenByDescending(ad => ad.ApprovalDocumentId);

    private sealed record VersionReview(Guid ApprovalId, string Status, bool IsObsoleteRequest);

    // Rebuild the OCR/in-file-search row from the current immutable file version.
    // Permission is checked here so the browser never sends file bytes directly
    // to the OCR sidecar for a document it cannot read.
    [HttpPost("{id}/reindex")]
    public async Task<ActionResult<object>> ReindexDocument(Guid id, CancellationToken cancellationToken)
    {
        var document = await context.Documents.AsNoTracking().FirstOrDefaultAsync(item => item.DocumentId == id, cancellationToken);
        if (document == null || document.CurrentVersionId == null)
            return NotFound(new { success = false, error = "Document or current version not found" });
        var pageAccessRole = await GetPageAccessRoleAsync(context, GetCurrentUserId());
        if (pageAccessRole?.CanReindexDocuments != true)
            return StatusCode(StatusCodes.Status403Forbidden, new { success = false, error = "Your role does not have Re-index OCR permission" });
        if (!await accessOverrideService.HasDocumentReadAccessAsync(GetCurrentUserId(), document.DocumentId, document.FolderId))
            return StatusCode(StatusCodes.Status403Forbidden, new { success = false, error = "You do not have permission to read this document" });

        var version = await context.DocumentVersions.AsNoTracking()
            .FirstOrDefaultAsync(item => item.VersionId == document.CurrentVersionId.Value, cancellationToken);
        if (version == null || string.IsNullOrWhiteSpace(version.S3ObjectKey))
            return BadRequest(new { success = false, error = "The current document file is unavailable" });

        try
        {
            await using var source = await minioService.DownloadAsync(version.S3ObjectKey);
            using var multipart = new MultipartFormDataContent();
            using var fileContent = new StreamContent(source);
            if (MediaTypeHeaderValue.TryParse(version.MimeType, out var contentType))
                fileContent.Headers.ContentType = contentType;
            multipart.Add(fileContent, "file", version.FileName);
            multipart.Add(new StringContent(document.DocumentId.ToString()), "document_id");
            multipart.Add(new StringContent(version.VersionId.ToString()), "version_id");

            var ocrClient = httpClientFactory.CreateClient("OcrRag");
            using var response = await ocrClient.PostAsync("api/documents/upload", multipart, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                var detail = await response.Content.ReadAsStringAsync(cancellationToken);
                logger.LogWarning("OCR re-index failed for document {DocumentId}: {Status} {Detail}", id, response.StatusCode, detail);
                return StatusCode(StatusCodes.Status502BadGateway, new { success = false, error = $"The OCR service could not index this file (OCR status {(int)response.StatusCode})" });
            }

            logger.LogInformation("User {UserId} re-indexed document {DocumentId}, version {VersionId}", GetCurrentUserId(), id, version.VersionId);
            return Ok(new { success = true, data = new { documentId = id, versionId = version.VersionId, fileName = version.FileName } });
        }
        catch (TaskCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(exception, "OCR re-index timed out for document {DocumentId}", id);
            return StatusCode(StatusCodes.Status504GatewayTimeout, new { success = false, error = "OCR processing timed out. Check the OCR service logs and try again" });
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException)
        {
            logger.LogWarning(exception, "OCR re-index request failed for document {DocumentId}", id);
            return StatusCode(StatusCodes.Status502BadGateway, new { success = false, error = "The OCR service is unavailable" });
        }
    }

    // GET /api/documents — list of documents
    [HttpGet]
    public async Task<ActionResult<object>> GetDocuments(
        [FromQuery] Guid? folderId,
        [FromQuery] string? search = null)
    {
        try
        {
            var userId = GetCurrentUserId();
            var accessibleFolderIds = await GetAccessibleFolderIdsAsync(context, userId, accessOverrideService);

            var query = context.Documents.AsQueryable();
            if (accessibleFolderIds != null)
                query = query.Where(d => accessibleFolderIds.Contains(d.FolderId));

            if (folderId.HasValue)
                query = query.Where(d => d.FolderId == folderId);

            if (!string.IsNullOrWhiteSpace(search))
            {
                var searchTerm = search.Trim();
                query = query.Where(d =>
                    EF.Functions.ILike(d.Title, $"%{searchTerm}%")
                    || (d.OriginalDocumentId != null && EF.Functions.ILike(d.OriginalDocumentId, $"%{searchTerm}%"))
                    || (d.TrackingCode != null && EF.Functions.ILike(d.TrackingCode, $"%{searchTerm}%")));
            }

            var documents = await (
                from document in query
                join version in context.DocumentVersions
                    on document.CurrentVersionId equals (Guid?)version.VersionId into currentVersions
                from currentVersion in currentVersions.DefaultIfEmpty()
                join checkedOutUser in context.Users
                    on currentVersion.CheckedOutById equals (Guid?)checkedOutUser.UserId into checkedOutUsers
                from checkedOutUser in checkedOutUsers.DefaultIfEmpty()
                orderby document.Title
                select new
                {
                    document.DocumentId,
                    Name = document.Title,
                    document.Title,
                    document.Status,
                    document.Description,
                    document.Tags,
                    document.Department,
                    document.Category,
                    document.DocumentOrigin,
                    document.OriginalDocumentId,
                    HasDocId = !string.IsNullOrWhiteSpace(document.OriginalDocumentId),
                    document.TrackingCode,
                    document.OwnerId,
                    Owner = document.Owner == null ? null : new { document.Owner!.UserId, document.Owner!.FullName },
                    UploadedBy = document.OwnerId,
                    document.FolderId,
                    // Keep the version identifier and the joined file
                    // metadata sourced from the same row.
                    CurrentVersionId = currentVersion == null ? (Guid?)null : currentVersion.VersionId,
                    FileName = currentVersion == null ? string.Empty : currentVersion.FileName,
                    FileSize = currentVersion == null ? 0 : currentVersion.FileSizeBytes,
                    ContentType = currentVersion == null ? null : currentVersion.MimeType,
                    VersionLabel = currentVersion == null ? null : currentVersion.VersionLabel,
                    CheckoutStatus = currentVersion != null && currentVersion.IsCheckedOut ? "checked_out" : "checked_in",
                    CheckedOutBy = currentVersion == null ? null : currentVersion.CheckedOutById,
                    CheckedOutByName = checkedOutUser == null ? null : checkedOutUser.FullName,
                    CheckedOutAt = currentVersion == null ? null : currentVersion.CheckedOutAt,
                    UploadedAt = document.CreatedAt,
                    document.CreatedAt,
                    document.UpdatedAt
                })
                .ToListAsync();

            // Folder visibility is deliberately broader than file visibility:
            // a direct FileRead allow must make its parent folder reachable so
            // the user can find that one file. It must NOT, however, expose
            // every sibling document in that folder. Resolve every returned
            // document independently before sending it to the browser. This
            // also makes a document-level FileRead deny effective inside an
            // otherwise readable folder.
            //
            // A null folder set means the user's global Full Access bypass is
            // active; ResolveAsync intentionally grants that role every file,
            // so no per-document filtering is needed in that case.
            if (accessibleFolderIds != null)
            {
                var readableDocumentIds = new HashSet<Guid>();
                foreach (var document in documents)
                {
                    if (await accessOverrideService.HasDocumentReadAccessAsync(userId, document.DocumentId, document.FolderId))
                        readableDocumentIds.Add(document.DocumentId);
                }
                documents = documents.Where(document => readableDocumentIds.Contains(document.DocumentId)).ToList();
            }

            // Each dms_approval_documents row now carries its own stage/status directly (see
            // 058_approval_document_stage_tracking.sql) — no join to dms_approvals needed.
            // document.Status only ever says the generic "pending_approval", it never advances
            // stage-by-stage, which is why this exists at all. Fetched separately (not joined
            // above) because a document can have no approval at all, and EF's client-eval of
            // "latest per version" reads more clearly as a plain lookup than as a correlated
            // subquery inside the big projection.
            var currentVersionIds = documents.Where(d => d.CurrentVersionId.HasValue).Select(d => d.CurrentVersionId!.Value).ToList();
            var approvalsByVersionId = await context.ApprovalDocuments
                .Where(ad => currentVersionIds.Contains(ad.VersionId))
                .Select(ad => new { ad.VersionId, ad.ApprovalId, ad.CurrentStage, ad.Status, ad.CreatedAt, ad.IsObsoleteRequest })
                .ToListAsync();
            var latestApprovalByVersionId = approvalsByVersionId
                .GroupBy(a => a.VersionId)
                .ToDictionary(g => g.Key, g => g.OrderByDescending(a => a.CreatedAt).First());
            var pendingObsoleteVersionIds = approvalsByVersionId
                .Where(item => item.IsObsoleteRequest && item.Status == "pending")
                .Select(item => item.VersionId)
                .ToHashSet();

            // The Library only needs cycles that belong to the currently
            // displayed immutable version. Historic-cycle assignments remain
            // available in Version History, not mixed into the current row.
            var evidenceCycleNamesByDocument = (await context.EvidenceVersionCycleAssignments.AsNoTracking()
                    .Where(assignment => currentVersionIds.Contains(assignment.VersionId))
                    .Join(context.AuditCycles.AsNoTracking(), assignment => assignment.AuditCycleId, cycle => cycle.AuditCycleId,
                        (assignment, cycle) => new { assignment.DocumentId, assignment.VersionId, cycle.Name })
                    .ToListAsync())
                .GroupBy(item => item.DocumentId)
                .ToDictionary(group => group.Key, group => group.Select(item => item.Name).Distinct().Order().ToArray());

            // Evidence descriptions are free text and cannot reliably communicate
            // which controlled process file the record supports. Return the actual
            // persisted Evidence Link target so the Evidence folder can show that
            // relationship directly in its list view.
            var displayedDocumentIds = documents.Select(document => document.DocumentId).ToList();
            var evidenceTargets = await (
                    from link in context.EvidenceLinks.AsNoTracking()
                    join relatedDocument in context.Documents.IgnoreQueryFilters().AsNoTracking() on link.RelatedDocumentId equals relatedDocument.DocumentId
                    join version in context.DocumentVersions.IgnoreQueryFilters().AsNoTracking() on relatedDocument.CurrentVersionId equals (Guid?)version.VersionId into currentVersions
                    from currentVersion in currentVersions.DefaultIfEmpty()
                    where displayedDocumentIds.Contains(link.EvidenceDocumentId)
                    select new
                    {
                        link.EvidenceDocumentId,
                        relatedDocument.DocumentId,
                        relatedDocument.FolderId,
                        relatedDocument.DeletedAt,
                        FileName = currentVersion == null ? relatedDocument.Title : currentVersion.FileName
                    })
                .ToListAsync();
            var visibleEvidenceTargets = new List<(Guid EvidenceDocumentId, string FileName)>();
            foreach (var target in evidenceTargets)
            {
                if (await accessOverrideService.HasDocumentReadAccessAsync(userId, target.DocumentId, target.FolderId))
                    visibleEvidenceTargets.Add((target.EvidenceDocumentId, target.FileName + (target.DeletedAt.HasValue ? " (in Recycle Bin)" : "")));
            }
            var evidenceTargetFileNamesByDocument = visibleEvidenceTargets
                .GroupBy(item => item.EvidenceDocumentId)
                .ToDictionary(group => group.Key, group => group.Select(item => item.FileName).Distinct().Order().ToArray());

            var documentsWithStage = documents.Select(d => new
            {
                d.DocumentId, d.Name, d.Title, d.Status, d.Description, d.Tags, d.Department, d.Category,
                d.OriginalDocumentId, d.HasDocId, d.TrackingCode, d.OwnerId, d.Owner, d.UploadedBy, d.FolderId, d.CurrentVersionId, d.DocumentOrigin,
                d.FileName, d.FileSize, d.ContentType, d.VersionLabel, d.CheckoutStatus, d.CheckedOutBy, d.CheckedOutByName,
                d.CheckedOutAt, d.UploadedAt, d.CreatedAt, d.UpdatedAt,
                EvidenceCycleNames = evidenceCycleNamesByDocument.GetValueOrDefault(d.DocumentId, Array.Empty<string>()),
                EvidenceTargetFileNames = evidenceTargetFileNamesByDocument.GetValueOrDefault(d.DocumentId, Array.Empty<string>()),
                ApprovalStage = d.CurrentVersionId.HasValue && latestApprovalByVersionId.TryGetValue(d.CurrentVersionId.Value, out var approval) ? approval.CurrentStage : null,
                ApprovalStatus = d.CurrentVersionId.HasValue && latestApprovalByVersionId.TryGetValue(d.CurrentVersionId.Value, out var approval2) ? approval2.Status : null,
                ApprovalId = d.CurrentVersionId.HasValue && latestApprovalByVersionId.TryGetValue(d.CurrentVersionId.Value, out var approval3) ? (Guid?)approval3.ApprovalId : null,
                HasPendingObsoleteRequest = d.CurrentVersionId is Guid versionId && pendingObsoleteVersionIds.Contains(versionId),
            }).ToList();

            logger.LogInformation("Retrieved {Count} documents", documentsWithStage.Count);
            return Ok(new { success = true, data = documentsWithStage, count = documentsWithStage.Count });
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error retrieving documents");
            return StatusCode(500, new { success = false, error = ex.Message });
        }
    }

    // GET /api/documents/{id} — document details
    [HttpGet("{id}")]
    public async Task<ActionResult<object>> GetDocument(Guid id)
    {
        try
        {
            var result = await context.Documents
                .Where(d => d.DocumentId == id)
                .Select(d => new
                {
                    Document = d,
                    Owner = d.Owner == null ? null : new { d.Owner.UserId, d.Owner.FullName }
                })
                .FirstOrDefaultAsync();

            if (result == null)
                return NotFound(new { success = false, error = "Document not found" });

            var document = result.Document;
            var isOperationalEvidence = string.Equals(document.Category, "Evidence", StringComparison.OrdinalIgnoreCase)
                && await context.Folders.AnyAsync(f => f.FolderId == document.FolderId && f.Name.ToLower() == "evidences");
            var versions = await context.DocumentVersions
                .Where(v => v.DocumentId == id)
                .Select(v => new
                {
                    v.VersionId,
                    v.VersionNumber,
                    v.VersionLabel,
                    v.Status,
                    v.FileName,
                    v.FileSizeBytes,
                    v.MimeType,
                    v.IsCheckedOut,
                    v.CheckedOutById,
                    v.CheckedOutAt,
                    v.ApprovedAt,
                    ReleasedByName = v.ApprovedById.HasValue
                        ? context.Users.Where(u => u.UserId == v.ApprovedById.Value).Select(u => u.FullName).FirstOrDefault()
                        : null,
                    v.CreatedAt
                })
                .OrderByDescending(v => v.CreatedAt)
                .ToListAsync();

            var currentVersion = versions.FirstOrDefault(v => v.VersionId == document.CurrentVersionId)
                ?? versions.FirstOrDefault();

            string? checkedOutByName = null;
            if (currentVersion?.CheckedOutById != null)
            {
                checkedOutByName = await context.Users
                    .Where(u => u.UserId == currentVersion.CheckedOutById)
                    .Select(u => u.FullName)
                    .FirstOrDefaultAsync();
            }

            string? approvalStage = null;
            var versionReview = await ActiveVersionReview(id)
                .Select(ad => new VersionReview(ad.ApprovalId, ad.Status, ad.IsObsoleteRequest)).FirstOrDefaultAsync();
            string? approvalStatus = null;
            Guid? approvalId = null;
            var hasPendingObsoleteRequest = false;
            if (currentVersion != null)
            {
                var latestApproval = await context.ApprovalDocuments
                    .Where(ad => ad.VersionId == currentVersion.VersionId)
                    .OrderByDescending(ad => ad.CreatedAt)
                    .FirstOrDefaultAsync();
                approvalStage = latestApproval?.CurrentStage;
                approvalStatus = latestApproval?.Status;
                approvalId = latestApproval?.ApprovalId;
                hasPendingObsoleteRequest = await context.ApprovalDocuments.AnyAsync(ad =>
                    ad.VersionId == currentVersion.VersionId && ad.IsObsoleteRequest && ad.Status == "pending");
            }

            string? evidenceStandard = null;
            if (string.Equals(document.Category, "Evidence", StringComparison.OrdinalIgnoreCase))
            {
                var folders = await context.Folders.AsNoTracking()
                    .Select(folder => new { folder.FolderId, folder.ParentFolderId, folder.Name })
                    .ToListAsync();
                var byId = folders.ToDictionary(folder => folder.FolderId, folder => (folder.ParentFolderId, folder.Name));
                var path = new List<string>(); var currentFolderId = document.FolderId; var guard = 0;
                while (byId.TryGetValue(currentFolderId, out var folder) && guard++ < 64)
                {
                    path.Insert(0, folder.Name);
                    if (!folder.ParentFolderId.HasValue) break;
                    currentFolderId = folder.ParentFolderId.Value;
                }
                var isControlledEvidence = path.Count >= 5
                    && path[0].Equals("Corporate", StringComparison.OrdinalIgnoreCase)
                    && path[1].Equals("QMS", StringComparison.OrdinalIgnoreCase)
                    && path[2].Equals("Procedures", StringComparison.OrdinalIgnoreCase)
                    && path.Any(name => name.Equals("Evidences", StringComparison.OrdinalIgnoreCase))
                    && !path.Any(name => name.Equals("OLD DMS", StringComparison.OrdinalIgnoreCase));
                if (isControlledEvidence)
                    evidenceStandard = path.Skip(3).Any(name => name.Equals("ISO 27001", StringComparison.OrdinalIgnoreCase)) ? "ISO 27001:2022" : "ISO 9001:2015";
            }

            var evidenceCycleAssignments = Array.Empty<object>();
            if (evidenceStandard != null)
            {
                evidenceCycleAssignments = (await context.EvidenceVersionCycleAssignments.AsNoTracking()
                    .Where(assignment => assignment.DocumentId == id)
                    .Join(context.AuditCycles.AsNoTracking(), assignment => assignment.AuditCycleId, cycle => cycle.AuditCycleId,
                        (assignment, cycle) => new
                        {
                            assignment.VersionId,
                            assignment.AuditCycleId,
                            CycleName = cycle.Name,
                            cycle.Standard,
                            cycle.StartDate,
                            cycle.EndDate,
                            CycleStatus = cycle.Status,
                            assignment.AssignedAt,
                        })
                    .OrderByDescending(assignment => assignment.AssignedAt)
                    .ToListAsync()).Cast<object>().ToArray();
            }

            logger.LogInformation("Retrieved document {DocumentId}", id);

            return Ok(new
            {
                success = true,
                data = new
                {
                    document.DocumentId,
                    Name = document.Title,
                    document.Title,
                    document.Status,
                    document.Description,
                    document.Tags,
                    document.Department,
                    document.Category,
                    document.DocumentOrigin,
                    IsOperationalEvidence = isOperationalEvidence,
                    EvidenceStandard = evidenceStandard,
                    EvidenceCycleAssignments = evidenceCycleAssignments,
                    document.OriginalDocumentId,
                    HasDocId = !string.IsNullOrWhiteSpace(document.OriginalDocumentId),
                    document.TrackingCode,
                    document.OwnerId,
                    result.Owner,
                    UploadedBy = document.OwnerId,
                    document.FolderId,
                    CurrentVersionId = currentVersion?.VersionId,
                    FileName = currentVersion?.FileName ?? string.Empty,
                    FileSize = currentVersion?.FileSizeBytes ?? 0,
                    ContentType = currentVersion?.MimeType,
                    VersionLabel = currentVersion?.VersionLabel,
                    CheckoutStatus = currentVersion?.IsCheckedOut == true ? "checked_out" : "checked_in",
                    CheckedOutBy = currentVersion?.CheckedOutById,
                    CheckedOutByName = checkedOutByName,
                    CheckedOutAt = currentVersion?.CheckedOutAt,
                    UploadedAt = document.CreatedAt,
                    Versions = versions,
                    VersionCount = versions.Count,
                    ApprovalStage = approvalStage,
                    ApprovalStatus = approvalStatus,
                    VersionReview = versionReview,
                    HasPendingObsoleteRequest = hasPendingObsoleteRequest,
                    ApprovalId = approvalId,
                    document.CreatedAt,
                    document.UpdatedAt
                }
            });
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error retrieving document {DocumentId}", id);
            return StatusCode(500, new { success = false, error = ex.Message });
        }
    }

    // GET /api/documents/{id}/legacy-metadata-history — immutable metadata
    // evidence imported from KnowledgeTree. This stays deliberately separate
    // from the New-DMS Versions collection returned by GetDocument above.
    // RBACMiddleware treats this GET exactly like opening the document itself:
    // the caller must have the document's FileRead/ViewOnly permission.
    [HttpGet("{id}/legacy-metadata-history")]
    public async Task<ActionResult<object>> GetLegacyMetadataHistory(Guid id)
    {
        try
        {
            // Resolve from the New-DMS UUID supplied in the route. Never accept
            // a legacy document id from the caller, which could otherwise be
            // used to probe a different document's archive.
            var mapping = await context.LegacyDocumentMappings
                .AsNoTracking()
                .Where(item => item.NewDocumentId == id)
                .Select(item => new
                {
                    item.SourceSystem,
                    item.LegacyDocumentId,
                    item.ActiveLegacyContentVersionId,
                    item.ActiveNewVersionId,
                })
                .SingleOrDefaultAsync();

            if (mapping == null)
            {
                return Ok(new
                {
                    success = true,
                    data = new
                    {
                        HasLegacyMetadataHistory = false,
                        LegacyDocumentId = (long?)null,
                        SourceSystem = (string?)null,
                        Snapshots = Array.Empty<object>(),
                    }
                });
            }

            var archivedSnapshots = await context.LegacyMetadataSnapshots
                .AsNoTracking()
                .Where(snapshot =>
                    snapshot.SourceSystem == mapping.SourceSystem &&
                    snapshot.LegacyDocumentId == mapping.LegacyDocumentId)
                .OrderByDescending(snapshot => snapshot.MetadataSequence)
                .ThenByDescending(snapshot => snapshot.LegacyMetadataVersionId)
                .ToListAsync();

            // Join each metadata snapshot through its real KnowledgeTree
            // content_version_id. Do not derive a file from metadata sequence:
            // several snapshots can correctly point at the same content row.
            var linkedContentIds = archivedSnapshots
                .Where(snapshot => snapshot.LegacyContentVersionId.HasValue)
                .Select(snapshot => snapshot.LegacyContentVersionId!.Value)
                .Distinct()
                .ToList();
            var contentById = await context.LegacyContentVersions
                .AsNoTracking()
                .Where(content =>
                    content.SourceSystem == mapping.SourceSystem &&
                    content.LegacyDocumentId == mapping.LegacyDocumentId &&
                    linkedContentIds.Contains(content.LegacyContentVersionId))
                .ToDictionaryAsync(content => content.LegacyContentVersionId);
            var fileDateByContentId = await context.LegacyContentFileDetails
                .AsNoTracking()
                .Where(detail =>
                    detail.SourceSystem == mapping.SourceSystem &&
                    linkedContentIds.Contains(detail.LegacyContentVersionId))
                .ToDictionaryAsync(
                    detail => detail.LegacyContentVersionId,
                    detail => detail.SourceFileModifiedAt);
            var activeVersion = await context.DocumentVersions
                .AsNoTracking()
                .Where(version => version.VersionId == mapping.ActiveNewVersionId && version.DocumentId == id)
                .SingleOrDefaultAsync();

            var snapshots = archivedSnapshots.Select(snapshot => new
            {
                MetadataVersionId = snapshot.LegacyMetadataVersionId,
                MetadataVersion = snapshot.MetadataSequence,
                SnapshotDate = snapshot.SnapshotCreatedAt,
                LegacyContentVersionId = snapshot.LegacyContentVersionId,
                IsCurrentAtMigration = snapshot.IsCurrentSnapshot,
                snapshot.SourceSystem,
                AssociatedFile = snapshot.LegacyContentVersionId.HasValue &&
                    contentById.TryGetValue(snapshot.LegacyContentVersionId.Value, out var content)
                        ? BuildLegacyAssociatedFile(
                            id,
                            mapping.ActiveLegacyContentVersionId,
                            content,
                            fileDateByContentId.GetValueOrDefault(content.LegacyContentVersionId),
                            activeVersion)
                        : null,
                Fields = BuildLegacyMetadataFields(snapshot),
            }).ToList();

            logger.LogInformation(
                "Retrieved {Count} legacy metadata snapshots for document {DocumentId} (legacy {LegacyDocumentId})",
                snapshots.Count,
                id,
                mapping.LegacyDocumentId);

            return Ok(new
            {
                success = true,
                data = new
                {
                    HasLegacyMetadataHistory = snapshots.Count > 0,
                    mapping.LegacyDocumentId,
                    mapping.SourceSystem,
                    Snapshots = snapshots,
                }
            });
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error retrieving legacy metadata history for document {DocumentId}", id);
            return StatusCode(500, new { success = false, error = "Failed to load legacy metadata history" });
        }
    }

    // GET /api/documents/{id}/legacy-content/{contentVersionId}/view
    // Historical bytes are read only from the Legacy Archive namespace. The
    // current-at-migration content is read from its normal current New-DMS
    // version. Neither route creates a New-DMS version/history row.
    [HttpGet("{id}/legacy-content/{contentVersionId:long}/view")]
    public async Task<ActionResult> ViewLegacyContent(Guid id, long contentVersionId)
    {
        var target = await ResolveLegacyContentTargetAsync(id, contentVersionId);
        if (target == null)
            return NotFound(new { success = false, error = "Legacy content file is not available for this document" });

        try
        {
            var stream = await minioService.DownloadAsync(target.ObjectKey);
            Response.Headers["X-Content-Type-Options"] = "nosniff";
            Response.Headers["Content-Security-Policy"] = "sandbox";
            return new FileStreamResult(stream, DownloadContentType(target.FileName))
            {
                EnableRangeProcessing = true,
            };
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to view legacy content {ContentVersionId} for document {DocumentId}", contentVersionId, id);
            return StatusCode(500, new { success = false, error = "Legacy archive file could not be read" });
        }
    }

    // GET /api/documents/{id}/legacy-content/{contentVersionId}/download
    [HttpGet("{id}/legacy-content/{contentVersionId:long}/download")]
    public async Task<ActionResult> DownloadLegacyContent(Guid id, long contentVersionId)
    {
        var target = await ResolveLegacyContentTargetAsync(id, contentVersionId);
        if (target == null)
            return NotFound(new { success = false, error = "Legacy content file is not available for this document" });

        try
        {
            var stream = await minioService.DownloadAsync(target.ObjectKey);
            Response.Headers["X-Content-Type-Options"] = "nosniff";
            Response.Headers["Content-Security-Policy"] = "sandbox";
            return new FileStreamResult(stream, DownloadContentType(target.FileName))
            {
                FileDownloadName = target.FileName,
                EnableRangeProcessing = true,
            };
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to download legacy content {ContentVersionId} for document {DocumentId}", contentVersionId, id);
            return StatusCode(500, new { success = false, error = "Legacy archive file could not be read" });
        }
    }

    private async Task<LegacyContentTarget?> ResolveLegacyContentTargetAsync(Guid documentId, long contentVersionId)
    {
        // Resolve through the caller-visible New-DMS document UUID first, then
        // constrain the content row to the same source document. A content ID
        // copied from another document can never cross this boundary.
        var mapping = await context.LegacyDocumentMappings
            .AsNoTracking()
            .SingleOrDefaultAsync(item => item.NewDocumentId == documentId);
        if (mapping == null)
            return null;

        var content = await context.LegacyContentVersions
            .AsNoTracking()
            .SingleOrDefaultAsync(item =>
                item.SourceSystem == mapping.SourceSystem &&
                item.LegacyDocumentId == mapping.LegacyDocumentId &&
                item.LegacyContentVersionId == contentVersionId);
        if (content == null)
            return null;

        if (content.PhysicalFileStatus == "archived" && !string.IsNullOrWhiteSpace(content.ArchiveObjectKey))
            return new LegacyContentTarget(content.ArchiveObjectKey, content.OriginalFilename);

        if (content.PhysicalFileStatus == "active_in_new_dms" &&
            content.LegacyContentVersionId == mapping.ActiveLegacyContentVersionId)
        {
            var version = await context.DocumentVersions
                .AsNoTracking()
                .SingleOrDefaultAsync(item =>
                    item.VersionId == mapping.ActiveNewVersionId &&
                    item.DocumentId == documentId);
            if (version != null && !string.IsNullOrWhiteSpace(version.S3ObjectKey))
                return new LegacyContentTarget(version.S3ObjectKey, content.OriginalFilename);
        }

        return null;
    }

    private static LegacyAssociatedFile BuildLegacyAssociatedFile(
        Guid documentId,
        long activeLegacyContentVersionId,
        DmsLegacyContentVersion content,
        DateTime? fileDate,
        DmsDocumentVersion? activeVersion)
    {
        var isArchivedAvailable = content.PhysicalFileStatus == "archived" &&
            !string.IsNullOrWhiteSpace(content.ArchiveObjectKey);
        var isActiveAvailable = content.PhysicalFileStatus == "active_in_new_dms" &&
            content.LegacyContentVersionId == activeLegacyContentVersionId &&
            activeVersion != null &&
            !string.IsNullOrWhiteSpace(activeVersion.S3ObjectKey);
        var isAvailable = isArchivedAvailable || isActiveAvailable;
        var fileStatus = content.PhysicalFileStatus switch
        {
            "archived" when isArchivedAvailable => "Available in Legacy Archive",
            "active_in_new_dms" when isActiveAvailable => "Available as migrated current file",
            "source_file_missing" => "Not available in legacy export",
            "source_file_zero_byte" => "Not available: zero-byte legacy export file",
            "source_md5_mismatch" => "Not available: legacy MD5 mismatch",
            _ => "Not available in legacy export",
        };
        var baseUrl = $"/api/documents/{documentId}/legacy-content/{content.LegacyContentVersionId}";

        return new LegacyAssociatedFile(
            content.LegacyContentVersionId,
            content.OriginalFilename,
            content.MajorVersion,
            content.MinorVersion,
            $"{content.MajorVersion}.{content.MinorVersion}",
            fileDate,
            content.SourceSizeBytes,
            fileStatus,
            isAvailable,
            isAvailable ? $"{baseUrl}/view" : null,
            isAvailable ? $"{baseUrl}/download" : null);
    }

    internal static string DownloadContentType(string fileName) => Path.GetExtension(fileName).ToLowerInvariant() switch
    {
        ".pdf" => "application/pdf",
        ".png" => "image/png",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".gif" => "image/gif",
        ".webp" => "image/webp",
        ".txt" => "text/plain",
        ".csv" => "text/csv",
        ".doc" => "application/msword",
        ".docx" or ".docm" => "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        ".xls" => "application/vnd.ms-excel",
        ".xlsx" or ".xlsm" => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        ".ppt" => "application/vnd.ms-powerpoint",
        ".pptx" or ".pptm" => "application/vnd.openxmlformats-officedocument.presentationml.presentation",
        _ => "application/octet-stream",
    };

    private static IReadOnlyList<LegacyMetadataField> BuildLegacyMetadataFields(
        DmsLegacyMetadataSnapshot snapshot)
    {
        var fields = new List<LegacyMetadataField>();
        var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (snapshot.RawMetadata.RootElement.ValueKind == JsonValueKind.Object &&
            snapshot.RawMetadata.RootElement.TryGetProperty("fields", out var rawFields) &&
            rawFields.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in rawFields.EnumerateObject())
            {
                // Keep every archived key, including unknown names and keys
                // whose value was empty. The current DMS metadata schema must
                // never decide what is visible in this evidence view.
                fields.Add(new LegacyMetadataField(property.Name, LegacyFieldValue(property.Value)));
                seenNames.Add(property.Name);
            }
        }

        AddLegacyFieldIfMissing(fields, seenNames, "Title", snapshot.Title);
        AddLegacyFieldIfMissing(fields, seenNames, "Description", snapshot.Description);
        AddLegacyFieldIfMissing(fields, seenNames, "Authors", snapshot.OriginalAuthors);
        AddLegacyFieldIfMissing(fields, seenNames, "Group", snapshot.LegacyGroup);
        AddLegacyFieldIfMissing(fields, seenNames, "Internal/External", snapshot.InternalExternal);
        AddLegacyFieldIfMissing(fields, seenNames, "IP number", snapshot.IpNumber);
        AddLegacyFieldIfMissing(fields, seenNames, "Tag", snapshot.LegacyTags);
        AddLegacyFieldIfMissing(fields, seenNames, "Document #", snapshot.OriginalDocumentNumber);
        AddLegacyFieldIfMissing(fields, seenNames, "Document Type", snapshot.LegacyDocumentType);

        // document_metadata_version.description is a separate KnowledgeTree
        // base column. When a custom "Description" field also existed and had
        // a different value, both are historical evidence and both must remain
        // visible instead of allowing the custom field to mask the base value.
        if (snapshot.RawMetadata.RootElement.ValueKind == JsonValueKind.Object &&
            snapshot.RawMetadata.RootElement.TryGetProperty("descriptionColumn", out var descriptionColumnElement))
        {
            var descriptionColumn = LegacyFieldValue(descriptionColumnElement);
            var displayedDescription = fields.FirstOrDefault(field =>
                field.Name.Equals("Description", StringComparison.OrdinalIgnoreCase))?.Value;
            if (descriptionColumn != null &&
                !string.Equals(descriptionColumn, displayedDescription, StringComparison.Ordinal))
            {
                fields.Add(new LegacyMetadataField("Legacy description column", descriptionColumn));
            }
        }

        // Put familiar KnowledgeTree labels first while retaining every raw
        // field (and the original order among unknown fields).
        return fields
            .Select((field, index) => new { field, index })
            .OrderBy(item => LegacyFieldPriority(item.field.Name))
            .ThenBy(item => item.index)
            .Select(item => item.field)
            .ToList();
    }

    private static void AddLegacyFieldIfMissing(
        ICollection<LegacyMetadataField> fields,
        ISet<string> seenNames,
        string name,
        string? value)
    {
        if (value == null || seenNames.Contains(name))
            return;

        fields.Add(new LegacyMetadataField(name, value));
        seenNames.Add(name);
    }

    private static string? LegacyFieldValue(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Null or JsonValueKind.Undefined => null,
        JsonValueKind.String => value.GetString(),
        _ => value.GetRawText(),
    };

    private static int LegacyFieldPriority(string name) => name.ToUpperInvariant() switch
    {
        "TITLE" => 0,
        "AUTHORS" => 1,
        "GROUP" => 2,
        "DESCRIPTION" => 3,
        "LEGACY DESCRIPTION COLUMN" => 4,
        "INTERNAL/EXTERNAL" => 5,
        "IP NUMBER" => 6,
        "TAG" => 7,
        "DOCUMENT #" => 8,
        "DOCUMENT TYPE" => 9,
        _ => 100,
    };

    // POST /api/documents — create a document without a file
    [HttpPost]
    public async Task<ActionResult<object>> CreateDocument([FromBody] CreateDocumentRequest req)
    {
        try
        {
            var userId = GetCurrentUserId();

            // Validate input. The upload form has always required Description/
            // Category/Department client-side, but nothing enforced it here —
            // a direct API call could create a document with none of them set
            // at all. Matches the frontend's own required-field set exactly.
            if (string.IsNullOrWhiteSpace(req.Title))
                return BadRequest(new { success = false, error = "Document title is required" });
            if (string.IsNullOrWhiteSpace(req.Description))
                return BadRequest(new { success = false, error = "Description is required" });
            if (string.IsNullOrWhiteSpace(req.Category))
                return BadRequest(new { success = false, error = "Category is required" });
            if (string.IsNullOrWhiteSpace(req.Department))
                return BadRequest(new { success = false, error = "Department is required" });
            if (req.DocumentOrigin != null && req.DocumentOrigin is not ("Internal" or "External"))
                return BadRequest(new { success = false, error = "Document origin must be Internal or External." });

            // Verify the folder exists. An upload directly into an Evidences
            // folder is automatically classified as Evidence below; the
            // uploader does not need a special document type or workflow.
            var targetFolder = await context.Folders
                .AsNoTracking()
                .Where(f => f.FolderId == req.FolderId)
                .Select(f => new { f.FolderId, f.Name })
                .FirstOrDefaultAsync();

            if (targetFolder == null)
                return BadRequest(new { success = false, error = "Folder not found" });
            var isEvidenceFolder = string.Equals(targetFolder.Name, "Evidences", StringComparison.OrdinalIgnoreCase);
            var category = isEvidenceFolder ? "Evidence" : req.Category.Trim();
            var documentOrigin = req.DocumentOrigin ?? "Internal";
            if (DirectDocumentRelease.Applies(category, documentOrigin) && !string.IsNullOrWhiteSpace(req.OriginalDocumentId))
                return BadRequest(new { success = false, error = DirectDocumentRelease.DocumentIdError });

            // POST /api/documents has no document ID in the path yet (nothing to
            // exist to gate on), so RBACMiddleware never sees this request —
            // check the dynamic Upload flag here instead, same pattern as
            // FoldersController.CreateFolder / TasksController.CreateTask.
            var effectiveRole = await GetEffectiveRoleAsync(context, userId, req.FolderId);
            var roleAllowsUpload = await HasRolePermissionAsync(context, effectiveRole, rp => rp.Upload);

            if (!await accessOverrideService.ResolveAsync(userId, null, req.FolderId, AccessOverrideActions.Write, roleAllowsUpload))
            {
                return StatusCode(StatusCodes.Status403Forbidden, new
                {
                    success = false,
                    error = "Your role does not have Upload permission in this folder"
                });
            }

            var ownerExists = await context.Users
                .AnyAsync(u => u.UserId == req.OwnerId && u.IsActive);

            if (!ownerExists)
                return BadRequest(new { success = false, error = "Owner not found" });

            // Document ID at upload time is System Admin only — QA only gets access to
            // it later, at First Review (see ApprovalsController.RequireQaOrAdminForApprovalAsync).
            var isAdmin = effectiveRole is FolderRoles.Admin;
            if (!string.IsNullOrWhiteSpace(req.OriginalDocumentId) && !isAdmin)
            {
                return StatusCode(StatusCodes.Status403Forbidden, new
                {
                    success = false,
                    error = "Only System Admin can set the Document ID directly"
                });
            }

            if (isAdmin && !string.IsNullOrWhiteSpace(req.OriginalDocumentId) && await IsDocIdTakenAsync(req.OriginalDocumentId))
                return BadRequest(new { success = false, error = $"Document ID \"{req.OriginalDocumentId.Trim()}\" is already used by another document" });

            var document = new DmsDocument
            {
                DocumentId = Guid.NewGuid(),
                FolderId = req.FolderId,
                Title = req.Title.Trim(),
                Status = "draft",
                Description = string.IsNullOrWhiteSpace(req.Description) ? null : req.Description.Trim(),
                Tags = (req.Tags?.Where(t => !string.IsNullOrWhiteSpace(t)).Select(t => t.Trim()).Append(isEvidenceFolder ? "Evidence" : string.Empty).Where(t => !string.IsNullOrEmpty(t)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray()) ?? Array.Empty<string>(),
                Department = string.IsNullOrWhiteSpace(req.Department) ? null : req.Department.Trim(),
                Category = category,
                DocumentOrigin = documentOrigin,
                OriginalDocumentId = isAdmin && !string.IsNullOrWhiteSpace(req.OriginalDocumentId) ? req.OriginalDocumentId.Trim() : null,
                OwnerId = req.OwnerId,
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow
            };

            context.Documents.Add(document);
            // Evidence assignment is automatic and non-blocking: a user who
            // can upload may still save evidence when an administrator has not
            // activated a cycle yet, but that file remains visibly unassigned
            // instead of silently appearing in an audit pack.
            if (isEvidenceFolder)
            {
                var folderRows = await context.Folders.AsNoTracking().Select(f => new { f.FolderId, f.ParentFolderId, f.Name }).ToListAsync();
                var folderMap = folderRows.ToDictionary(f => f.FolderId, f => (f.ParentFolderId, f.Name));
                var path = new List<string>(); var current = req.FolderId; var guard = 0;
                while (folderMap.TryGetValue(current, out var currentFolder) && guard++ < 64)
                {
                    path.Insert(0, currentFolder.Name);
                    if (!currentFolder.ParentFolderId.HasValue) break;
                    current = currentFolder.ParentFolderId.Value;
                }
                var controlled = path.Count >= 5 && path[0].Equals("Corporate", StringComparison.OrdinalIgnoreCase) && path[1].Equals("QMS", StringComparison.OrdinalIgnoreCase) && path[2].Equals("Procedures", StringComparison.OrdinalIgnoreCase) && !path.Any(p => p.Equals("OLD DMS", StringComparison.OrdinalIgnoreCase));
                if (controlled)
                {
                    var standard = path.Skip(3).Any(p => p.Equals("ISO 27001", StringComparison.OrdinalIgnoreCase)) ? "ISO 27001:2022" : "ISO 9001:2015";
                    var selectedCycle = req.AuditCycleId.HasValue
                        ? await context.AuditCycles.AsNoTracking().FirstOrDefaultAsync(c => c.AuditCycleId == req.AuditCycleId.Value && c.Standard == standard && c.Status != "completed")
                        : await context.AuditCycles.AsNoTracking().FirstOrDefaultAsync(c => c.Standard == standard && c.Status == "active");
                    if (req.AuditCycleId.HasValue && selectedCycle == null)
                        return BadRequest(new { success = false, error = $"Select an open {standard} audit cycle that matches this Evidence folder" });
                    if (selectedCycle != null)
                        context.EvidenceCycleAssignments.Add(new DmsEvidenceCycleAssignment { DocumentId = document.DocumentId, AuditCycleId = selectedCycle.AuditCycleId, Standard = standard, AssignedBy = userId, AssignedAt = DateTime.UtcNow });
                }
            }
            await context.SaveChangesAsync();

            var currentUserId = GetCurrentUserId();
            await auditService.LogAsync(currentUserId, DOCUMENT_CREATED, new
            {
                document.DocumentId,
                document.Title,
                document.FolderId,
                document.Status,
                document.OwnerId,
                document.CreatedAt
            });

            logger.LogInformation("Created document {DocumentId}", document.DocumentId);

            return CreatedAtAction(nameof(GetDocument), new { id = document.DocumentId }, new
            {
                success = true,
                data = new
                {
                    document.DocumentId,
                    document.Title,
                    document.Status,
                    document.Description,
                    document.CreatedAt
                }
            });
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error creating document");
            return StatusCode(500, new { success = false, error = ex.Message });
        }
    }

    /// <summary>
    /// Automatic Document ID extraction after Docling/OCR parsing. Initial-upload
    /// detection only fills a blank ID. Updated-file detection may replace an
    /// existing incorrect ID, but only through the dedicated route protected by
    /// the caller's Upload Updated File permission.
    /// </summary>
    [HttpPost("{id}/extract-doc-id")]
    [HttpPost("{id}/extract-updated-doc-id")]
    public async Task<ActionResult<object>> ExtractDocId(Guid id, [FromBody] ExtractDocIdRequest req)
    {
        try
        {
            var document = await context.Documents.FirstOrDefaultAsync(d => d.DocumentId == id);
            if (document == null)
                return NotFound(new { success = false, error = "Document not found" });
            if (DirectDocumentRelease.Applies(document.Category, document.DocumentOrigin))
                return Ok(new { success = true, data = new { found = false, originalDocumentId = document.OriginalDocumentId,
                    alreadySet = !string.IsNullOrWhiteSpace(document.OriginalDocumentId), replaced = false } });

            var extracted = DocIdExtractor.Extract(req.Text);

            if (!string.IsNullOrWhiteSpace(document.OriginalDocumentId))
            {
                // Ordinary post-upload detection never replaces a resolved ID.
                // Upload Updated File explicitly opts in because the newly
                // uploaded revision may contain a corrected controlled ID.
                if (!req.ReplaceExisting || extracted == null)
                {
                    return Ok(new
                    {
                        success = true,
                        data = new
                        {
                            found = extracted != null,
                            originalDocumentId = document.OriginalDocumentId,
                            detectedDocumentId = extracted,
                            alreadySet = true,
                            replaced = false
                        }
                    });
                }

                var userId = GetCurrentUserId();
                var effectiveRole = await GetEffectiveRoleAsync(context, userId, document.FolderId);
                var roleAllowsUpload = await HasRolePermissionAsync(context, effectiveRole, rp => rp.Upload);
                var canReplaceFromUpdatedFile = await accessOverrideService.ResolveAsync(
                    userId,
                    document.DocumentId,
                    document.FolderId,
                    AccessOverrideActions.UploadUpdatedFile,
                    roleAllowsUpload);

                if (!canReplaceFromUpdatedFile)
                    return StatusCode(StatusCodes.Status403Forbidden, new { success = false, error = "Upload Updated File permission is required to replace the detected Document ID" });

                if (string.Equals(document.OriginalDocumentId.Trim(), extracted, StringComparison.OrdinalIgnoreCase))
                {
                    return Ok(new { success = true, data = new { found = true, originalDocumentId = document.OriginalDocumentId, detectedDocumentId = extracted, alreadySet = true, replaced = false } });
                }

                if (await IsDocIdTakenAsync(extracted, id))
                {
                    return Conflict(new
                    {
                        success = false,
                        error = $"The detected Document ID \"{extracted}\" is already used by another document"
                    });
                }

                var previousDocumentId = document.OriginalDocumentId;
                document.OriginalDocumentId = extracted;
                document.UpdatedAt = DateTime.UtcNow;
                await context.SaveChangesAsync();

                await auditService.LogAsync(userId, "DOCUMENT_ID_REPLACED_FROM_UPDATED_FILE", new
                {
                    document.DocumentId,
                    previousDocumentId,
                    originalDocumentId = extracted
                });

                return Ok(new { success = true, data = new { found = true, originalDocumentId = extracted, detectedDocumentId = extracted, alreadySet = true, replaced = true } });
            }

            // A value already used by another document is treated the same as
            // "nothing found" — this is a low-stakes automatic guess, so rather
            // than error out, leave the field blank and let QA resolve it
            // manually (enter a different ID or generate a fresh sequential one).
            if (extracted != null && await IsDocIdTakenAsync(extracted, id))
                extracted = null;

            if (extracted != null)
            {
                document.OriginalDocumentId = extracted;
                document.UpdatedAt = DateTime.UtcNow;
                await context.SaveChangesAsync();

                await auditService.LogAsync(GetCurrentUserId(), "DOCUMENT_ID_EXTRACTED", new
                {
                    document.DocumentId,
                    originalDocumentId = extracted
                });
            }

            return Ok(new { success = true, data = new { found = extracted != null, originalDocumentId = extracted, alreadySet = false } });
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error extracting Document ID for {DocumentId}", id);
            return StatusCode(500, new { success = false, error = ex.Message });
        }
    }

    /// <summary>
    /// Manual Document ID entry at QA Triage — QA/Admin only.
    /// </summary>
    [HttpPost("{id}/set-doc-id")]
    public async Task<ActionResult<object>> SetDocId(Guid id, [FromBody] SetDocIdRequest req)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(req.OriginalDocumentId))
                return BadRequest(new { success = false, error = "Document ID is required" });

            var document = await context.Documents.FirstOrDefaultAsync(d => d.DocumentId == id);
            if (document == null)
                return NotFound(new { success = false, error = "Document not found" });

            var roleCheck = await RequireQaOrAdminAsync(document.FolderId);
            if (roleCheck != null) return roleCheck;
            if (DirectDocumentRelease.Applies(document.Category, document.DocumentOrigin))
                return BadRequest(new { success = false, error = DirectDocumentRelease.DocumentIdError });

            if (await IsDocIdTakenAsync(req.OriginalDocumentId, id))
                return BadRequest(new { success = false, error = $"Document ID \"{req.OriginalDocumentId.Trim()}\" is already used by another document" });

            document.OriginalDocumentId = req.OriginalDocumentId.Trim();
            document.UpdatedAt = DateTime.UtcNow;
            await context.SaveChangesAsync();

            await auditService.LogAsync(GetCurrentUserId(), "DOCUMENT_ID_SET_MANUALLY", new
            {
                document.DocumentId,
                originalDocumentId = document.OriginalDocumentId
            });

            return Ok(new { success = true, data = new { originalDocumentId = document.OriginalDocumentId } });
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error setting Document ID for {DocumentId}", id);
            return StatusCode(500, new { success = false, error = ex.Message });
        }
    }

    /// <summary>
    /// System auto-generation of a Document ID at QA Triage.
    /// Format: SWS-YYMM####, with an atomic four-digit sequence that restarts
    /// for each UTC calendar month (for example, SWS-26080001).
    /// </summary>
    [HttpPost("{id}/generate-doc-id")]
    public async Task<ActionResult<object>> GenerateDocId(Guid id)
    {
        try
        {
            var document = await context.Documents.FirstOrDefaultAsync(d => d.DocumentId == id);
            if (document == null)
                return NotFound(new { success = false, error = "Document not found" });

            var roleCheck = await RequireQaOrAdminAsync(document.FolderId);
            if (roleCheck != null) return roleCheck;
            if (DirectDocumentRelease.Applies(document.Category, document.DocumentOrigin))
                return BadRequest(new { success = false, error = DirectDocumentRelease.DocumentIdError });

            var now = DateTime.UtcNow;
            var periodKey = now.ToString("yyMM", System.Globalization.CultureInfo.InvariantCulture);
            var currentPeriodPattern = $"^SWS-{periodKey}[0-9]{{4}}$";

            await using var transaction = await context.Database.BeginTransactionAsync();

            // One counter row per month serializes concurrent generation. The
            // existing-ID maximum also advances past matching manually entered IDs.
            await using var sequenceCommand = context.Database.GetDbConnection().CreateCommand();
            sequenceCommand.Transaction = transaction.GetDbTransaction();
            sequenceCommand.CommandText = """
                INSERT INTO dms_document_id_sequences (period_key, last_value, updated_at)
                VALUES (
                    @period_key,
                    COALESCE((
                        SELECT MAX(RIGHT(original_document_id, 4)::INTEGER)
                        FROM dms_documents
                        WHERE original_document_id ~* @period_pattern
                    ), 0) + 1,
                    now()
                )
                ON CONFLICT (period_key) DO UPDATE
                SET last_value = GREATEST(
                        dms_document_id_sequences.last_value + 1,
                        EXCLUDED.last_value
                    ),
                    updated_at = now()
                RETURNING last_value
                """;

            var periodParameter = sequenceCommand.CreateParameter();
            periodParameter.ParameterName = "period_key";
            periodParameter.Value = periodKey;
            sequenceCommand.Parameters.Add(periodParameter);

            var patternParameter = sequenceCommand.CreateParameter();
            patternParameter.ParameterName = "period_pattern";
            patternParameter.Value = currentPeriodPattern;
            sequenceCommand.Parameters.Add(patternParameter);

            var nextNumberValue = await sequenceCommand.ExecuteScalarAsync();
            var nextNumber = Convert.ToInt32(nextNumberValue, System.Globalization.CultureInfo.InvariantCulture);

            if (nextNumber > 9999)
            {
                await transaction.RollbackAsync();
                return Conflict(new
                {
                    success = false,
                    error = $"The Document ID sequence for {periodKey} has reached its 9,999-document limit"
                });
            }

            var generated = $"SWS-{periodKey}{nextNumber:D4}";
            document.OriginalDocumentId = generated;
            document.UpdatedAt = now;
            await context.SaveChangesAsync();

            await auditService.LogAsync(GetCurrentUserId(), "DOCUMENT_ID_GENERATED", new
            {
                document.DocumentId,
                originalDocumentId = generated
            });

            await transaction.CommitAsync();

            return Ok(new { success = true, data = new { originalDocumentId = generated } });
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error generating Document ID for {DocumentId}", id);
            return StatusCode(500, new { success = false, error = ex.Message });
        }
    }

    // Document ID resolution (manual entry or system-generated) at QA Triage —
    // its own independently-grantable flag (migration 067), decoupled from
    // CanApprove/CanViewQaStage so a role can be given just this one ability
    // without also getting full QA Accept/Reject rights. This used to check
    // the folder-scoped Reader/Writer/Manager/QA/Admin role instead, a
    // leftover from before the Session 27 redesign that moved approval-stage
    // actions onto the page-access-role system — it was simply missed when
    // that redesign happened, so a real QA/Admin user without an unrelated
    // per-folder "QA" grant was wrongly rejected.
    private async Task<ActionResult<object>?> RequireQaOrAdminAsync(Guid folderId)
    {
        var userId = GetCurrentUserId();
        var pageAccessRole = await GetPageAccessRoleAsync(context, userId);

        if (pageAccessRole == null || !pageAccessRole.CanResolveDocumentId)
        {
            return StatusCode(StatusCodes.Status403Forbidden, new
            {
                success = false,
                error = "Your role does not have permission to resolve Document IDs"
            });
        }

        return null;
    }

    // Doc ID must be unique across every document (case-insensitive) — backed by
    // a DB-level unique index (migration 055) as the hard guarantee; this is the
    // friendly pre-check so a collision surfaces as a clear 400, not a raw
    // Postgres constraint-violation exception.
    private async Task<bool> IsDocIdTakenAsync(string docId, Guid? excludeDocumentId = null)
    {
        var normalized = docId.Trim();
        return await context.Documents.IgnoreQueryFilters().AnyAsync(d =>
            d.OriginalDocumentId != null &&
            d.OriginalDocumentId.ToLower() == normalized.ToLower() &&
            d.DocumentId != excludeDocumentId);
    }

    // POST /api/documents/{id}/upload — upload a file
    [HttpPost("{id}/upload")]
    public async Task<ActionResult<object>> UploadVersion(Guid id, IFormFile file, [FromForm] string? versionLabel = null,
        [FromForm] Guid? ownerId = null, [FromForm] Guid? auditCycleId = null, [FromForm] string? category = null, [FromForm] Guid? pcarId = null)
    {
        try
        {
            // A genuinely empty (0-byte) file is a real, valid upload — MinIO
            // stores empty objects fine — so only reject when no file was sent
            // at all. Previously this rejected 0-byte files too, which silently
            // left behind a document row with no version at all (createDocument
            // had already succeeded before this call), surfacing later as a
            // permanently broken "preview unavailable" with no file to preview.
            if (file == null)
                return BadRequest(new { success = false, error = "File is required" });

            // Both real call sites (the new-document upload form and Upload New
            // Version/Upload Updated File) already require this client-side —
            // enforced here too so a direct API call can't attach a version
            // with no label at all.
            // Verify the document exists
            var document = await context.Documents
                .FirstOrDefaultAsync(d => d.DocumentId == id);

            if (document == null)
                return NotFound(new { success = false, error = "Document not found" });
            // Category is editable metadata. A category alone must not turn a
            // file outside an Evidences folder into a linked audit record.
            var userId = GetCurrentUserId();
            if (pcarId.HasValue)
            {
                var finding = await context.Tasks.FirstOrDefaultAsync(t => t.TaskId == pcarId && t.TaskType == "pcar" && t.Status == "open"
                    && (t.DocumentId == id || context.TaskDocumentLinks.Any(l => l.TaskId == t.TaskId && l.DocumentId == id)));
                var role = await GetPageAccessRoleAsync(context, userId);
                if (finding == null || !await HttpContext.RequestServices.GetRequiredService<TaskService>().CanManageTaskAsync(finding, userId, role?.CanManageAllTasks == true))
                    return BadRequest(new { error = "Select an open PCAR you manage that links to this document" });
            }
            var previousCategory = document.Category;
            var requestedCategory = string.IsNullOrWhiteSpace(category) ? previousCategory : category.Trim();
            if (requestedCategory != previousCategory)
            {
                var pageAccessRole = await GetPageAccessRoleAsync(context, userId);
                if (!await CanEditDocumentMetadataAsync(userId, document, pageAccessRole))
                    return StatusCode(StatusCodes.Status403Forbidden, new { success = false, error = "Your role does not have permission to edit this document's category" });
            }
            var isEvidenceFolder = await context.Folders.AnyAsync(f => f.FolderId == document.FolderId && f.Name.ToLower() == "evidences");
            var isEvidenceDocument = isEvidenceFolder && string.Equals(requestedCategory, "Evidence", StringComparison.OrdinalIgnoreCase);
            if (!isEvidenceDocument && string.IsNullOrWhiteSpace(versionLabel))
                return BadRequest(new { success = false, error = "Version label is required" });
            if (isEvidenceDocument && auditCycleId.HasValue && !await IsOpenMatchingEvidenceCycleAsync(document.FolderId, auditCycleId.Value))
                return BadRequest(new { success = false, error = "Select an open audit cycle that matches this Evidence folder" });

            var activeApprovalDocument = await ActiveVersionReview(id).FirstOrDefaultAsync();
            if (activeApprovalDocument?.Status == "pending")
                return Conflict(new { success = false, error = "This document is awaiting review. Request a correction before uploading a new version.",
                    VersionReview = new VersionReview(activeApprovalDocument.ApprovalId, activeApprovalDocument.Status, activeApprovalDocument.IsObsoleteRequest) });
            var directRelease = DirectDocumentRelease.Applies(requestedCategory, document.DocumentOrigin);
            if (activeApprovalDocument != null && directRelease != DirectDocumentRelease.Applies(previousCategory, document.DocumentOrigin))
                return Conflict(new { success = false, error = "Complete the active workflow before changing this document's release requirements." });
            var releaseOnUpload = activeApprovalDocument == null && directRelease;

            var previousOwnerId = document.OwnerId;

            // Critical gap found in production: this endpoint let ANY user
            // upload a new version even while another user had the document
            // checked out, silently overwriting the locked edit and defeating
            // the whole point of the checkout lock. A user may only replace
            // the file while it's locked if they're the one holding the lock
            // — full stop, no exception for AdminForceUnlock/Unlock-override
            // here. Having the *capability* to force-unlock must never
            // silently bypass the block; an admin who actually wants to
            // override someone else's lock has to call POST
            // {id}/versions/{versionId}/force-unlock first, which is itself
            // audited (FORCE_UNLOCK) and notifies the document owner — that
            // explicit, logged step is the whole point, not a formality this
            // endpoint could just skip on their behalf.
            if (ownerId.HasValue && ownerId.Value != document.OwnerId)
            {
                var ownerExists = await context.Users.AnyAsync(u => u.UserId == ownerId.Value && u.IsActive);
                if (!ownerExists)
                    return BadRequest(new { success = false, error = "Owner not found" });

                var isDocumentOwner = document.OwnerId == userId;
                var pageAccessRole = await GetPageAccessRoleAsync(context, userId);
                if (!isDocumentOwner && pageAccessRole?.BypassFolderPermissions != true)
                    return StatusCode(StatusCodes.Status403Forbidden, new { success = false, error = "Only the current file owner or a Full Access user can change the document owner" });
            }

            var currentVersion = document.CurrentVersionId.HasValue
                ? await context.DocumentVersions.FirstOrDefaultAsync(v => v.VersionId == document.CurrentVersionId)
                : null;

            if (currentVersion is { IsCheckedOut: true } && currentVersion.CheckedOutById != userId)
            {
                var lockedByName = await context.Users
                    .Where(u => u.UserId == currentVersion.CheckedOutById)
                    .Select(u => u.FullName)
                    .FirstOrDefaultAsync();
                return StatusCode(StatusCodes.Status423Locked, new
                {
                    success = false,
                    error = $"This document is locked for editing by {lockedByName ?? "another user"} — force-unlock it first if you need to override their lock."
                });
            }

            // Compute the SHA256 hash of the file
            string sha256Hash;
            using (var sha256 = SHA256.Create())
            {
                var hash = await sha256.ComputeHashAsync(file.OpenReadStream());
                sha256Hash = BitConverter.ToString(hash).Replace("-", "").ToLowerInvariant();
            }

            // Reset the stream
            file.OpenReadStream().Seek(0, SeekOrigin.Begin);

            // dms_document_versions has a unique (document_id, version_number)
            // constraint — hardcoding "1.0" only worked because this endpoint
            // was previously only ever called once per document, at creation.
            // Now that re-uploading a new version of an existing document is a
            // real action (releases a checkout lock), each call must bump the
            // version number instead of colliding with the first upload.
            var nextMajorVersion = 1 + await context.DocumentVersions
                .Where(v => v.DocumentId == id)
                .Select(v => (int?)v.MajorVersion)
                .MaxAsync() ?? 1;

            // Create a new version
            var now = DateTime.UtcNow;
            var version = new DmsDocumentVersion
            {
                VersionId = Guid.NewGuid(),
                DocumentId = id,
                VersionNumber = $"{nextMajorVersion}.0",
                VersionLabel = isEvidenceDocument || string.IsNullOrWhiteSpace(versionLabel) ? null : versionLabel.Trim(),
                MajorVersion = nextMajorVersion,
                MinorVersion = 0,
                FileName = file.FileName,
                FileSizeBytes = file.Length,
                MimeType = DownloadContentType(file.FileName),
                Sha256Hash = sha256Hash,
                Status = releaseOnUpload ? "released" : "draft",
                ApprovedAt = releaseOnUpload ? now : null,
                CreatedAt = now,
                UpdatedAt = now
            };

            // Upload the file to MinIO
            var objectKey = $"documents/{id}/{version.VersionId}/{file.FileName}";
            await minioService.UploadAsync(
                objectKey,
                file.OpenReadStream(),
                DownloadContentType(file.FileName));

            version.S3ObjectKey = objectKey;

            // Save to the database
            version.PcarId = pcarId;
            context.DocumentVersions.Add(version);
            document.CurrentVersionId = version.VersionId;
            document.Category = requestedCategory;
            if (ownerId.HasValue)
                document.OwnerId = ownerId.Value;
            document.UpdatedAt = DateTime.UtcNow;

            // Only a correction-requested workflow can accept a new version.
            // Point that workflow at the correction while retaining its stage;
            // the correction task must be resubmitted before review can resume.
            if (activeApprovalDocument != null)
            {
                activeApprovalDocument.VersionId = version.VersionId;
                activeApprovalDocument.UpdatedAt = DateTime.UtcNow;
            }

            // A new upload after release is a new controlled revision. Keep the
            // historic version Released, but make the new current revision a
            // Draft until it is explicitly submitted. Correction uploads tied
            // to an active approval keep that workflow's current stage.
            if (activeApprovalDocument == null)
                document.Status = version.Status;

            // Evidence records stay outside the controlled-document approval
            // workflow. The immutable version uploaded now is attached to the
            // active ISO cycle, preserving any older cycle's evidence version.
            if (isEvidenceDocument)
                await AssignEvidenceVersionToCycleAsync(document, version, userId, auditCycleId);

            await context.SaveChangesAsync();
            backgroundJobs.Enqueue<OcrIndexService>(service => service.ReindexJobAsync(id));

            await auditService.LogAsync(userId, DOCUMENT_UPLOADED, new
            {
                version.VersionId,
                document.DocumentId,
                version.FileName,
                version.FileSizeBytes,
                version.Sha256Hash,
                version.MimeType,
                PreviousOwnerId = previousOwnerId,
                document.OwnerId,
                CategoryChanges = AuditService.BuildChanges(("Category", previousCategory, document.Category)),
                ReleasedAutomatically = releaseOnUpload,
                version.CreatedAt
            });

            logger.LogInformation("Uploaded file to document {DocumentId}", id);

            if (currentVersion is { IsCheckedOut: true })
                await notificationService.NotifyDocumentOwnerAsync(id, userId, "Your document was unlocked", "The updated file was uploaded, releasing the editing lock.");

            return Ok(new
            {
                success = true,
                data = new
                {
                    version.VersionId,
                    version.FileName,
                    version.FileSizeBytes,
                    version.Sha256Hash,
                    version.S3ObjectKey,
                    version.Status,
                    document.Category,
                    version.CreatedAt
                }
            });
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error uploading file to document {DocumentId}", id);
            return StatusCode(500, new { success = false, error = ex.Message });
        }
    }

    // Assign the uploaded immutable version to the selected ISO programme while
    // keeping previous cycle assignments and evidence links intact.
    private async Task AssignEvidenceVersionToCycleAsync(DmsDocument document, DmsDocumentVersion version, Guid userId, Guid? requestedAuditCycleId)
    {
        var folders = await context.Folders.AsNoTracking()
            .Select(folder => new { folder.FolderId, folder.ParentFolderId, folder.Name })
            .ToListAsync();
        var byId = folders.ToDictionary(folder => folder.FolderId, folder => (folder.ParentFolderId, folder.Name));
        var path = new List<string>();
        var current = document.FolderId;
        var guard = 0;
        while (byId.TryGetValue(current, out var folder) && guard++ < 64)
        {
            path.Insert(0, folder.Name);
            if (!folder.ParentFolderId.HasValue) break;
            current = folder.ParentFolderId.Value;
        }

        var isControlledEvidence = path.Count >= 5
            && path[0].Equals("Corporate", StringComparison.OrdinalIgnoreCase)
            && path[1].Equals("QMS", StringComparison.OrdinalIgnoreCase)
            && path[2].Equals("Procedures", StringComparison.OrdinalIgnoreCase)
            && path.Any(name => name.Equals("Evidences", StringComparison.OrdinalIgnoreCase))
            && !path.Any(name => name.Equals("OLD DMS", StringComparison.OrdinalIgnoreCase));
        if (!isControlledEvidence) return;

        var standard = path.Skip(3).Any(name => name.Equals("ISO 27001", StringComparison.OrdinalIgnoreCase))
            ? "ISO 27001:2022"
            : "ISO 9001:2015";
        var selectedCycle = requestedAuditCycleId.HasValue
            ? await context.AuditCycles.FirstOrDefaultAsync(cycle => cycle.AuditCycleId == requestedAuditCycleId.Value && cycle.Standard == standard && cycle.Status != "completed")
            : await context.AuditCycles.FirstOrDefaultAsync(cycle => cycle.Standard == standard && cycle.Status == "active");
        if (selectedCycle == null) return;

        var now = DateTime.UtcNow;
        var versionAssignment = await context.EvidenceVersionCycleAssignments
            .FirstOrDefaultAsync(assignment => assignment.DocumentId == document.DocumentId && assignment.AuditCycleId == selectedCycle.AuditCycleId);
        if (versionAssignment == null)
        {
            context.EvidenceVersionCycleAssignments.Add(new DmsEvidenceVersionCycleAssignment
            {
                DocumentId = document.DocumentId,
                AuditCycleId = selectedCycle.AuditCycleId,
                VersionId = version.VersionId,
                Standard = standard,
                AssignedBy = userId,
                AssignedAt = now,
            });
        }
        else
        {
            versionAssignment.VersionId = version.VersionId;
            versionAssignment.Standard = standard;
            versionAssignment.AssignedBy = userId;
            versionAssignment.AssignedAt = now;
        }

        // Retain the earlier document-level assignment for existing report
        // consumers. The version-level table above is the audit history.
        var legacyAssignment = await context.EvidenceCycleAssignments
            .FirstOrDefaultAsync(assignment => assignment.DocumentId == document.DocumentId);
        if (legacyAssignment == null)
        {
            context.EvidenceCycleAssignments.Add(new DmsEvidenceCycleAssignment
            {
                DocumentId = document.DocumentId,
                AuditCycleId = selectedCycle.AuditCycleId,
                Standard = standard,
                AssignedBy = userId,
                AssignedAt = now,
            });
        }
        else
        {
            legacyAssignment.AuditCycleId = selectedCycle.AuditCycleId;
            legacyAssignment.Standard = standard;
            legacyAssignment.AssignedBy = userId;
            legacyAssignment.AssignedAt = now;
        }

        // Policy/process links state what the evidence supports. Carry them
        // into the newly active cycle while retaining the original links.
        var previousRelatedDocumentIds = await context.EvidenceLinks
            .Where(link => link.EvidenceDocumentId == document.DocumentId
                && link.AuditCycleId.HasValue
                && link.AuditCycleId != selectedCycle.AuditCycleId)
            .Select(link => link.RelatedDocumentId)
            .Distinct()
            .ToListAsync();
        var linkedForActiveCycle = await context.EvidenceLinks
            .Where(link => link.EvidenceDocumentId == document.DocumentId && link.AuditCycleId == selectedCycle.AuditCycleId)
            .Select(link => link.RelatedDocumentId)
            .ToListAsync();
        foreach (var relatedDocumentId in previousRelatedDocumentIds.Except(linkedForActiveCycle))
        {
            context.EvidenceLinks.Add(new DmsEvidenceLink
            {
                EvidenceLinkId = Guid.NewGuid(),
                EvidenceDocumentId = document.DocumentId,
                RelatedDocumentId = relatedDocumentId,
                ProgrammeYear = selectedCycle.StartDate.Year,
                AuditCycleId = selectedCycle.AuditCycleId,
                OwnerId = userId,
                CreatedAt = now,
            });
        }
    }

    private async Task<bool> IsOpenMatchingEvidenceCycleAsync(Guid folderId, Guid auditCycleId)
    {
        var folders = await context.Folders.AsNoTracking()
            .Select(folder => new { folder.FolderId, folder.ParentFolderId, folder.Name })
            .ToListAsync();
        var byId = folders.ToDictionary(folder => folder.FolderId, folder => (folder.ParentFolderId, folder.Name));
        var path = new List<string>(); var current = folderId; var guard = 0;
        while (byId.TryGetValue(current, out var folder) && guard++ < 64)
        {
            path.Insert(0, folder.Name);
            if (!folder.ParentFolderId.HasValue) break;
            current = folder.ParentFolderId.Value;
        }
        var controlled = path.Count >= 5
            && path[0].Equals("Corporate", StringComparison.OrdinalIgnoreCase)
            && path[1].Equals("QMS", StringComparison.OrdinalIgnoreCase)
            && path[2].Equals("Procedures", StringComparison.OrdinalIgnoreCase)
            && path.Any(name => name.Equals("Evidences", StringComparison.OrdinalIgnoreCase))
            && !path.Any(name => name.Equals("OLD DMS", StringComparison.OrdinalIgnoreCase));
        if (!controlled) return false;
        var standard = path.Skip(3).Any(name => name.Equals("ISO 27001", StringComparison.OrdinalIgnoreCase)) ? "ISO 27001:2022" : "ISO 9001:2015";
        return await context.AuditCycles.AnyAsync(cycle => cycle.AuditCycleId == auditCycleId && cycle.Standard == standard && cycle.Status != "completed");
    }

    // Revert creates a new immutable version; it never rewrites history.
    [HttpPost("{id}/versions/{versionId}/revert")]
    public async Task<ActionResult<object>> RevertToVersion(Guid id, Guid versionId)
    {
        try
        {
            var document = await context.Documents.FirstOrDefaultAsync(d => d.DocumentId == id);
            if (document == null)
                return NotFound(new { success = false, error = "Document not found" });

            var activeApprovalDocumentForRevert = await ActiveVersionReview(id).FirstOrDefaultAsync();
            if (activeApprovalDocumentForRevert?.Status == "pending")
                return Conflict(new { success = false, error = "This document is awaiting review. Request a correction before reverting to another version." });

            var targetVersion = await context.DocumentVersions.FirstOrDefaultAsync(v => v.VersionId == versionId && v.DocumentId == id);
            if (targetVersion == null)
                return NotFound(new { success = false, error = "Version not found" });

            if (targetVersion.VersionId == document.CurrentVersionId)
                return BadRequest(new { success = false, error = "This is already the current version" });

            // Same lock check as uploading a new version — reverting replaces
            // the current version's content just like a fresh upload would.
            // No AdminForceUnlock exception here either — see the matching
            // note in UploadVersion above; force-unlock must be its own
            // explicit, audited step, never silently implied by this call.
            var userId = GetCurrentUserId();
            var currentVersion = document.CurrentVersionId.HasValue
                ? await context.DocumentVersions.FirstOrDefaultAsync(v => v.VersionId == document.CurrentVersionId)
                : null;

            if (currentVersion is { IsCheckedOut: true } && currentVersion.CheckedOutById != userId)
                return StatusCode(StatusCodes.Status423Locked, new { success = false, error = "This document is locked for editing by another user — force-unlock it first if you need to override their lock." });

            var nextMajorVersion = 1 + await context.DocumentVersions
                .Where(v => v.DocumentId == id)
                .Select(v => (int?)v.MajorVersion)
                .MaxAsync() ?? 1;

            // Copying the target's own label verbatim (the old behavior) made a
            // revert look like a plain duplicate of that old entry instead of a
            // new, distinct restore — keep the original label's own name but
            // mark clearly which version it was restored from; the row's own
            // CreatedAt (already shown next to the label everywhere versions are
            // listed) is the actual restore timestamp, so it isn't duplicated here.
            var restoredLabel = string.IsNullOrWhiteSpace(targetVersion.VersionLabel)
                ? $"Restored from v{targetVersion.VersionNumber}"
                : $"{targetVersion.VersionLabel} (Restored from v{targetVersion.VersionNumber})";

            var releaseOnRevert = activeApprovalDocumentForRevert == null && DirectDocumentRelease.Applies(document.Category, document.DocumentOrigin);
            var revertedVersion = new DmsDocumentVersion
            {
                VersionId = Guid.NewGuid(),
                DocumentId = id,
                VersionNumber = $"{nextMajorVersion}.0",
                VersionLabel = restoredLabel,
                MajorVersion = nextMajorVersion,
                MinorVersion = 0,
                FileName = targetVersion.FileName,
                FileSizeBytes = targetVersion.FileSizeBytes,
                MimeType = DownloadContentType(targetVersion.FileName),
                S3ObjectKey = targetVersion.S3ObjectKey,
                Sha256Hash = targetVersion.Sha256Hash,
                Status = releaseOnRevert ? "released" : "draft",
                ApprovedAt = releaseOnRevert ? DateTime.UtcNow : null,
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow,
            };

            context.DocumentVersions.Add(revertedVersion);
            document.CurrentVersionId = revertedVersion.VersionId;
            if (releaseOnRevert) document.Status = "released";
            document.UpdatedAt = DateTime.UtcNow;

            // Same re-pointing as UploadVersion above — only the one live
            // approval may follow a revert. Rejected/approved/superseded
            // historical workflows remain attached to their original version.
            if (activeApprovalDocumentForRevert != null)
            {
                activeApprovalDocumentForRevert.VersionId = revertedVersion.VersionId;
                activeApprovalDocumentForRevert.UpdatedAt = DateTime.UtcNow;
            }

            await context.SaveChangesAsync();
            backgroundJobs.Enqueue<OcrIndexService>(service => service.ReindexJobAsync(id));

            await auditService.LogAsync(userId, DOCUMENT_VERSION_REVERTED, new
            {
                document.DocumentId,
                RevertedFromVersionId = targetVersion.VersionId,
                RevertedFromVersionNumber = targetVersion.VersionNumber,
                NewVersionId = revertedVersion.VersionId,
                NewVersionNumber = revertedVersion.VersionNumber,
            });

            logger.LogInformation("Reverted document {DocumentId} to version {VersionNumber}", id, targetVersion.VersionNumber);

            await notificationService.NotifyDocumentOwnerAsync(id, userId, "Your document was reverted", $"Reverted to version {targetVersion.VersionNumber}.");

            return Ok(new
            {
                success = true,
                data = new
                {
                    revertedVersion.VersionId,
                    revertedVersion.VersionNumber,
                    revertedVersion.FileName,
                    revertedVersion.CreatedAt,
                }
            });
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error reverting document {DocumentId} to version {VersionId}", id, versionId);
            return StatusCode(500, new { success = false, error = ex.Message });
        }
    }

    // GET /api/documents/{id}/download — download a file
    // The browser receives only the generated PDF, not the original file plus
    // a second browser-to-renderer upload.
    // DELETE /api/documents/{id}/versions/{versionId} — remove one historical
    // version from normal use. The current version can never be deleted. The
    // row is tombstoned instead of physically removed because approval,
    // signature, and OCR records are immutable compliance evidence and may
    // still reference it.
    [HttpDelete("{id}/versions/{versionId}")]
    public async Task<ActionResult<object>> DeleteHistoricalVersion(Guid id, Guid versionId)
    {
        try
        {
            var userId = GetCurrentUserId();
            var pageAccessRole = await GetPageAccessRoleAsync(context, userId);
            if (pageAccessRole?.CanDeleteDocumentVersions != true)
                return StatusCode(StatusCodes.Status403Forbidden, new { success = false, error = "Your role cannot delete old document versions" });

            var document = await context.Documents.FirstOrDefaultAsync(d => d.DocumentId == id);
            if (document == null)
                return NotFound(new { success = false, error = "Document not found" });

            // The role flag grants the destructive action, but it does not
            // reveal documents the caller cannot otherwise access.
            if (!await accessOverrideService.HasDocumentReadAccessAsync(userId, document.DocumentId, document.FolderId))
                return StatusCode(StatusCodes.Status403Forbidden, new { success = false, error = "No permission to access this document" });

            var version = await context.DocumentVersions
                .FirstOrDefaultAsync(v => v.VersionId == versionId && v.DocumentId == id);
            if (version == null)
                return NotFound(new { success = false, error = "Version not found" });

            if (document.CurrentVersionId == version.VersionId)
                return BadRequest(new { success = false, error = "The current document version cannot be deleted" });

            if (version.IsCheckedOut)
                return BadRequest(new { success = false, error = "A checked-out version cannot be deleted. Release its editing lock first." });

            var documentPath = await auditService.ResolveDocumentPathAsync(id);
            var deletedAt = DateTime.UtcNow;
            version.DeletedAt = deletedAt;
            version.DeletedById = userId;
            version.UpdatedAt = deletedAt;
            await context.SaveChangesAsync();

            await auditService.LogAsync(userId, DOCUMENT_VERSION_DELETED, new
            {
                document.DocumentId,
                DocumentPath = documentPath,
                version.VersionId,
                version.VersionNumber,
                version.VersionLabel,
                version.FileName,
                version.Sha256Hash,
                DeletedAt = deletedAt,
            });

            // Preserve content whenever another version shares the same
            // object or immutable compliance evidence references this one.
            // Otherwise reclaim the now-unreachable object from MinIO.
            var objectIsShared = await context.DocumentVersions
                .IgnoreQueryFilters()
                .AnyAsync(v => v.VersionId != version.VersionId && v.S3ObjectKey == version.S3ObjectKey && v.DeletedAt == null);
            var hasComplianceEvidence = await context.ApprovalDocuments.AnyAsync(a => a.VersionId == version.VersionId)
                || await context.OcrIndexes.AnyAsync(o => o.VersionId == version.VersionId)
                || await context.Esignatures.AnyAsync(e => e.VersionId == version.VersionId);

            var contentRemoved = false;
            if (!objectIsShared && !hasComplianceEvidence && !string.IsNullOrWhiteSpace(version.S3ObjectKey))
            {
                try
                {
                    await minioService.DeleteAsync(version.S3ObjectKey);
                    contentRemoved = true;
                }
                catch (Exception ex)
                {
                    // The authoritative database deletion already succeeded;
                    // leave a warning for storage cleanup without resurrecting
                    // the version in the user-facing history.
                    logger.LogWarning(ex, "Version {VersionId} was deleted but object {ObjectKey} could not be removed", version.VersionId, version.S3ObjectKey);
                }
            }

            logger.LogInformation("Deleted historical version {VersionId} of document {DocumentId}", versionId, id);
            return Ok(new { success = true, message = "Old version deleted", data = new { version.VersionId, ContentRemoved = contentRemoved } });
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error deleting version {VersionId} of document {DocumentId}", versionId, id);
            return StatusCode(500, new { success = false, error = ex.Message });
        }
    }

    [HttpGet("{id}/versions/{versionId}/preview")]
    public async Task<ActionResult> PreviewVersion(Guid id, Guid versionId, CancellationToken cancellationToken)
    {
        try
        {
            var version = await context.DocumentVersions
                .AsNoTracking()
                .FirstOrDefaultAsync(
                    dv => dv.VersionId == versionId && dv.DocumentId == id,
                    cancellationToken);

            if (version == null)
                return NotFound(new { success = false, error = "Version not found" });

            if (string.IsNullOrEmpty(version.S3ObjectKey))
                return BadRequest(new { success = false, error = "File has not been uploaded yet" });

            if (!PdfPreviewExtensions.Contains(Path.GetExtension(version.FileName)))
                return StatusCode(StatusCodes.Status415UnsupportedMediaType, new
                {
                    success = false,
                    error = "This file type does not use the generated PDF preview endpoint",
                });

            await using var sourceStream = await minioService.DownloadAsync(version.S3ObjectKey);
            using var multipart = new MultipartFormDataContent();
            using var fileContent = new StreamContent(sourceStream);
            if (MediaTypeHeaderValue.TryParse(version.MimeType, out var sourceContentType))
                fileContent.Headers.ContentType = sourceContentType;
            multipart.Add(fileContent, "file", version.FileName);

            var previewClient = httpClientFactory.CreateClient("OcrRag");
            using var previewResponse = await previewClient.PostAsync(
                "api/documents/convert-to-pdf",
                multipart,
                cancellationToken);

            if (!previewResponse.IsSuccessStatusCode)
            {
                var detail = await previewResponse.Content.ReadAsStringAsync(cancellationToken);
                logger.LogWarning(
                    "Preview conversion failed for document {DocumentId}, version {VersionId}: {Status} {Detail}",
                    id,
                    versionId,
                    previewResponse.StatusCode,
                    detail);
                return StatusCode(StatusCodes.Status502BadGateway, new
                {
                    success = false,
                    error = "The document preview service could not render this file",
                });
            }

            var pdfBytes = await previewResponse.Content.ReadAsByteArrayAsync(cancellationToken);
            if (!pdfBytes.AsSpan().StartsWith("%PDF-"u8))
                return StatusCode(StatusCodes.Status502BadGateway, new { success = false, error = "The preview service returned an invalid PDF" });
            Response.Headers["X-Content-Type-Options"] = "nosniff";
            Response.Headers["Content-Security-Policy"] = "sandbox";
            Response.Headers.CacheControl = "private, no-store";
            if (previewResponse.Headers.TryGetValues("X-Preview-Cache", out var cacheValues))
                Response.Headers["X-Preview-Cache"] = cacheValues.FirstOrDefault();
            Response.Headers.ContentDisposition = new ContentDispositionHeaderValue("inline")
            {
                FileNameStar = Path.GetFileNameWithoutExtension(version.FileName) + ".pdf",
            }.ToString();

            return File(pdfBytes, "application/pdf");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return new EmptyResult();
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error previewing version {VersionId} of document {DocumentId}", versionId, id);
            return StatusCode(500, new { success = false, error = "Document preview failed" });
        }
    }

    // Download the immutable original file bytes.
    [HttpGet("{id}/versions/{versionId}/download")]
    public async Task<ActionResult> DownloadVersion(Guid id, Guid versionId)
    {
        try
        {
            // Verify the version exists
            var version = await context.DocumentVersions
                .FirstOrDefaultAsync(dv => dv.VersionId == versionId && dv.DocumentId == id);

            if (version == null)
                return NotFound(new { success = false, error = "Version not found" });

            if (string.IsNullOrEmpty(version.S3ObjectKey))
                return BadRequest(new { success = false, error = "File has not been uploaded yet" });

            // Get the document data
            var document = await context.Documents
                .FirstOrDefaultAsync(d => d.DocumentId == id);

            // Download from MinIO
            var stream = await minioService.DownloadAsync(version.S3ObjectKey);

            var currentUserId = GetCurrentUserId();
            await auditService.LogAsync(currentUserId, DOCUMENT_DOWNLOADED, new
            {
                version.VersionId,
                document?.DocumentId,
                version.FileName,
                version.FileSizeBytes,
                DownloadedAt = DateTime.UtcNow
            });

            logger.LogInformation("Downloaded version {VersionId} of document {DocumentId}", versionId, id);

            Response.Headers["X-Content-Type-Options"] = "nosniff";
            return File(
                stream,
                DownloadContentType(version.FileName),
                version.FileName);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error downloading version {VersionId}", versionId);
            return StatusCode(500, new { success = false, error = ex.Message });
        }
    }

    private async Task<bool> CanEditDocumentMetadataAsync(Guid userId, DmsDocument document, DmsPageAccessRole? pageAccessRole)
    {
        var effectiveRole = await GetEffectiveRoleAsync(context, userId, document.FolderId);
        var editBaseline = (effectiveRole is FolderRoles.Admin or FolderRoles.Manager) || pageAccessRole?.CanEditFiles == true;
        return await accessOverrideService.ResolveAsync(userId, document.DocumentId, document.FolderId, AccessOverrideActions.FileEdit, editBaseline);
    }

    // PUT /api/documents/{id} — update document data
    [HttpPut("{id}")]
    public async Task<ActionResult<object>> UpdateDocument(Guid id, [FromBody] UpdateDocumentRequest req)
    {
        try
        {
            var document = await context.Documents
                .FirstOrDefaultAsync(d => d.DocumentId == id);

            if (document == null)
                return NotFound(new { success = false, error = "Document not found" });

            // This previously had no permission check at all — any authenticated user
            // could edit any document's metadata regardless of role. Edit is its own
            // dedicated action (distinct from Rename), hidden from everyone by default
            // — either an Admin grants it per user/group via an override, or the
            // caller's global page-access role carries the blanket CanEditFiles flag.
            var userId = GetCurrentUserId();
            var pageAccessRole = await GetPageAccessRoleAsync(context, userId);
            if (!await CanEditDocumentMetadataAsync(userId, document, pageAccessRole))
                return StatusCode(StatusCodes.Status403Forbidden, new { success = false, error = "Your role does not have permission to edit this document" });

            var isDocumentOwner = document.OwnerId == userId;
            var hasFullAccess = pageAccessRole?.BypassFolderPermissions == true;
            if (req.OwnerId.HasValue && req.OwnerId.Value != document.OwnerId && !isDocumentOwner && !hasFullAccess)
                return StatusCode(StatusCodes.Status403Forbidden, new { success = false, error = "Only the current file owner or a Full Access user can change the document owner" });
            if (!string.IsNullOrWhiteSpace(req.Status) && !string.Equals(req.Status.Trim(), document.Status, StringComparison.OrdinalIgnoreCase))
                return Conflict(new { success = false, error = "Document status is controlled by Document Workflow and cannot be changed through metadata editing." });
            if (req.DocumentOrigin != null && req.DocumentOrigin is not ("Internal" or "External"))
                return BadRequest(new { success = false, error = "Document origin must be Internal or External." });

            var previousTitle = document.Title;
            var previousStatus = document.Status;
            var previousDescription = document.Description;
            var previousTags = document.Tags;
            var previousDepartment = document.Department;
            var previousCategory = document.Category;
            var previousOrigin = document.DocumentOrigin;
            var previousOwnerId = document.OwnerId;
            var wasDirectRelease = DirectDocumentRelease.Applies(previousCategory, previousOrigin);
            string? previousVersionLabel = null, newVersionLabel = null, previousFileName = null, newFileNameValue = null;

            if (!string.IsNullOrWhiteSpace(req.Title))
                document.Title = req.Title.Trim();

            if (req.Description != null)
                document.Description = string.IsNullOrWhiteSpace(req.Description) ? null : req.Description.Trim();

            if (req.Tags != null)
                document.Tags = req.Tags.Where(t => !string.IsNullOrWhiteSpace(t)).Select(t => t.Trim()).ToArray();

            if (req.Department != null)
                document.Department = string.IsNullOrWhiteSpace(req.Department) ? null : req.Department.Trim();

            if (req.Category != null)
                document.Category = string.IsNullOrWhiteSpace(req.Category) ? null : req.Category.Trim();
            if (req.DocumentOrigin != null)
                document.DocumentOrigin = req.DocumentOrigin;
            var directRelease = DirectDocumentRelease.Applies(document.Category, document.DocumentOrigin);
            var releaseDraft = directRelease && document.Status == "draft" && (req.Category != null || req.DocumentOrigin != null);
            if ((wasDirectRelease != directRelease || releaseDraft) && await context.ApprovalDocuments.AnyAsync(ad =>
                ad.DocumentId == id && (ad.Status == "pending" || ad.Status == "correction_requested")))
                return Conflict(new { success = false, error = "Complete the active workflow before changing this document's release requirements." });

            if (req.OwnerId.HasValue)
            {
                var ownerExists = await context.Users.AnyAsync(u => u.UserId == req.OwnerId && u.IsActive);
                if (!ownerExists)
                    return BadRequest(new { success = false, error = "Owner not found" });
                document.OwnerId = req.OwnerId.Value;
            }

            // VersionLabel and FileName both live on the current version row, not the
            // document itself. Renaming only touches this metadata column — the actual
            // MinIO object is addressed by the immutable S3ObjectKey (set once at
            // upload), so a rename never needs to move/re-key the stored file.
            if ((req.VersionLabel != null || req.FileName != null) && document.CurrentVersionId.HasValue)
            {
                var currentVersion = await context.DocumentVersions.FirstOrDefaultAsync(v => v.VersionId == document.CurrentVersionId);
                if (currentVersion != null)
                {
                    previousVersionLabel = currentVersion.VersionLabel;
                    previousFileName = currentVersion.FileName;

                    if (req.VersionLabel != null)
                        currentVersion.VersionLabel = string.IsNullOrWhiteSpace(req.VersionLabel) ? null : req.VersionLabel.Trim();

                    if (!string.IsNullOrWhiteSpace(req.FileName))
                    {
                        var trimmedFileName = req.FileName.Trim();
                        if (trimmedFileName.IndexOfAny(['/', '\\', ':', '*', '?', '"', '<', '>', '|']) >= 0)
                            return BadRequest(new { success = false, error = "File name contains invalid characters" });
                        currentVersion.FileName = trimmedFileName;
                    }

                    currentVersion.UpdatedAt = DateTime.UtcNow;
                    newVersionLabel = currentVersion.VersionLabel;
                    newFileNameValue = currentVersion.FileName;
                }
            }

            if ((wasDirectRelease != directRelease || releaseDraft) && document.CurrentVersionId.HasValue)
            {
                var version = await context.DocumentVersions.FirstOrDefaultAsync(v => v.VersionId == document.CurrentVersionId.Value);
                if (version != null && releaseDraft)
                {
                    if (version.IsCheckedOut)
                        return Conflict(new { success = false, error = "Check in the current file before changing its release requirements." });
                    document.Status = version.Status = "released";
                    version.ApprovedAt = version.UpdatedAt = DateTime.UtcNow;
                }
                else if (version != null && document.Status == "released" && !directRelease && version.ApprovedById == null)
                {
                    document.Status = version.Status = "draft";
                    version.ApprovedAt = null;
                    version.UpdatedAt = DateTime.UtcNow;
                }
            }
            document.UpdatedAt = DateTime.UtcNow;

            context.Documents.Update(document);

            // Owner is logged by name, not a bare GUID, so the audit entry
            // reads clearly without needing a separate user lookup.
            string? previousOwnerName = null, newOwnerName = null;
            if (previousOwnerId != document.OwnerId)
            {
                var ownerNames = await context.Users.AsNoTracking()
                    .Where(u => u.UserId == previousOwnerId || u.UserId == document.OwnerId)
                    .ToDictionaryAsync(u => u.UserId, u => u.FullName);
                previousOwnerName = ownerNames.GetValueOrDefault(previousOwnerId, previousOwnerId.ToString());
                newOwnerName = ownerNames.GetValueOrDefault(document.OwnerId, document.OwnerId.ToString());
            }

            var changes = AuditService.BuildChanges(
                ("Title", previousTitle, document.Title),
                ("Status", previousStatus, document.Status),
                ("Description", previousDescription, document.Description),
                ("Tags", previousTags, document.Tags),
                ("Department", previousDepartment, document.Department),
                ("Category", previousCategory, document.Category),
                ("Document Origin", previousOrigin, document.DocumentOrigin),
                ("Owner", previousOwnerName, newOwnerName),
                ("Version", previousVersionLabel, newVersionLabel),
                ("FileName", previousFileName, newFileNameValue));
            var folderPath = await auditService.ResolveFolderPathAsync(document.FolderId);
            auditService.StageEntry(userId, DOCUMENT_UPDATED, new
            {
                document.DocumentId,
                FilePath = $"{folderPath} / {document.Title}",
                Changes = changes,
            });
            await context.SaveChangesAsync();

            logger.LogInformation("Updated document {DocumentId}", id);

            if (changes.Count > 0)
                await notificationService.NotifyAsync(document.OwnerId, userId, "Your document was edited", $"\"{document.Title}\" was updated.", document.DocumentId);

            return Ok(new
            {
                success = true,
                data = new
                {
                    document.DocumentId,
                    document.Title,
                    document.Status,
                    document.Description,
                    document.Tags,
                    document.Department,
                    document.Category,
                    document.DocumentOrigin,
                    document.OwnerId,
                    versionLabel = req.VersionLabel,
                    fileName = req.FileName,
                    document.UpdatedAt
                }
            });
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error updating document {DocumentId}", id);
            return StatusCode(500, new { success = false, error = ex.Message });
        }
    }

    // POST /api/documents/{id}/move — move a document into a different folder.
    // The Document Library's Move/Cut action previously only mutated local
    // React state and never called any backend endpoint at all — the move
    // looked like it worked, but reloading the page (or any other user's own
    // session) still showed the document in its original folder, since
    // nothing was ever persisted. Needs both Cut permission on the source
    // folder (adminBaseline, same as the FileCut flag already resolved for
    // the UI's own Move button) and Upload/Write permission on the
    // destination (same check CreateDocument already uses).
    // A copy is a new workflow object: it never inherits the source Doc ID,
    // approval rows, checkout state, or workflow status.
    [HttpPost("{id}/copy")]
    public async Task<ActionResult<object>> CopyDocument(Guid id, [FromBody] CopyDocumentRequest req)
    {
        string? copiedObjectKey = null;
        var copyPersisted = false;
        try
        {
            var source = await context.Documents.AsNoTracking().FirstOrDefaultAsync(d => d.DocumentId == id);
            if (source == null) return NotFound(new { success = false, error = "Document not found" });
            var sourceVersion = source.CurrentVersionId.HasValue
                ? await context.DocumentVersions.AsNoTracking().FirstOrDefaultAsync(v => v.VersionId == source.CurrentVersionId.Value)
                : null;
            if (sourceVersion == null) return BadRequest(new { success = false, error = "The document has no current file version to copy" });
            if (!await context.Folders.AnyAsync(f => f.FolderId == req.DestinationFolderId))
                return BadRequest(new { success = false, error = "Destination folder not found" });

            var userId = GetCurrentUserId();
            var sourceRole = await GetEffectiveRoleAsync(context, userId, source.FolderId);
            if (!await accessOverrideService.ResolveAsync(userId, id, source.FolderId, AccessOverrideActions.FileCopy, sourceRole == FolderRoles.Admin))
                return StatusCode(StatusCodes.Status403Forbidden, new { success = false, error = "Your role does not have permission to copy this document" });
            var destinationRole = await GetEffectiveRoleAsync(context, userId, req.DestinationFolderId);
            var destinationAllowsUpload = await HasRolePermissionAsync(context, destinationRole, rp => rp.Upload);
            if (!await accessOverrideService.ResolveAsync(userId, null, req.DestinationFolderId, AccessOverrideActions.Write, destinationAllowsUpload))
                return StatusCode(StatusCodes.Status403Forbidden, new { success = false, error = "Your role does not have Upload permission in the destination folder" });

            var existingNames = await context.Documents
                .Where(d => d.FolderId == req.DestinationFolderId && d.CurrentVersionId.HasValue)
                .Join(context.DocumentVersions, d => d.CurrentVersionId, v => (Guid?)v.VersionId, (_, v) => v.FileName)
                .ToListAsync();
            var extension = Path.GetExtension(sourceVersion.FileName);
            var baseName = Path.GetFileNameWithoutExtension(sourceVersion.FileName);
            var copiedFileName = $"{baseName} Copy{extension}";
            var suffix = 2;
            while (existingNames.Contains(copiedFileName, StringComparer.OrdinalIgnoreCase))
                copiedFileName = $"{baseName} Copy {suffix++}{extension}";

            var now = DateTime.UtcNow;
            var releaseOnCopy = DirectDocumentRelease.Applies(source.Category, source.DocumentOrigin);
            var copiedDocument = new DmsDocument
            {
                DocumentId = Guid.NewGuid(), FolderId = req.DestinationFolderId,
                Title = $"{source.Title} Copy", TrackingCode = null, OriginalDocumentId = null,
                Status = releaseOnCopy ? "released" : "draft", Description = source.Description, Tags = [.. source.Tags],
                Department = source.Department, Category = source.Category, DocumentOrigin = source.DocumentOrigin, OwnerId = source.OwnerId,
                CreatedAt = now, UpdatedAt = now,
            };
            var copiedVersion = new DmsDocumentVersion
            {
                VersionId = Guid.NewGuid(), DocumentId = copiedDocument.DocumentId,
                VersionNumber = "1.0", VersionLabel = sourceVersion.VersionLabel,
                FileName = copiedFileName, FileSizeBytes = sourceVersion.FileSizeBytes,
                MimeType = DownloadContentType(sourceVersion.FileName), Sha256Hash = sourceVersion.Sha256Hash,
                Status = copiedDocument.Status, ApprovedAt = releaseOnCopy ? now : null, MajorVersion = 1, MinorVersion = 0,
                CreatedAt = now, UpdatedAt = now,
            };
            copiedObjectKey = $"documents/{copiedDocument.DocumentId}/{copiedVersion.VersionId}/{copiedFileName}";
            await using (var sourceStream = await minioService.DownloadAsync(sourceVersion.S3ObjectKey))
                await minioService.UploadAsync(copiedObjectKey, sourceStream, DownloadContentType(sourceVersion.FileName));
            copiedVersion.S3ObjectKey = copiedObjectKey;
            await using (var transaction = await context.Database.BeginTransactionAsync())
            {
                context.Documents.Add(copiedDocument);
                await context.SaveChangesAsync();
                context.DocumentVersions.Add(copiedVersion);
                await context.SaveChangesAsync();
                copiedDocument.CurrentVersionId = copiedVersion.VersionId;
                await context.SaveChangesAsync();
                await transaction.CommitAsync();
            }
            copyPersisted = true;

            await auditService.LogAsync(userId, DOCUMENT_CREATED, new
            {
                copiedDocument.DocumentId, CopiedFromDocumentId = source.DocumentId,
                copiedDocument.FolderId, copiedVersion.FileName,
                copiedDocument.Status, DocIdCleared = true,
            });
            return Ok(new { success = true, data = new { copiedDocument.DocumentId, copiedDocument.FolderId, copiedVersion.FileName, copiedDocument.Status, copiedDocument.TrackingCode } });
        }
        catch (Exception ex)
        {
            if (copiedObjectKey != null && !copyPersisted)
            {
                try { await minioService.DeleteAsync(copiedObjectKey); } catch { }
            }
            logger.LogError(ex, "Error copying document {DocumentId}", id);
            return StatusCode(500, new { success = false, error = "Failed to copy document" });
        }
    }

    [HttpPost("{id}/move")]
    public async Task<ActionResult<object>> MoveDocument(Guid id, [FromBody] MoveDocumentRequest req)
    {
        try
        {
            var document = await context.Documents.FirstOrDefaultAsync(d => d.DocumentId == id);
            if (document == null)
                return NotFound(new { success = false, error = "Document not found" });

            if (document.FolderId == req.DestinationFolderId)
                return BadRequest(new { success = false, error = "The document is already in this folder" });

            if (await context.ApprovalDocuments.AnyAsync(ad => ad.DocumentId == id && (ad.Status == "pending" || ad.Status == "correction_requested")))
                return Conflict(new { success = false, error = "Complete the document workflow before moving this document to another folder." });

            var destinationExists = await context.Folders.AnyAsync(f => f.FolderId == req.DestinationFolderId);
            if (!destinationExists)
                return BadRequest(new { success = false, error = "Destination folder not found" });

            var userId = GetCurrentUserId();

            var sourceEffectiveRole = await GetEffectiveRoleAsync(context, userId, document.FolderId);
            var sourceAdminBaseline = sourceEffectiveRole == FolderRoles.Admin;
            if (!await accessOverrideService.ResolveAsync(userId, id, document.FolderId, AccessOverrideActions.FileCut, sourceAdminBaseline))
                return StatusCode(StatusCodes.Status403Forbidden, new { success = false, error = "Your role does not have permission to move this document out of its current folder" });

            var destinationEffectiveRole = await GetEffectiveRoleAsync(context, userId, req.DestinationFolderId);
            var destinationRoleAllowsUpload = await HasRolePermissionAsync(context, destinationEffectiveRole, rp => rp.Upload);
            if (!await accessOverrideService.ResolveAsync(userId, null, req.DestinationFolderId, AccessOverrideActions.Write, destinationRoleAllowsUpload))
                return StatusCode(StatusCodes.Status403Forbidden, new { success = false, error = "Your role does not have Upload permission in the destination folder" });

            var previousFolderId = document.FolderId;
            document.FolderId = req.DestinationFolderId;
            document.UpdatedAt = DateTime.UtcNow;
            await context.SaveChangesAsync();

            await auditService.LogAsync(userId, DOCUMENT_MOVED, new
            {
                document.DocumentId,
                previousFolderId,
                newFolderId = req.DestinationFolderId,
            });

            logger.LogInformation("Moved document {DocumentId} from folder {PreviousFolderId} to {NewFolderId}", id, previousFolderId, req.DestinationFolderId);

            return Ok(new { success = true, data = new { document.DocumentId, document.FolderId, document.UpdatedAt } });
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error moving document {DocumentId}", id);
            return StatusCode(500, new { success = false, error = ex.Message });
        }
    }

    // DELETE /api/documents/{id} — delete a document
    [HttpDelete("{id}")]
    public async Task<ActionResult<object>> DeleteDocument(Guid id)
    {
        try
        {
            var (status, error) = await DeleteDocumentInternalAsync(id, GetCurrentUserId());
            if (status == DocumentDeleteStatus.NotFound)
                return NotFound(new { success = false, error });

            return Ok(new { success = true, message = "Document deleted successfully" });
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error deleting document {DocumentId}", id);
            return StatusCode(500, new { success = false, error = ex.Message });
        }
    }

    // Shared by the single-document delete endpoint and BulkDeleteDocuments so the
    // two paths can't silently drift (e.g. one forgetting the MinIO/version cleanup).
    private async Task<(DocumentDeleteStatus Status, string? Error)> DeleteDocumentInternalAsync(Guid id, Guid actorUserId)
    {
        var document = await context.Documents.FirstOrDefaultAsync(d => d.DocumentId == id);
        if (document == null)
            return (DocumentDeleteStatus.NotFound, "Document not found");

        var deletedAt = DateTime.UtcNow;
        document.DeletedAt = deletedAt;
        document.DeletedById = actorUserId;
        document.DeletionBatchId = Guid.NewGuid();
        document.UpdatedAt = deletedAt;
        await context.SaveChangesAsync();

        await auditService.LogAsync(actorUserId, DOCUMENT_DELETED, new
        {
            document.DocumentId, document.Title, document.FolderId,
            document.DeletionBatchId, DeletedAt = deletedAt, Recoverable = true
        });

        logger.LogInformation("Moved document {DocumentId} to the recycle bin", id);
        return (DocumentDeleteStatus.Deleted, null);
    }

    // POST /api/documents/{id}/versions/{versionId}/checkout — lock the version for editing.
    // Body is optional — the "Download for Editing" button checks a document out
    // with no reason given, so an empty/absent body must not 400.
    [HttpPost("{id}/versions/{versionId}/checkout")]
    public async Task<ActionResult<object>> CheckoutVersion(Guid id, Guid versionId, [FromBody] CheckoutRequest? req = null)
    {
        try
        {
            var userId = GetCurrentUserId();
            var result = await checkoutService.CheckoutAsync(id, versionId, userId, req?.Reason);

            if (!result.Success)
            {
                return result.Error switch
                {
                    "NotFound" => NotFound(new { success = false, error = result.Message }),
                    "AlreadyCheckedOut" => BadRequest(new { success = false, error = result.Message }),
                    "Invalid" => BadRequest(new { success = false, error = result.Message }),
                    "Forbidden" => StatusCode(403, new { success = false, error = result.Message }),
                    _ => StatusCode(500, new { success = false, error = result.Message })
                };
            }

            if (result.NewCheckout)
                await notificationService.NotifyDocumentOwnerAsync(id, userId, "Your document was locked for editing", "Someone checked it out for editing.");

            return Ok(new { success = true, data = result.Data });
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error checking out version {VersionId}", versionId);
            return StatusCode(500, new { success = false, error = ex.Message });
        }
    }

    // DELETE /api/documents/{id}/versions/{versionId}/checkout — release the version
    [HttpDelete("{id}/versions/{versionId}/checkout")]
    public async Task<ActionResult<object>> CheckinVersion(Guid id, Guid versionId)
    {
        try
        {
            var userId = GetCurrentUserId();
            var result = await checkoutService.CheckinAsync(id, versionId, userId);

            if (!result.Success)
            {
                return result.Error switch
                {
                    "NotFound" => NotFound(new { success = false, error = result.Message }),
                    "Invalid" => BadRequest(new { success = false, error = result.Message }),
                    "Forbidden" => StatusCode(403, new { success = false, error = result.Message }),
                    _ => StatusCode(500, new { success = false, error = result.Message })
                };
            }

            await notificationService.NotifyDocumentOwnerAsync(id, userId, "Your document was unlocked", "The editing lock was released.");

            return Ok(new { success = true, data = result.Data });
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error checking in version {VersionId}", versionId);
            return StatusCode(500, new { success = false, error = ex.Message });
        }
    }

    // POST /api/documents/{id}/versions/{versionId}/force-unlock — unlock
    // someone else's checkout. Gated by AdminForceUnlock via RBACMiddleware
    // (path-based special case, same pattern as /submit).
    [HttpPost("{id}/versions/{versionId}/force-unlock")]
    public async Task<ActionResult<object>> ForceUnlockVersion(Guid id, Guid versionId)
    {
        try
        {
            var userId = GetCurrentUserId();
            var result = await checkoutService.ForceUnlockAsync(id, versionId, userId);

            if (!result.Success)
            {
                return result.Error switch
                {
                    "NotFound" => NotFound(new { success = false, error = result.Message }),
                    "Invalid" => BadRequest(new { success = false, error = result.Message }),
                    _ => StatusCode(500, new { success = false, error = result.Message })
                };
            }

            await notificationService.NotifyDocumentOwnerAsync(id, userId, "Your document was unlocked", "An administrator force-unlocked it.");

            return Ok(new { success = true, data = result.Data });
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error force-unlocking version {VersionId}", versionId);
            return StatusCode(500, new { success = false, error = ex.Message });
        }
    }

    // GET /api/documents/{id}/versions/{versionId}/checkout — lock status
    [HttpGet("{id}/versions/{versionId}/checkout")]
    public async Task<ActionResult<object>> GetCheckoutStatus(Guid id, Guid versionId)
    {
        try
        {
            var status = await checkoutService.GetCheckoutStatusAsync(id, versionId);

            if (status == null)
                return NotFound(new { success = false, error = "Version not found" });

            logger.LogInformation("Retrieved checkout status for version {VersionId}", versionId);

            return Ok(new { success = true, data = status });
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error getting checkout status for version {VersionId}", versionId);
            return StatusCode(500, new { success = false, error = ex.Message });
        }
    }

    // POST /api/documents/{id}/submit — submit the document for approval
    [HttpPost("{id}/submit")]
    public async Task<ActionResult<object>> SubmitForApproval(Guid id, [FromBody] SubmitRequest req)
    {
        try
        {
            if (req.VersionId == Guid.Empty)
                return BadRequest(new { success = false, error = "VersionId is required" });

            var userId = GetCurrentUserId();
            var result = await approvalService.SubmitForApprovalAsync(id, req.VersionId, userId, req.Comment);

            if (!result.Success)
            {
                return result.Error switch
                {
                    "NotFound" => NotFound(new { success = false, error = result.Message }),
                    "Invalid" => BadRequest(new { success = false, error = result.Message }),
                    _ => StatusCode(500, new { success = false, error = result.Message })
                };
            }

            return Ok(new { success = true, data = result.Data });
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error submitting document {DocumentId} for approval", id);
            return StatusCode(500, new { success = false, error = ex.Message });
        }
    }

    // POST /api/documents/{id}/approve — manager approval
    [HttpPost("{id}/approve")]
    public async Task<ActionResult<object>> ApproveDocument(Guid id, [FromBody] ApproveRequest req)
    {
        try
        {
            if (req.VersionId == Guid.Empty)
                return BadRequest(new { success = false, error = "VersionId is required" });

            var userId = GetCurrentUserId();
            var result = await approvalService.ApproveAsync(id, req.VersionId, userId, req.Comment);

            if (!result.Success)
            {
                return result.Error switch
                {
                    "NotFound" => NotFound(new { success = false, error = result.Message }),
                    "Invalid" => BadRequest(new { success = false, error = result.Message }),
                    _ => StatusCode(500, new { success = false, error = result.Message })
                };
            }

            return Ok(new { success = true, data = result.Data });
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error approving document {DocumentId}", id);
            return StatusCode(500, new { success = false, error = ex.Message });
        }
    }

    // POST /api/documents/{id}/reject — manager rejection
    [HttpPost("{id}/reject")]
    public async Task<ActionResult<object>> RejectDocument(Guid id, [FromBody] RejectRequest req)
    {
        try
        {
            if (req.VersionId == Guid.Empty)
                return BadRequest(new { success = false, error = "VersionId is required" });

            if (string.IsNullOrWhiteSpace(req.Reason))
                return BadRequest(new { success = false, error = "Rejection reason is required" });

            var userId = GetCurrentUserId();
            var result = await approvalService.RejectAsync(id, req.VersionId, userId, req.Reason);

            if (!result.Success)
            {
                return result.Error switch
                {
                    "NotFound" => NotFound(new { success = false, error = result.Message }),
                    "Invalid" => BadRequest(new { success = false, error = result.Message }),
                    _ => StatusCode(500, new { success = false, error = result.Message })
                };
            }

            return Ok(new { success = true, data = result.Data });
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error rejecting document {DocumentId}", id);
            return StatusCode(500, new { success = false, error = ex.Message });
        }
    }

    // GET /api/documents/{id}/approval-status — approval status
    [HttpGet("{id}/approval-status")]
    public async Task<ActionResult<object>> GetApprovalStatus(Guid id, [FromQuery] Guid? versionId)
    {
        try
        {
            if (!versionId.HasValue || versionId == Guid.Empty)
                return BadRequest(new { success = false, error = "VersionId is required" });

            var status = await approvalService.GetApprovalStatusAsync(id, versionId.Value);

            if (status == null)
                return NotFound(new { success = false, error = "Version not found" });

            return Ok(new { success = true, data = status });
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error getting approval status for document {DocumentId}", id);
            return StatusCode(500, new { success = false, error = ex.Message });
        }
    }

    // GET /api/documents/pending-approvals — pending queue
    [HttpGet("pending-approvals/list")]
    public async Task<ActionResult<object>> GetPendingApprovals(
        [FromQuery] Guid? folderId,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 100,
        [FromQuery] int? limit = null)
    {
        try
        {
            page = Math.Max(1, page);
            pageSize = Math.Clamp(limit ?? pageSize, 1, 200);
            var userId = GetCurrentUserId();
            var role = await GetPageAccessRoleAsync(context, userId);
            if (role?.CanViewApprovals != true) return StatusCode(StatusCodes.Status403Forbidden);
            var result = await approvalService.GetPendingApprovalsAsync(userId, role, accessOverrideService, folderId, page, pageSize);

            return Ok(new
            {
                success = true,
                data = result.Items,
                count = result.TotalCount,
                totalCount = result.TotalCount,
                page,
                pageSize,
                totalPages = Math.Max(1, (int)Math.Ceiling(result.TotalCount / (double)pageSize))
            });
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error getting pending approvals");
            return StatusCode(500, new { success = false, error = ex.Message });
        }
    }

    // POST /api/documents/bulk-approve — approve multiple documents in one batch
    private async Task<bool> CanManageBulkActionsAsync(Guid userId) =>
        (await GetPageAccessRoleAsync(context, userId))?.CanManageBulkActions == true;

    // The legacy library bulk Approve/Reject endpoints update the document and
    // version directly through ApprovalService. Keep the newer per-document
    // workflow rows synchronized as well, otherwise a released document remains
    // visible forever in the QA queue as a stale pending item.
    private async Task SynchronizeBulkWorkflowAsync(Guid documentId, Guid versionId, bool approved, string? notes)
    {
        var rows = await context.ApprovalDocuments
            .Where(ad => ad.DocumentId == documentId
                && ad.VersionId == versionId
                && (ad.Status == "pending" || ad.Status == "correction_requested"))
            .ToListAsync();
        if (rows.Count == 0) return;

        var now = DateTime.UtcNow;
        foreach (var row in rows)
        {
            row.CurrentStage = approved ? "released" : "rejected";
            row.Status = approved ? "approved" : "rejected";
            row.UpdatedAt = now;
            if (approved) row.ReleaseNotes = notes?.Trim();
            else row.ManagerNotes = notes?.Trim();
        }

        await context.SaveChangesAsync();

        // A batch is terminal only once every one of its per-document rows is
        // terminal. This keeps its summary record truthful without advancing or
        // rejecting unrelated sibling documents still under review.
        foreach (var approvalId in rows.Select(row => row.ApprovalId).Distinct())
        {
            var states = await context.ApprovalDocuments
                .Where(ad => ad.ApprovalId == approvalId)
                .Select(ad => ad.Status)
                .ToListAsync();
            if (states.Any(status => status is "pending" or "correction_requested")) continue;

            var approval = await context.Approvals.FirstOrDefaultAsync(a => a.ApprovalId == approvalId);
            if (approval == null) continue;
            var fullyApproved = states.All(status => status == "approved");
            approval.CurrentStage = fullyApproved ? "released" : "rejected";
            approval.Status = fullyApproved ? "approved" : "rejected";
        }

        await context.SaveChangesAsync();
    }

    [HttpPost("bulk-approve")]
    public async Task<ActionResult<object>> BulkApproveDocuments([FromBody] BulkApproveRequest req)
    {
        if (req.DocumentIds is not { Count: > 0 })
            return BadRequest(new { success = false, error = "documentIds is required" });

        var userId = GetCurrentUserId();
        if (!await CanManageBulkActionsAsync(userId))
            return StatusCode(StatusCodes.Status403Forbidden, new { success = false, error = "Your role cannot manage bulk actions" });
        var succeeded = new List<Guid>();
        var failed = new List<object>();

        foreach (var documentId in req.DocumentIds.Distinct())
        {
            if (await context.ApprovalDocuments.AnyAsync(ad => ad.DocumentId == documentId && ad.CurrentStage == "vp_approval" && (ad.Status == "pending" || ad.Status == "correction_requested")))
            {
                failed.Add(new { documentId, error = "This document requires its assigned VP reviewer's decision in Document Workflow." });
                continue;
            }
            var document = await context.Documents.AsNoTracking().FirstOrDefaultAsync(d => d.DocumentId == documentId);
            if (document?.CurrentVersionId == null)
            {
                failed.Add(new { documentId, error = "Document has no uploaded version" });
                continue;
            }

            var result = await approvalService.ApproveAsync(documentId, document.CurrentVersionId.Value, userId, req.Comments);
            if (result.Success)
            {
                await SynchronizeBulkWorkflowAsync(documentId, document.CurrentVersionId.Value, approved: true, req.Comments);
                succeeded.Add(documentId);
            }
            else failed.Add(new { documentId, error = result.Message });
        }

        logger.LogInformation("Bulk approve: {Succeeded} succeeded, {Failed} failed", succeeded.Count, failed.Count);
        return Ok(new { success = true, data = new { succeeded, failed } });
    }

    // POST /api/documents/bulk-reject — reject multiple documents in one batch
    [HttpPost("bulk-reject")]
    public async Task<ActionResult<object>> BulkRejectDocuments([FromBody] BulkRejectRequest req)
    {
        if (req.DocumentIds is not { Count: > 0 })
            return BadRequest(new { success = false, error = "documentIds is required" });
        if (string.IsNullOrWhiteSpace(req.Reason))
            return BadRequest(new { success = false, error = "Rejection reason is required" });

        var userId = GetCurrentUserId();
        if (!await CanManageBulkActionsAsync(userId))
            return StatusCode(StatusCodes.Status403Forbidden, new { success = false, error = "Your role cannot manage bulk actions" });
        var succeeded = new List<Guid>();
        var failed = new List<object>();

        foreach (var documentId in req.DocumentIds.Distinct())
        {
            var document = await context.Documents.AsNoTracking().FirstOrDefaultAsync(d => d.DocumentId == documentId);
            if (document?.CurrentVersionId == null)
            {
                failed.Add(new { documentId, error = "Document has no uploaded version" });
                continue;
            }

            var result = await approvalService.RejectAsync(documentId, document.CurrentVersionId.Value, userId, req.Reason);
            if (result.Success)
            {
                await SynchronizeBulkWorkflowAsync(documentId, document.CurrentVersionId.Value, approved: false, req.Reason);
                succeeded.Add(documentId);
            }
            else failed.Add(new { documentId, error = result.Message });
        }

        logger.LogInformation("Bulk reject: {Succeeded} succeeded, {Failed} failed", succeeded.Count, failed.Count);
        return Ok(new { success = true, data = new { succeeded, failed } });
    }

    // POST /api/documents/bulk-delete — delete multiple documents in one batch
    [HttpPost("bulk-delete")]
    public async Task<ActionResult<object>> BulkDeleteDocuments([FromBody] BulkDeleteRequest req)
    {
        if (req.DocumentIds is not { Count: > 0 })
            return BadRequest(new { success = false, error = "documentIds is required" });

        var userId = GetCurrentUserId();
        if (!await CanManageBulkActionsAsync(userId))
            return StatusCode(StatusCodes.Status403Forbidden, new { success = false, error = "Your role cannot manage bulk actions" });
        var succeeded = new List<Guid>();
        var failed = new List<object>();

        // Bulk delete has no per-document ID in this endpoint's own path for
        // RBACMiddleware to gate (unlike the single-document DELETE
        // endpoint), so the same DeleteFile role check + FileDelete override
        // this action maps to elsewhere is applied explicitly here per item.
        foreach (var documentId in req.DocumentIds.Distinct())
        {
            var document = await context.Documents.AsNoTracking().FirstOrDefaultAsync(d => d.DocumentId == documentId);
            if (document == null)
            {
                failed.Add(new { documentId, error = "Document not found" });
                continue;
            }

            var effectiveRole = await GetEffectiveRoleAsync(context, userId, document.FolderId);
            var roleAllows = await HasRolePermissionAsync(context, effectiveRole, rp => rp.DeleteFile);
            var allowed = await accessOverrideService.ResolveAsync(userId, documentId, document.FolderId, AccessOverrideActions.FileDelete, roleAllows);
            if (!allowed)
            {
                failed.Add(new { documentId, error = "You don't have permission to delete this document" });
                continue;
            }

            var (status, error) = await DeleteDocumentInternalAsync(documentId, userId);
            if (status == DocumentDeleteStatus.Deleted) succeeded.Add(documentId);
            else failed.Add(new { documentId, error });
        }

        logger.LogInformation("Bulk delete: {Succeeded} succeeded, {Failed} failed", succeeded.Count, failed.Count);
        return Ok(new { success = true, data = new { succeeded, failed } });
    }

    // POST /api/documents/bulk-download — download multiple documents as a single zip file
    [HttpPost("bulk-download")]
    public async Task<ActionResult> BulkDownloadDocuments([FromBody] BulkDownloadRequest req)
    {
        if (req.DocumentIds is not { Count: > 0 })
            return BadRequest(new { success = false, error = "documentIds is required" });

        var userId = GetCurrentUserId();
        if (!await CanManageBulkActionsAsync(userId))
            return StatusCode(StatusCodes.Status403Forbidden, new { success = false, error = "Your role cannot manage bulk actions" });
        var documents = await context.Documents
            .Where(d => req.DocumentIds.Contains(d.DocumentId) && d.CurrentVersionId != null)
            .ToListAsync();

        // The global bulk flag authorizes use of the operation, not access to
        // arbitrary document IDs supplied by a caller. Retain the same real
        // per-document Download permission used by an individual download.
        var accessibleDocuments = new List<DmsDocument>();
        foreach (var document in documents)
        {
            var effectiveRole = await GetEffectiveRoleAsync(context, userId, document.FolderId);
            var roleAllows = await HasRolePermissionAsync(context, effectiveRole, rp => rp.DownloadReadOnly);
            if (await accessOverrideService.ResolveAsync(userId, document.DocumentId, document.FolderId, AccessOverrideActions.Download, roleAllows))
                accessibleDocuments.Add(document);
        }

        documents = accessibleDocuments;
        if (documents.Count == 0)
            return StatusCode(StatusCodes.Status403Forbidden, new { success = false, error = "You do not have permission to download the selected documents" });

        var versionIds = documents.Select(d => d.CurrentVersionId!.Value).ToList();
        var versions = await context.DocumentVersions
            .Where(v => versionIds.Contains(v.VersionId))
            .ToDictionaryAsync(v => v.VersionId);

        var memoryStream = new MemoryStream();
        using (var archive = new System.IO.Compression.ZipArchive(memoryStream, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
        {
            var usedNames = new HashSet<string>();
            foreach (var document in documents)
            {
                if (!versions.TryGetValue(document.CurrentVersionId!.Value, out var version) || string.IsNullOrEmpty(version.S3ObjectKey))
                    continue;

                // Guards against two documents sharing the same file name colliding inside the zip.
                var entryName = version.FileName;
                var suffix = 1;
                while (!usedNames.Add(entryName))
                    entryName = $"{Path.GetFileNameWithoutExtension(version.FileName)} ({++suffix}){Path.GetExtension(version.FileName)}";

                var entry = archive.CreateEntry(entryName, System.IO.Compression.CompressionLevel.Fastest);
                await using var entryStream = entry.Open();
                try
                {
                    await using var sourceStream = await minioService.DownloadAsync(version.S3ObjectKey);
                    await sourceStream.CopyToAsync(entryStream);
                }
                catch (Exception ex)
                {
                    logger.LogWarning(ex, "Skipping {ObjectKey} in bulk download — could not read from storage", version.S3ObjectKey);
                }
            }
        }

        await auditService.LogAsync(userId, DOCUMENT_DOWNLOADED, new
        {
            DocumentIds = documents.Select(d => d.DocumentId),
            Count = documents.Count,
            DownloadedAt = DateTime.UtcNow
        });

        memoryStream.Position = 0;
        return File(memoryStream, "application/zip", $"documents-{DateTime.UtcNow:yyyyMMdd-HHmmss}.zip");
    }
}

public record CreateDocumentRequest(string Title, Guid FolderId, Guid OwnerId, string? Description = null, string[]? Tags = null, string? Department = null, string? Category = null, string? OriginalDocumentId = null, Guid? AuditCycleId = null, string? DocumentOrigin = null);
public record UpdateDocumentRequest(string? Title = null, string? Status = null, string? Description = null, string[]? Tags = null, string? Department = null, string? Category = null, Guid? OwnerId = null, string? VersionLabel = null, string? FileName = null, string? DocumentOrigin = null);
public record CopyDocumentRequest(Guid DestinationFolderId);
public record MoveDocumentRequest(Guid DestinationFolderId);
public record CheckoutRequest(string? Reason = null);
public record SubmitRequest(Guid VersionId, string? Comment = null);
public record ApproveRequest(Guid VersionId, string? Comment = null);
public record RejectRequest(Guid VersionId, string Reason);
public record BulkApproveRequest(List<Guid> DocumentIds, string? Comments = null);
public record BulkRejectRequest(List<Guid> DocumentIds, string Reason);
public record BulkDeleteRequest(List<Guid> DocumentIds);
public record BulkDownloadRequest(List<Guid> DocumentIds);
public record ExtractDocIdRequest(string? Text, bool ReplaceExisting = false);
public record SetDocIdRequest(string OriginalDocumentId);
public sealed record LegacyMetadataField(string Name, string? Value);
public sealed record LegacyAssociatedFile(
    long LegacyContentVersionId,
    string OriginalFileName,
    int MajorVersion,
    int MinorVersion,
    string VersionLabel,
    DateTime? FileDate,
    long? FileSizeBytes,
    string FileStatus,
    bool IsAvailable,
    string? ViewUrl,
    string? DownloadUrl);
public sealed record LegacyContentTarget(string ObjectKey, string FileName);
