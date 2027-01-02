using DMS.Api.Data;
using DMS.Api.Models;
using DMS.Api.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace DMS.Api.Controllers;

[ApiController]
[Route("api/evidence-requirements")]
public class EvidenceRequirementsController(DmsContext context, AccessOverrideService accessOverrideService, IsoReadinessVisibilityService visibilityService) : BaseController
{
    [HttpGet]
    public async Task<ActionResult<object>> List([FromQuery] Guid auditCycleId)
    {
        var userId = GetCurrentUserId();
        var scope = await visibilityService.GetScopeAsync(userId);
        var cycle = await context.AuditCycles.AsNoTracking().FirstOrDefaultAsync(item => item.AuditCycleId == auditCycleId);
        if (cycle == null) return NotFound();
        var selectedFolderIds = await context.AuditCycleCoverageFolders.AsNoTracking()
            .Where(item => item.AuditCycleId == auditCycleId).Select(item => item.FolderId).ToListAsync();
        var stored = await context.EvidenceRequirements.AsNoTracking().Where(requirement => requirement.AuditCycleId == auditCycleId)
            .Join(context.Documents.AsNoTracking().Where(document => document.DeletedAt == null), requirement => requirement.RelatedDocumentId, document => document.DocumentId, (requirement, document) => new { requirement, document })
            .Join(context.Folders.AsNoTracking(), item => item.document.FolderId, folder => folder.FolderId,
                (item, folder) => new { item.requirement.EvidenceRequirementId, item.requirement.RelatedDocumentId, DocumentTitle = item.document.Title, item.document.FolderId, FolderName = folder.Name, DocumentOwnerId = item.document.OwnerId, DocumentDepartment = item.document.Department, FolderDepartment = folder.Department, Category = item.document.Category })
            .Where(item => selectedFolderIds.Contains(item.FolderId) && (item.Category == null || item.Category != "Evidence"))
            .ToListAsync();
        var existingDocumentIds = stored.Select(item => item.RelatedDocumentId).ToHashSet();
        var addedDocuments = await context.Documents.AsNoTracking()
            .Where(document => selectedFolderIds.Contains(document.FolderId) && document.DeletedAt == null && !existingDocumentIds.Contains(document.DocumentId)
                && (document.Category == null || document.Category != "Evidence"))
            .Join(context.Folders.AsNoTracking(), document => document.FolderId, folder => folder.FolderId,
                (document, folder) => new { document.DocumentId, DocumentTitle = document.Title, document.FolderId, FolderName = folder.Name, DocumentOwnerId = document.OwnerId, DocumentDepartment = document.Department, FolderDepartment = folder.Department })
            .ToListAsync();
        var raw = stored.Select(item => new EvidenceRequirementView(item.EvidenceRequirementId, auditCycleId, cycle.Standard,
                item.RelatedDocumentId, item.DocumentTitle, item.FolderId, item.FolderName, item.DocumentOwnerId, item.DocumentDepartment, item.FolderDepartment))
            .Concat(addedDocuments.Select(item => new EvidenceRequirementView(item.DocumentId, auditCycleId, cycle.Standard,
                item.DocumentId, item.DocumentTitle, item.FolderId, item.FolderName, item.DocumentOwnerId, item.DocumentDepartment, item.FolderDepartment)))
            .ToList();
        var linkedDocumentIds = await context.EvidenceLinks.AsNoTracking()
            .Where(link => link.AuditCycleId == auditCycleId && context.Documents.Any(document => document.DocumentId == link.EvidenceDocumentId && document.DeletedAt == null) && context.EvidenceVersionCycleAssignments.Any(assignment =>
                assignment.DocumentId == link.EvidenceDocumentId && assignment.AuditCycleId == auditCycleId &&
                context.DocumentVersions.Any(version => version.VersionId == assignment.VersionId && version.DeletedAt == null)))
            .Select(link => link.RelatedDocumentId).Distinct().ToListAsync();
        var folders = await context.Folders.AsNoTracking()
            .Select(folder => new { folder.FolderId, folder.ParentFolderId, folder.Name, folder.OwnerId })
            .ToListAsync();
        var foldersById = folders.ToDictionary(folder => folder.FolderId);
        var evidenceFolderByProcessFolder = folders
            .Where(folder => folder.ParentFolderId.HasValue && folder.Name.Equals("Evidences", StringComparison.OrdinalIgnoreCase))
            .GroupBy(folder => folder.ParentFolderId!.Value)
            .ToDictionary(group => group.Key, group => group.OrderBy(folder => folder.FolderId).First());
        var managers = await context.FolderManagers.AsNoTracking()
            .Select(manager => new { manager.FolderId, manager.UserId })
            .ToListAsync();
        var managerPermissions = await context.FolderPermissions.AsNoTracking()
            .Where(permission => permission.Role == FolderRoles.Manager)
            .Select(permission => new { permission.FolderId, permission.UserId })
            .ToListAsync();
        var managersByFolder = managers.Concat(managerPermissions).GroupBy(manager => manager.FolderId)
            .ToDictionary(group => group.Key, group => group.Select(manager => manager.UserId).ToArray());
        var visible = new List<object>();
        foreach (var item in raw)
        {
            var path = new List<Guid>();
            var current = item.FolderId;
            var guard = 0;
            while (foldersById.TryGetValue(current, out var folder) && guard++ < 64)
            {
                path.Insert(0, current);
                if (!folder.ParentFolderId.HasValue) break;
                current = folder.ParentFolderId.Value;
            }
                var hasProcedureRoot = path.Count >= 4
                    && foldersById[path[0]].Name.Equals("Corporate", StringComparison.OrdinalIgnoreCase)
                    && foldersById[path[1]].Name.Equals("QMS", StringComparison.OrdinalIgnoreCase)
                    && foldersById[path[2]].Name.Equals("Procedures", StringComparison.OrdinalIgnoreCase);
                var departmentFolderId = hasProcedureRoot ? (Guid?)path[3] : null;
                var departmentFolderName = departmentFolderId.HasValue ? foldersById[departmentFolderId.Value].Name : null;
                if (!scope.CanViewAll && (!departmentFolderId.HasValue || !scope.DepartmentFolderIds.Contains(departmentFolderId.Value))) continue;
                if (!scope.CanViewAll && !await accessOverrideService.HasDocumentReadAccessAsync(userId, item.RelatedDocumentId, item.FolderId)) continue;
                var folderOwnerUserIds = hasProcedureRoot
                    ? path.Skip(3).Select(folderId => foldersById[folderId].OwnerId).Distinct().ToArray()
                    : Array.Empty<Guid>();
                var folderManagerUserIds = hasProcedureRoot
                    ? path.Skip(3).SelectMany(folderId => managersByFolder.GetValueOrDefault(folderId) ?? Array.Empty<Guid>()).Distinct().ToArray()
                    : Array.Empty<Guid>();
                Guid? evidenceFolderId = null;
                if (evidenceFolderByProcessFolder.TryGetValue(item.FolderId, out var evidenceFolder)
                    && await accessOverrideService.HasFolderReadAccessAsync(userId, evidenceFolder.FolderId))
                    evidenceFolderId = evidenceFolder.FolderId;
                visible.Add(new { item.EvidenceRequirementId, item.AuditCycleId, item.Standard, item.RelatedDocumentId, item.DocumentTitle, item.FolderId, item.FolderName, item.DocumentOwnerId, item.DocumentDepartment, item.FolderDepartment, DepartmentFolderId = departmentFolderId, DepartmentFolderName = departmentFolderName, FolderOwnerUserIds = folderOwnerUserIds, FolderManagerUserIds = folderManagerUserIds, EvidenceFolderId = evidenceFolderId, HasEvidence = linkedDocumentIds.Contains(item.RelatedDocumentId) });
        }
        return Ok(new { success = true, data = visible });
    }

    [HttpPost]
    public async Task<ActionResult<object>> Create([FromBody] EvidenceRequirementRequest request)
    {
        var userId = GetCurrentUserId();
        if ((await GetPageAccessRoleAsync(context, userId))?.CanCreatePcars != true) return StatusCode(StatusCodes.Status403Forbidden);
        if (!await context.AuditCycles.AnyAsync(cycle => cycle.AuditCycleId == request.AuditCycleId && cycle.Standard == request.Standard)) return BadRequest(new { success = false, error = "Select a valid audit cycle" });
        var document = await context.Documents.AsNoTracking().FirstOrDefaultAsync(item => item.DocumentId == request.RelatedDocumentId);
        if (document == null || !await accessOverrideService.HasDocumentReadAccessAsync(userId, document.DocumentId, document.FolderId)) return BadRequest(new { success = false, error = "Select a controlled document you can access" });
        var folders = await context.Folders.AsNoTracking().Select(folder => new { folder.FolderId, folder.ParentFolderId, folder.Name }).ToListAsync();
        var paths = folders.ToDictionary(folder => folder.FolderId, folder => (folder.ParentFolderId, folder.Name));
        var scope = await visibilityService.GetScopeAsync(userId);
        if (ResolveStandard(document.FolderId, paths, scope) != request.Standard) return BadRequest(new { success = false, error = "The controlled document is not in the selected ISO standard's procedure area" });
        if (await context.EvidenceRequirements.AnyAsync(requirement => requirement.AuditCycleId == request.AuditCycleId && requirement.RelatedDocumentId == request.RelatedDocumentId)) return Ok(new { success = true, message = "Requirement already exists" });
        var item = new DmsEvidenceRequirement { EvidenceRequirementId = Guid.NewGuid(), AuditCycleId = request.AuditCycleId, Standard = request.Standard, RelatedDocumentId = request.RelatedDocumentId, CreatedBy = userId, CreatedAt = DateTime.UtcNow };
        context.EvidenceRequirements.Add(item); await context.SaveChangesAsync();
        return Ok(new { success = true, data = item });
    }

    [HttpPost("folders")]
    public async Task<ActionResult<object>> CreateForFolders([FromBody] EvidenceRequirementFolderRequest request)
    {
        var userId = GetCurrentUserId();
        if ((await GetPageAccessRoleAsync(context, userId))?.CanCreatePcars != true) return StatusCode(StatusCodes.Status403Forbidden);
        if (request.FolderIds == null || request.FolderIds.Length == 0) return BadRequest(new { success = false, error = "Select at least one process folder" });
        if (request.FolderIds.Length > 100) return BadRequest(new { success = false, error = "Select no more than 100 process folders at a time" });
        if (!await context.AuditCycles.AnyAsync(cycle => cycle.AuditCycleId == request.AuditCycleId && cycle.Standard == request.Standard)) return BadRequest(new { success = false, error = "Select a valid audit cycle" });

        var folderIds = request.FolderIds.Distinct().ToArray();
        var folders = await context.Folders.AsNoTracking().Select(folder => new { folder.FolderId, folder.ParentFolderId, folder.Name }).ToListAsync();
        var paths = folders.ToDictionary(folder => folder.FolderId, folder => (folder.ParentFolderId, folder.Name));
        var scope = await visibilityService.GetScopeAsync(userId);
        foreach (var folderId in folderIds)
        {
            if (!paths.ContainsKey(folderId) || !await accessOverrideService.HasFolderReadAccessAsync(userId, folderId))
                return BadRequest(new { success = false, error = "One or more selected process folders are unavailable" });
            if (ResolveStandard(folderId, paths, scope) != request.Standard)
                return BadRequest(new { success = false, error = "Each selected folder must be inside the selected ISO standard's Procedures area, not an Evidences or OLD DMS folder" });
        }

        var documents = await context.Documents.AsNoTracking()
            .Where(document => folderIds.Contains(document.FolderId) && document.DeletedAt == null && (document.Category == null || document.Category != "Evidence"))
            .Select(document => new { document.DocumentId, document.FolderId })
            .ToListAsync();
        var accessibleDocuments = new List<(Guid DocumentId, Guid FolderId)>();
        foreach (var document in documents)
            if (await accessOverrideService.HasDocumentReadAccessAsync(userId, document.DocumentId, document.FolderId))
                accessibleDocuments.Add((document.DocumentId, document.FolderId));

        var accessibleDocumentIds = accessibleDocuments.Select(document => document.DocumentId).ToArray();
        var existingDocumentIds = await context.EvidenceRequirements.AsNoTracking()
            .Where(requirement => requirement.AuditCycleId == request.AuditCycleId && accessibleDocumentIds.Contains(requirement.RelatedDocumentId))
            .Select(requirement => requirement.RelatedDocumentId)
            .ToListAsync();
        var newDocumentIds = accessibleDocuments.Select(document => document.DocumentId).Except(existingDocumentIds).ToArray();
        context.EvidenceRequirements.AddRange(newDocumentIds.Select(documentId => new DmsEvidenceRequirement
        {
            EvidenceRequirementId = Guid.NewGuid(), AuditCycleId = request.AuditCycleId, Standard = request.Standard,
            RelatedDocumentId = documentId, CreatedBy = userId, CreatedAt = DateTime.UtcNow,
        }));
        if (newDocumentIds.Length > 0) await context.SaveChangesAsync();

        var foldersWithoutDocuments = folderIds.Where(folderId => accessibleDocuments.All(document => document.FolderId != folderId)).ToArray();
        return Ok(new
        {
            success = true,
            data = new { added = newDocumentIds.Length, alreadyRequired = existingDocumentIds.Count, foldersWithoutControlledDocuments = foldersWithoutDocuments },
        });
    }

    [HttpDelete("{id:guid}")]
    public async Task<ActionResult<object>> Delete(Guid id)
    {
        var userId = GetCurrentUserId();
        if ((await GetPageAccessRoleAsync(context, userId))?.CanCreatePcars != true) return StatusCode(StatusCodes.Status403Forbidden);
        var item = await context.EvidenceRequirements.FindAsync(id); if (item == null) return NotFound();
        if (!await context.AuditCycles.AnyAsync(c => c.AuditCycleId == item.AuditCycleId && c.Standard == item.Standard)) return StatusCode(StatusCodes.Status403Forbidden);
        var target = await context.Documents.AsNoTracking().FirstOrDefaultAsync(d => d.DocumentId == item.RelatedDocumentId);
        if (target == null || !await accessOverrideService.HasDocumentReadAccessAsync(userId, target.DocumentId, target.FolderId)) return StatusCode(StatusCodes.Status403Forbidden);
        var folders = await context.Folders.AsNoTracking().Select(f => new { f.FolderId, f.ParentFolderId, f.Name }).ToListAsync();
        if (ResolveStandard(target.FolderId, folders.ToDictionary(f => f.FolderId, f => (f.ParentFolderId, f.Name)), await visibilityService.GetScopeAsync(userId)) != item.Standard) return StatusCode(StatusCodes.Status403Forbidden);
        context.EvidenceRequirements.Remove(item); await context.SaveChangesAsync(); return Ok(new { success = true });
    }

    internal static string? ResolveStandard(Guid folderId, IReadOnlyDictionary<Guid, (Guid? ParentFolderId, string Name)> folders, IsoReadinessVisibilityService.Scope scope)
    {
        var folderIds = new List<Guid>();
        var current = folderId;
        while (folders.TryGetValue(current, out var folder) && folderIds.Count < 64)
        {
            folderIds.Insert(0, current);
            if (!folder.ParentFolderId.HasValue) break;
            current = folder.ParentFolderId.Value;
        }
        if (folderIds.Count < 4 || (!scope.CanViewAll && !scope.DepartmentFolderIds.Contains(folderIds[3]))) return null;
        var path = folderIds.Select(id => folders[id].Name).ToList();
        var isProcedureDocument = path.Count >= 4 && path[0].Equals("Corporate", StringComparison.OrdinalIgnoreCase) && path[1].Equals("QMS", StringComparison.OrdinalIgnoreCase) && path[2].Equals("Procedures", StringComparison.OrdinalIgnoreCase) && !path.Any(segment => segment.Equals("Evidences", StringComparison.OrdinalIgnoreCase)) && !path.Any(segment => segment.Equals("OLD DMS", StringComparison.OrdinalIgnoreCase));
        if (!isProcedureDocument) return null;
        return path.Skip(3).Any(segment => segment.Equals("ISO 27001", StringComparison.OrdinalIgnoreCase)) ? "ISO 27001:2022" : "ISO 9001:2015";
    }
}

public record EvidenceRequirementRequest(Guid AuditCycleId, string Standard, Guid RelatedDocumentId);
public record EvidenceRequirementFolderRequest(Guid AuditCycleId, string Standard, Guid[] FolderIds);
public record EvidenceRequirementView(Guid EvidenceRequirementId, Guid AuditCycleId, string Standard, Guid RelatedDocumentId,
    string DocumentTitle, Guid FolderId, string FolderName, Guid DocumentOwnerId, string? DocumentDepartment, string? FolderDepartment);
