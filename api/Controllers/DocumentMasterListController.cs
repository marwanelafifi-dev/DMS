using System.Data;
using ClosedXML.Excel;
using DMS.Api.Data;
using DMS.Api.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace DMS.Api.Controllers;

[ApiController]
[Route("api/documents/master-list")]
public class DocumentMasterListController(DmsContext context, AuditService auditService) : BaseController
{
    [HttpGet]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> Export([FromQuery] Guid folderId, CancellationToken cancellationToken)
    {
        var userId = GetCurrentUserId();
        var role = await GetPageAccessRoleAsync(context, userId);
        if (role?.BypassFolderPermissions != true)
            return StatusCode(StatusCodes.Status403Forbidden, new { success = false, error = "Only Full Access users can export a document master list" });

        await using var snapshot = await context.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, cancellationToken);
        var exportedAt = DateTime.UtcNow;
        var folders = await context.Folders.AsNoTracking()
            .Select(folder => new { folder.FolderId, folder.ParentFolderId, folder.Name })
            .ToDictionaryAsync(folder => folder.FolderId, cancellationToken);
        if (!folders.TryGetValue(folderId, out var root))
            return NotFound(new { success = false, error = "Folder not found" });

        var ancestors = new List<string>();
        var visited = new HashSet<Guid>();
        Guid? ancestorId = root.FolderId;
        while (ancestorId is Guid id && visited.Add(id) && folders.TryGetValue(id, out var ancestor))
        {
            ancestors.Add(ancestor.Name);
            ancestorId = ancestor.ParentFolderId;
        }
        ancestors.Reverse();
        var rootPath = string.Join(" / ", ancestors);

        var children = folders.Values.ToLookup(folder => folder.ParentFolderId);
        var paths = new Dictionary<Guid, string> { [folderId] = rootPath };
        var pending = new Stack<Guid>();
        pending.Push(folderId);
        while (pending.TryPop(out var parentId))
        {
            foreach (var child in children[parentId])
            {
                if (paths.TryAdd(child.FolderId, $"{paths[parentId]} / {child.Name}"))
                    pending.Push(child.FolderId);
            }
        }

        var documents = await QueryDocuments(context, paths.Keys.ToArray()).ToListAsync(cancellationToken);
        await snapshot.CommitAsync(cancellationToken);

        var missingDocIds = documents.Count(document => string.IsNullOrWhiteSpace(document.OriginalDocumentId)
            && !DirectDocumentRelease.Applies(document.Category, document.DocumentOrigin));
        cancellationToken.ThrowIfCancellationRequested();
        var content = CreateWorkbook(documents, paths, rootPath, exportedAt, missingDocIds);
        await auditService.LogAsync(userId, AuditActions.DOCUMENT_METADATA_EXPORTED, new
        {
            FolderId = folderId,
            FolderPath = rootPath,
            IncludeSubfolders = true,
            DocumentCount = documents.Count,
            MissingDocIdCount = missingDocIds,
            Format = "XLSX"
        });

        return File(content, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            $"dms-document-master-list-{exportedAt:yyyyMMdd-HHmmss}.xlsx");
    }

    internal sealed record Entry(Guid FolderId, Guid DocumentId, string? OriginalDocumentId, string Title,
        string? Category, string Status, string? FileName, string? ApprovalStage, string? ApprovalStatus,
        string? Version, DateTime LastModifiedAt, DateTime? ReleasedAt, string? ReleasedBy, string DocumentOrigin,
        string? OwnerName, string? Department, DateTime CreatedAt, long? FileSizeBytes, string[]? Tags, string? Description);

    internal static IQueryable<Entry> QueryDocuments(DmsContext context, Guid[] folderIds) =>
            from document in context.Documents.AsNoTracking()
            where folderIds.Contains(document.FolderId)
            join version in context.DocumentVersions.AsNoTracking()
                on document.CurrentVersionId equals (Guid?)version.VersionId into versions
            from version in versions.DefaultIfEmpty()
            join owner in context.Users.AsNoTracking()
                on document.OwnerId equals owner.UserId into owners
            from owner in owners.DefaultIfEmpty()
            join releaser in context.Users.AsNoTracking()
                on version.ApprovedById equals (Guid?)releaser.UserId into releasers
            from releaser in releasers.DefaultIfEmpty()
            from approval in context.ApprovalDocuments.AsNoTracking()
                .Where(item => document.Status == "pending_approval" && item.VersionId == document.CurrentVersionId)
                .OrderByDescending(item => item.CreatedAt)
                .ThenBy(item => item.ApprovalDocumentId)
                .Take(1)
                .DefaultIfEmpty()
            select new Entry(document.FolderId, document.DocumentId, document.OriginalDocumentId,
                document.Title, document.Category, document.Status, version == null ? null : version.FileName,
                approval == null ? null : approval.CurrentStage, approval == null ? null : approval.Status,
                version == null ? null : string.IsNullOrWhiteSpace(version.VersionLabel) ? version.VersionNumber : version.VersionLabel,
                document.UpdatedAt, version == null ? null : version.ApprovedAt, releaser == null ? null : releaser.FullName,
                document.DocumentOrigin, owner == null ? null : owner.FullName, document.Department, document.CreatedAt,
                version == null ? null : version.FileSizeBytes, document.Tags, document.Description);

    internal static byte[] CreateWorkbook(IReadOnlyList<Entry> documents, IReadOnlyDictionary<Guid, string> paths,
        string rootPath, DateTime exportedAt, int missingDocIds)
    {
        const string dateFormat = "yyyy-mm-dd hh:mm:ss";
        var truncatedMetadata = false;
        string? FitCell(string? value)
        {
            const int excelTextLimit = 32_767;
            if (value == null || value.Length <= excelTextLimit)
                return value;

            truncatedMetadata = true;
            var end = excelTextLimit - 1;
            if (char.IsHighSurrogate(value[end - 1])) end--;
            return value[..end] + "…";
        }

        var rows = documents
            .Select(document => new
            {
                Document = document,
                Name = string.IsNullOrWhiteSpace(document.FileName) ? document.Title : document.FileName,
                Status = StatusLabel(document.Status, document.ApprovalStage, document.ApprovalStatus),
                FolderPath = paths[document.FolderId]
            })
            .OrderBy(row => row.FolderPath, StringComparer.OrdinalIgnoreCase)
            .ThenBy(row => row.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(row => row.Document.DocumentId)
            .Select(row => new object?[]
            {
                string.IsNullOrWhiteSpace(row.Document.OriginalDocumentId) ? string.Empty : row.Document.OriginalDocumentId,
                row.Document.DocumentId.ToString(),
                row.Name,
                (Path.GetExtension(row.Document.FileName) ?? string.Empty).TrimStart('.').ToUpperInvariant(),
                row.Document.Category ?? string.Empty,
                row.Status,
                row.FolderPath,
                row.Document.Version,
                row.Document.LastModifiedAt,
                row.Status == "Released" ? row.Document.ReleasedAt : null,
                row.Status == "Released" ? row.Document.ReleasedBy : null,
                row.Document.DocumentOrigin,
                row.Document.OwnerName,
                row.Document.Department,
                row.Document.CreatedAt,
                row.Document.FileSizeBytes,
                FitCell(string.Join("; ", row.Document.Tags ?? [])),
                FitCell(row.Document.Description)
            });

        using var workbook = new XLWorkbook();
        var sheet = workbook.Worksheets.Add("Documents");
        string[] headers = ["Doc ID", "System ID", "Document Name", "File Type", "Category", "Status", "Folder Path",
            "Version", "Last Modified (UTC)", "Released Date (UTC)", "Released By", "Document Origin",
            "Owner", "Department", "Created Date (UTC)", "File Size (Bytes)", "Tags", "Description"];
        int[] widths = [25, 40, 55, 14, 24, 22, 65, 16, 23, 23, 30, 19, 30, 25, 23, 19, 35, 55];
        for (var column = 0; column < headers.Length; column++)
        {
            sheet.Cell(1, column + 1).Value = headers[column];
            sheet.Column(column + 1).Width = widths[column];
        }
        if (documents.Count > 0)
            sheet.Cell(2, 1).InsertData(rows);
        sheet.Columns(9, 10).Style.NumberFormat.Format = dateFormat;
        sheet.Column(15).Style.NumberFormat.Format = dateFormat;
        sheet.Column(16).Style.NumberFormat.Format = "#,##0";
        sheet.Columns(17, 18).Style.Alignment.WrapText = true;
        sheet.Row(1).Style.Font.Bold = true;
        sheet.SheetView.FreezeRows(1);
        sheet.Range(1, 1, documents.Count + 1, headers.Length).SetAutoFilter();

        var summary = workbook.Worksheets.Add("Export Details");
        summary.Cell("A1").Value = "Selected folder";
        summary.Cell("B1").Value = rootPath;
        summary.Cell("A2").Value = "Scope";
        summary.Cell("B2").Value = "Selected folder and all subfolders in the Document Library";
        summary.Cell("A3").Value = "Exported at (UTC)";
        summary.Cell("B3").Value = exportedAt.ToString("O");
        summary.Cell("A4").Value = "Documents";
        summary.Cell("B4").Value = documents.Count;
        summary.Cell("A5").Value = "Missing required Doc IDs";
        summary.Cell("B5").Value = missingDocIds;
        summary.Cell("A6").Value = "Release details";
        summary.Cell("B6").Value = "Shows recorded release details for the current version of released documents. Missing details are blank.";
        if (truncatedMetadata)
        {
            summary.Cell("A7").Value = "Long metadata";
            summary.Cell("B7").Value = "Tags or descriptions exceeding Excel's cell limit were shortened with an ellipsis.";
        }
        var exemptWithoutDocId = documents.Count(document => string.IsNullOrWhiteSpace(document.OriginalDocumentId)
            && DirectDocumentRelease.Applies(document.Category, document.DocumentOrigin));
        if (exemptWithoutDocId > 0)
        {
            var row = truncatedMetadata ? 8 : 7;
            summary.Cell(row, 1).Value = "Exempt documents without a Doc ID";
            summary.Cell(row, 2).Value = exemptWithoutDocId;
        }
        summary.Column(1).Style.Font.Bold = true;
        summary.Column(1).Width = 30;
        summary.Column(2).Width = 80;

        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        return stream.ToArray();
    }

    // Match the Document Library's display of the current workflow stage.
    private static string StatusLabel(string status, string? approvalStage, string? approvalStatus)
    {
        if (status == "pending_approval")
        {
            status = approvalStage switch
            {
                null or "" => "qa_review",
                _ when approvalStatus == "correction_requested" => "correction_in_progress",
                "final_release" => "qa_final_review",
                "qa_review" or "manager_review" or "vp_approval" or "released" or "rejected" => approvalStage,
                _ => status
            };
        }

        return status switch
        {
            "draft" => "Draft",
            "pending_approval" => "In Review",
            "qa_review" => "QA Review",
            "manager_review" => "Manager Review",
            "correction_in_progress" => "Correction Needed",
            "qa_final_review" => "Final Review",
            "vp_approval" => "VP Approval",
            "released" => "Released",
            "rejected" => "Rejected",
            "archived" => "Archived",
            "obsolete" => "Obsolete",
            _ => status
        };
    }
}
