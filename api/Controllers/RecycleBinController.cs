using DMS.Api.Data;
using DMS.Api.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace DMS.Api.Controllers;

[ApiController]
[Route("api/recycle-bin")]
public class RecycleBinController(
    DmsContext context,
    AuditService auditService,
    MinioService minioService,
    IHttpClientFactory httpClientFactory,
    ILogger<RecycleBinController> logger) : BaseController
{
    private async Task<bool> IsFullAccessAsync(Guid userId) =>
        (await GetPageAccessRoleAsync(context, userId))?.BypassFolderPermissions == true;

    [HttpGet]
    public async Task<ActionResult<object>> ListDeletedItems()
    {
        var userId = GetCurrentUserId();
        if (!await IsFullAccessAsync(userId)) return StatusCode(403, new { success = false, error = "Full Access is required" });
        var allDeletedFolders = await context.Folders.IgnoreQueryFilters().AsNoTracking().Where(f => f.DeletedAt != null)
            .Select(f => new RecycleBinItem(f.FolderId, "folder", f.Name, f.DeletedAt!.Value, f.DeletedById, f.DeletionBatchId, f.ParentFolderId)).ToListAsync();
        var deletedFolderIds = allDeletedFolders.Select(f => f.Id).ToHashSet();
        var folders = allDeletedFolders.Where(f => !f.ParentFolderId.HasValue || !deletedFolderIds.Contains(f.ParentFolderId.Value)).ToList();
        var documents = await context.Documents.IgnoreQueryFilters().AsNoTracking().Where(d => d.DeletedAt != null)
            .Select(d => new RecycleBinItem(d.DocumentId, "file", d.Title, d.DeletedAt!.Value, d.DeletedById, d.DeletionBatchId, d.FolderId)).ToListAsync();
        documents = documents.Where(d => !d.ParentFolderId.HasValue || !deletedFolderIds.Contains(d.ParentFolderId.Value)).ToList();
        var items = folders.Concat(documents).OrderByDescending(i => i.DeletedAt).ToList();
        var deletedByIds = items.Where(i => i.DeletedById.HasValue).Select(i => i.DeletedById!.Value).Distinct().ToList();
        var names = await context.Users.AsNoTracking().Where(u => deletedByIds.Contains(u.UserId)).ToDictionaryAsync(u => u.UserId, u => u.FullName);
        var data = items.Select(i => new { i.Id, i.Type, i.Name, i.DeletedAt, deletedBy = i.DeletedById.HasValue ? names.GetValueOrDefault(i.DeletedById.Value) : null, i.DeletionBatchId, i.ParentFolderId });
        return Ok(new { success = true, data });
    }

    [HttpPost("folders/{id}/restore")]
    public async Task<ActionResult<object>> RestoreFolder(Guid id)
    {
        var userId = GetCurrentUserId();
        if (!await IsFullAccessAsync(userId)) return StatusCode(403, new { success = false, error = "Full Access is required" });
        var folder = await context.Folders.IgnoreQueryFilters().FirstOrDefaultAsync(f => f.FolderId == id && f.DeletedAt != null);
        if (folder == null) return NotFound(new { success = false, error = "Deleted folder not found" });
        if (folder.ParentFolderId.HasValue && !await context.Folders.AnyAsync(f => f.FolderId == folder.ParentFolderId.Value))
            return BadRequest(new { success = false, error = "Restore the parent folder first" });
        if (await context.Folders.AnyAsync(f => f.ParentFolderId == folder.ParentFolderId && f.Name.ToLower() == folder.Name.ToLower()))
            return Conflict(new { success = false, error = "An active folder with the same name already exists in this location" });
        var batchId = folder.DeletionBatchId;
        var folders = await context.Folders.IgnoreQueryFilters().Where(f => f.DeletionBatchId == batchId && f.DeletedAt != null).ToListAsync();
        var documents = await context.Documents.IgnoreQueryFilters().Where(d => d.DeletionBatchId == batchId && d.DeletedAt != null).ToListAsync();
        foreach (var item in folders) { item.DeletedAt = null; item.DeletedById = null; item.DeletionBatchId = null; }
        foreach (var item in documents) { item.DeletedAt = null; item.DeletedById = null; item.DeletionBatchId = null; }
        await context.SaveChangesAsync();
        await auditService.LogAsync(userId, AuditActions.FOLDER_RESTORED, new { folder.FolderId, folder.Name, RestoredFolders = folders.Count, RestoredDocuments = documents.Count });
        return Ok(new { success = true, message = "Folder tree restored" });
    }

    [HttpGet("documents/{id:guid}/evidence")]
    public async Task<ActionResult<object>> GetReferencingEvidence(Guid id)
    {
        var userId = GetCurrentUserId();
        if (!await IsFullAccessAsync(userId)) return StatusCode(403, new { success = false, error = "Full Access is required" });
        if (!await context.Documents.IgnoreQueryFilters().AnyAsync(d => d.DocumentId == id && d.DeletedAt != null))
            return NotFound(new { success = false, error = "Deleted document not found" });
        var data = await (from link in context.EvidenceLinks.AsNoTracking()
            join evidence in context.Documents.IgnoreQueryFilters().AsNoTracking() on link.EvidenceDocumentId equals evidence.DocumentId
            join cycle in context.AuditCycles.AsNoTracking() on link.AuditCycleId equals (Guid?)cycle.AuditCycleId into cycles
            from cycle in cycles.DefaultIfEmpty()
            where link.RelatedDocumentId == id
            orderby evidence.Title
            select new { evidence.DocumentId, evidence.Title, evidence.FolderId, evidence.DeletedAt, link.EvidenceLinkId, cycleName = cycle == null ? null : cycle.Name, link.ProgrammeYear }).ToListAsync();
        return Ok(new { success = true, data });
    }

    [HttpPost("documents/{id}/restore")]
    public async Task<ActionResult<object>> RestoreDocument(Guid id)
    {
        var userId = GetCurrentUserId();
        if (!await IsFullAccessAsync(userId)) return StatusCode(403, new { success = false, error = "Full Access is required" });
        var document = await context.Documents.IgnoreQueryFilters().FirstOrDefaultAsync(d => d.DocumentId == id && d.DeletedAt != null);
        if (document == null) return NotFound(new { success = false, error = "Deleted document not found" });
        if (!await context.Folders.AnyAsync(f => f.FolderId == document.FolderId))
            return BadRequest(new { success = false, error = "Restore the document's folder first" });
        document.DeletedAt = null; document.DeletedById = null; document.DeletionBatchId = null;
        await context.SaveChangesAsync();
        await auditService.LogAsync(userId, AuditActions.DOCUMENT_RESTORED, new { document.DocumentId, document.Title, document.FolderId });
        return Ok(new { success = true, message = "Document restored" });
    }

    [HttpPost("purge")]
    public async Task<ActionResult<object>> Purge([FromBody] PurgeRecycleBinRequest request)
    {
        var userId = GetCurrentUserId();
        if (!await IsFullAccessAsync(userId)) return StatusCode(403, new { success = false, error = "Full Access is required" });
        if (!request.EmptyAll && request.Items.Count == 0) return BadRequest(new { success = false, error = "Select at least one item" });

        var deletedFolders = await context.Folders.IgnoreQueryFilters().Where(f => f.DeletedAt != null).ToListAsync();
        var deletedDocuments = await context.Documents.IgnoreQueryFilters().Where(d => d.DeletedAt != null).ToListAsync();
        var selectedFolderIds = request.EmptyAll
            ? deletedFolders.Select(f => f.FolderId).ToHashSet()
            : request.Items.Where(i => i.Type == "folder").Select(i => i.Id).ToHashSet();
        var selectedBatchIds = deletedFolders.Where(f => selectedFolderIds.Contains(f.FolderId) && f.DeletionBatchId.HasValue)
            .Select(f => f.DeletionBatchId!.Value).ToHashSet();
        var foldersToDelete = request.EmptyAll
            ? deletedFolders
            : deletedFolders.Where(f => selectedFolderIds.Contains(f.FolderId) || (f.DeletionBatchId.HasValue && selectedBatchIds.Contains(f.DeletionBatchId.Value))).ToList();
        var folderIdsToDelete = foldersToDelete.Select(f => f.FolderId).ToHashSet();
        var selectedDocumentIds = request.EmptyAll
            ? deletedDocuments.Select(d => d.DocumentId).ToHashSet()
            : request.Items.Where(i => i.Type == "file").Select(i => i.Id).ToHashSet();
        var documentsToDelete = deletedDocuments.Where(d => selectedDocumentIds.Contains(d.DocumentId) || folderIdsToDelete.Contains(d.FolderId)).ToList();
        if (foldersToDelete.Count == 0 && documentsToDelete.Count == 0) return NotFound(new { success = false, error = "No deleted items were found" });

        var documentIds = documentsToDelete.Select(d => d.DocumentId).ToHashSet();
        // Include previously deleted versions: the document cascade also removes
        // those rows, and their stored objects must not be left behind.
        var versions = await context.DocumentVersions.IgnoreQueryFilters().Where(v => documentIds.Contains(v.DocumentId)).ToListAsync();
        var versionIds = versions.Select(v => v.VersionId).ToHashSet();
        var storageKeys = versions.Where(v => !string.IsNullOrWhiteSpace(v.S3ObjectKey)).Select(v => v.S3ObjectKey).Distinct().ToList();
        var protectedVersionIds = (await context.OcrIndexes.AsNoTracking().Where(o => versionIds.Contains(o.VersionId)).Select(o => o.VersionId).ToListAsync())
            .Concat(await context.Esignatures.AsNoTracking().Where(e => versionIds.Contains(e.VersionId)).Select(e => e.VersionId).ToListAsync()).ToHashSet();
        if (protectedVersionIds.Count > 0)
        {
            var protectedDocumentIds = versions.Where(v => protectedVersionIds.Contains(v.VersionId)).Select(v => v.DocumentId).ToHashSet();
            var names = string.Join(", ", documentsToDelete.Where(d => protectedDocumentIds.Contains(d.DocumentId)).Select(d => d.Title).Distinct().Take(3));
            return Conflict(new { success = false, error = $"Protected OCR or electronic signature records prevent deletion of: {names}. No items were deleted; review these files with an administrator." });
        }
        // A surviving evidence record may depend on one of these documents or
        // versions. Keep that relationship intact and explain why the purge
        // cannot proceed instead of silently deleting another record's history.
        var dependentLinks = await (from link in context.EvidenceLinks.AsNoTracking()
            join evidence in context.Documents.IgnoreQueryFilters().AsNoTracking() on link.EvidenceDocumentId equals evidence.DocumentId
            where documentIds.Contains(link.RelatedDocumentId) && !documentIds.Contains(link.EvidenceDocumentId)
            select new { link.RelatedDocumentId, evidence.Title, evidence.DeletedAt }).ToListAsync();
        var dependentDocumentIds = dependentLinks.Select(l => l.RelatedDocumentId).ToHashSet();
        var dependentVersion = await context.EvidenceVersionCycleAssignments.AsNoTracking()
            .AnyAsync(a => versionIds.Contains(a.VersionId) && !documentIds.Contains(a.DocumentId));
        if (dependentDocumentIds.Count > 0 || dependentVersion)
        {
            var names = string.Join(", ", documentsToDelete.Where(d => dependentDocumentIds.Contains(d.DocumentId)).Select(d => d.Title).Distinct().Take(3));
            var detail = names.Length > 0 ? $" ({names})" : "";
            var evidenceNames = string.Join(", ", dependentLinks.Select(l => l.Title + (l.DeletedAt.HasValue ? " (in Recycle Bin)" : "")).Distinct().Take(5));
            var references = evidenceNames.Length > 0 ? $" Referencing evidence: {evidenceNames}." : "";
            return Conflict(new { success = false, error = $"A selected document{detail} is referenced by evidence outside this selection.{references} Restore it or review its evidence links before permanently deleting it. No items were deleted." });
        }

        // Folder cascades must never remove a document or child folder that was
        // not in the explicit deleted-item selection.
        var remainingFolder = await context.Folders.IgnoreQueryFilters().AnyAsync(f => f.ParentFolderId.HasValue && folderIdsToDelete.Contains(f.ParentFolderId.Value) && !folderIdsToDelete.Contains(f.FolderId));
        var remainingDocument = await context.Documents.IgnoreQueryFilters().AnyAsync(d => folderIdsToDelete.Contains(d.FolderId) && !documentIds.Contains(d.DocumentId));
        if (remainingFolder || remainingDocument)
            return Conflict(new { success = false, error = "A selected folder contains items outside this deletion. Review or restore the folder before trying again. No items were deleted." });

        try
        {
            await using var transaction = await context.Database.BeginTransactionAsync();
            foreach (var document in documentsToDelete) document.CurrentVersionId = null;
            await context.SaveChangesAsync();
            // Version-cycle assignments use RESTRICT on version_id. Remove only
            // assignments belonging to documents being purged, before versions.
            await context.EvidenceVersionCycleAssignments.Where(a => documentIds.Contains(a.DocumentId)).ExecuteDeleteAsync();
            // Remove links owned by purged evidence first, including links to
            // another document in the same selection (whose FK is RESTRICT).
            await context.EvidenceLinks.Where(l => documentIds.Contains(l.EvidenceDocumentId)).ExecuteDeleteAsync();
            var approvals = await context.Approvals
                .Where(a => a.Documents.Any() && a.Documents.All(ad => documentIds.Contains(ad.DocumentId)))
                .ToListAsync();
            context.Approvals.RemoveRange(approvals);
            context.DocumentVersions.RemoveRange(versions);
            context.Documents.RemoveRange(documentsToDelete);
            await context.SaveChangesAsync();
            context.Folders.RemoveRange(foldersToDelete.OrderByDescending(f => f.ParentFolderId.HasValue));
            await context.SaveChangesAsync();
            await transaction.CommitAsync();
        }
        catch (Exception ex) when (ex is DbUpdateException or PostgresException)
        {
            logger.LogError(ex, "Recycle bin database purge failed for {DocumentCount} documents and {FolderCount} folders", documentsToDelete.Count, foldersToDelete.Count);
            return Conflict(new { success = false, error = "The recycle bin could not be emptied because a database record is still linked to a selected item or the database schema needs updating. No items were deleted. Ask an administrator to check the API log." });
        }

        // Versions can share a stored object after a revert or copy. Preserve
        // every key still referenced by any surviving (including tombstoned) version.
        var sharedKeys = await context.DocumentVersions.IgnoreQueryFilters().AsNoTracking()
            .Where(v => storageKeys.Contains(v.S3ObjectKey)).Select(v => v.S3ObjectKey).Distinct().ToListAsync();
        var keysToDelete = storageKeys.Except(sharedKeys).ToList();
        var storageFailures = 0;
        foreach (var key in keysToDelete)
        {
            try { await minioService.DeleteAsync(key); }
            catch (Exception ex)
            {
                storageFailures++;
                logger.LogError(ex, "Recycle bin storage cleanup failed for object {ObjectKey}", key);
            }
        }
        var ocrClient = httpClientFactory.CreateClient("OcrRag");
        foreach (var documentId in documentIds)
        {
            try
            {
                using var response = await ocrClient.DeleteAsync($"api/documents/{documentId}");
                if (!response.IsSuccessStatusCode)
                    logger.LogWarning("OCR index cleanup returned {StatusCode} for document {DocumentId}", response.StatusCode, documentId);
            }
            catch (Exception ex)
            {
                // The database purge remains authoritative; stale OCR rows are
                // also excluded by the active-document filter in Search.
                logger.LogWarning(ex, "OCR index cleanup failed for document {DocumentId}", documentId);
            }
        }
        await auditService.LogAsync(userId, AuditActions.RECYCLE_BIN_PURGED, new { request.EmptyAll, FoldersDeleted = foldersToDelete.Count, DocumentsDeleted = documentsToDelete.Count, FilesDeleted = keysToDelete.Count - storageFailures, StorageFailures = storageFailures });
        var message = request.EmptyAll ? "Recycle Bin emptied permanently" : "Selected items deleted permanently";
        if (storageFailures > 0) message += $". {storageFailures} stored file(s) could not be removed; ask an administrator to check the API log.";
        return Ok(new { success = true, message });
    }

    private sealed record RecycleBinItem(Guid Id, string Type, string Name, DateTime DeletedAt, Guid? DeletedById, Guid? DeletionBatchId, Guid? ParentFolderId);
}

public sealed record PurgeRecycleBinItem(Guid Id, string Type);
public sealed record PurgeRecycleBinRequest(List<PurgeRecycleBinItem> Items, bool EmptyAll = false);
