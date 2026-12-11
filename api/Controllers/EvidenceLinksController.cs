using DMS.Api.Data;
using DMS.Api.Models;
using DMS.Api.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace DMS.Api.Controllers;

[ApiController]
[Route("api/evidence-links")]
public class EvidenceLinksController(DmsContext context, AccessOverrideService accessOverrideService, AuditService auditService) : BaseController
{
    [HttpGet("{documentId:guid}")]
    public async Task<ActionResult<object>> Get(Guid documentId)
    {
        var userId = GetCurrentUserId();
        var evidence = await context.Documents.AsNoTracking().FirstOrDefaultAsync(d => d.DocumentId == documentId);
        if (evidence == null || !await accessOverrideService.HasDocumentReadAccessAsync(userId, evidence.DocumentId, evidence.FolderId)) return Forbid();
        var rawLinks = await context.EvidenceLinks.AsNoTracking()
        .Where(link => link.EvidenceDocumentId == documentId)
        .Join(context.Documents.IgnoreQueryFilters().AsNoTracking(), link => link.RelatedDocumentId, document => document.DocumentId,
            (link, document) => new { link.EvidenceLinkId, link.ProgrammeYear, link.AuditCycleId, link.OwnerId, document.DocumentId, document.Title, document.FolderId, document.DeletedAt })
        .ToListAsync();
        var visibleLinks = new List<object>();
        foreach (var link in rawLinks)
            if (await accessOverrideService.HasDocumentReadAccessAsync(userId, link.DocumentId, link.FolderId)) visibleLinks.Add(link);
        return Ok(new { success = true, data = visibleLinks });
    }

    [HttpPost]
    public async Task<ActionResult<object>> Create([FromBody] CreateEvidenceLinkRequest request)
    {
        var ownerId = GetCurrentUserId();
        var evidence = await context.Documents.AsNoTracking().FirstOrDefaultAsync(d => d.DocumentId == request.EvidenceDocumentId);
        var related = await context.Documents.AsNoTracking().FirstOrDefaultAsync(d => d.DocumentId == request.RelatedDocumentId);
        if (evidence == null || related == null) return BadRequest(new { success = false, error = "Evidence and related document must exist" });
        if (!await accessOverrideService.HasDocumentReadAccessAsync(ownerId, evidence.DocumentId, evidence.FolderId) || !await accessOverrideService.HasDocumentReadAccessAsync(ownerId, related.DocumentId, related.FolderId)) return Forbid();
        var evidenceRole = await GetEffectiveRoleAsync(context, ownerId, evidence.FolderId);
        var pageRole = await GetPageAccessRoleAsync(context, ownerId);
        var editBaseline = evidenceRole is FolderRoles.Admin or FolderRoles.Manager || pageRole?.CanEditFiles == true;
        var mayEdit = await accessOverrideService.ResolveAsync(ownerId, evidence.DocumentId, evidence.FolderId, AccessOverrideActions.FileEdit, editBaseline);
        // Uploaders can assign the evidence they create even when their role
        // does not also grant the separate metadata-edit action.
        var uploadBaseline = await HasRolePermissionAsync(context, evidenceRole, p => p.Upload);
        var mayUpload = await accessOverrideService.ResolveAsync(ownerId, null, evidence.FolderId, AccessOverrideActions.Write, uploadBaseline);
        if (!mayEdit && !mayUpload) return Forbid();
        if (evidence.DocumentId == related.DocumentId) return BadRequest(new { success = false, error = "An evidence file cannot link to itself" });
        var folders = await context.Folders.AsNoTracking().Select(f => new { f.FolderId, f.ParentFolderId, f.Name }).ToListAsync();
        var byId = folders.ToDictionary(f => f.FolderId, f => (f.ParentFolderId, f.Name));
        if (!byId.TryGetValue(evidence.FolderId, out var evidenceFolder) || !string.Equals(evidenceFolder.Name, "Evidences", StringComparison.OrdinalIgnoreCase) || evidenceFolder.ParentFolderId != related.FolderId)
            return BadRequest(new { success = false, error = "Related documents must be in the direct parent process folder of the Evidences folder" });
        var standard = ResolveStandard(evidence.FolderId, byId);
        if (standard == null) return BadRequest(new { success = false, error = "Evidence must be stored in an approved ISO Evidence folder" });
        var cycle = request.AuditCycleId.HasValue
            ? await context.AuditCycles.FirstOrDefaultAsync(c => c.AuditCycleId == request.AuditCycleId.Value && c.Standard == standard && c.Status != "completed")
            : await context.AuditCycles.FirstOrDefaultAsync(c => c.Standard == standard && c.Status == "active");
        if (cycle == null) return BadRequest(new { success = false, error = request.AuditCycleId.HasValue ? $"The selected {standard} audit cycle is not open" : $"No active {standard} audit cycle is configured" });
        var existing = await context.EvidenceLinks.AnyAsync(l => l.EvidenceDocumentId == request.EvidenceDocumentId && l.RelatedDocumentId == request.RelatedDocumentId && l.AuditCycleId == cycle.AuditCycleId);
        if (existing) return Ok(new { success = true, message = "Link already exists" });
        if (await context.EvidenceLinks.AnyAsync(l => l.EvidenceDocumentId == request.EvidenceDocumentId && l.RelatedDocumentId == request.RelatedDocumentId && l.ProgrammeYear == cycle.StartDate.Year))
            return Conflict(new { success = false, error = "These documents are already linked for another audit cycle in the same programme year. Review the existing link before adding another." });
        var link = new DmsEvidenceLink { EvidenceLinkId = Guid.NewGuid(), EvidenceDocumentId = request.EvidenceDocumentId, RelatedDocumentId = request.RelatedDocumentId, ProgrammeYear = cycle.StartDate.Year, AuditCycleId = cycle.AuditCycleId, OwnerId = ownerId, CreatedAt = DateTime.UtcNow };
        context.EvidenceLinks.Add(link);
        auditService.StageEntry(ownerId, "EVIDENCE_LINK_CREATED", new { link.EvidenceLinkId, link.EvidenceDocumentId, link.RelatedDocumentId, link.AuditCycleId });
        await context.SaveChangesAsync();
        return Ok(new { success = true, data = link });
    }

    [HttpDelete("{evidenceLinkId:guid}")]
    public async Task<ActionResult<object>> Delete(Guid evidenceLinkId)
    {
        var userId = GetCurrentUserId();
        var link = await context.EvidenceLinks.FirstOrDefaultAsync(l => l.EvidenceLinkId == evidenceLinkId);
        if (link == null) return NotFound();
        var evidence = await context.Documents.AsNoTracking().FirstOrDefaultAsync(d => d.DocumentId == link.EvidenceDocumentId);
        var related = await context.Documents.IgnoreQueryFilters().AsNoTracking().FirstOrDefaultAsync(d => d.DocumentId == link.RelatedDocumentId);
        if (evidence == null || related == null || !await accessOverrideService.HasDocumentReadAccessAsync(userId, evidence.DocumentId, evidence.FolderId) || !await accessOverrideService.HasDocumentReadAccessAsync(userId, related.DocumentId, related.FolderId)) return Forbid();
        var evidenceRole = await GetEffectiveRoleAsync(context, userId, evidence.FolderId);
        var pageRole = await GetPageAccessRoleAsync(context, userId);
        var editBaseline = evidenceRole is FolderRoles.Admin or FolderRoles.Manager || pageRole?.CanEditFiles == true;
        if (!await accessOverrideService.ResolveAsync(userId, evidence.DocumentId, evidence.FolderId, AccessOverrideActions.FileEdit, editBaseline)) return Forbid();
        context.EvidenceLinks.Remove(link);
        auditService.StageEntry(userId, "EVIDENCE_LINK_REMOVED", new { link.EvidenceLinkId, link.EvidenceDocumentId, link.RelatedDocumentId, link.AuditCycleId });
        await context.SaveChangesAsync();
        return Ok(new { success = true, data = new { evidenceLinkId } });
    }

    private static string? ResolveStandard(Guid folderId, IReadOnlyDictionary<Guid, (Guid? ParentFolderId, string Name)> folders)
    {
        var path = new List<string>(); var current = folderId; var guard = 0;
        while (folders.TryGetValue(current, out var folder) && guard++ < 64)
        {
            path.Insert(0, folder.Name);
            if (!folder.ParentFolderId.HasValue) break;
            current = folder.ParentFolderId.Value;
        }
        var validQmsRoot = path.Count >= 5 && path[0].Equals("Corporate", StringComparison.OrdinalIgnoreCase) && path[1].Equals("QMS", StringComparison.OrdinalIgnoreCase) && path[2].Equals("Procedures", StringComparison.OrdinalIgnoreCase) && path.Any(p => p.Equals("Evidences", StringComparison.OrdinalIgnoreCase));
        if (!validQmsRoot || path.Any(p => p.Equals("OLD DMS", StringComparison.OrdinalIgnoreCase))) return null;
        return path.Skip(3).Any(p => p.Equals("ISO 27001", StringComparison.OrdinalIgnoreCase)) ? "ISO 27001:2022" : "ISO 9001:2015";
    }
}
public record CreateEvidenceLinkRequest(Guid EvidenceDocumentId, Guid RelatedDocumentId, Guid? AuditCycleId = null);
