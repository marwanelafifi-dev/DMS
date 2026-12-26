using ClosedXML.Excel;
using DMS.Api.Controllers;
using DMS.Api.Data;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace DMS.Api.Tests;

public class DocumentMasterListTests
{
    [Fact]
    public void ExportQueryTranslatesForPostgres()
    {
        var options = new DbContextOptionsBuilder<DmsContext>().UseNpgsql().Options;
        using var context = new DmsContext(options);

        var sql = DocumentMasterListController.QueryDocuments(context, [Guid.NewGuid()]).ToQueryString();

        Assert.Contains("LEFT JOIN", sql);
        Assert.Contains("deleted_at IS NULL", sql);
        Assert.Contains("approved_by_id", sql);
        Assert.Contains("approved_at", sql);
        Assert.Contains("version_label", sql);
        Assert.Contains("document_origin", sql);
    }

    [Fact]
    public void WorkbookPreservesTextIdsAndShowsCurrentStatusAndFolderPath()
    {
        var rootId = Guid.NewGuid();
        var childId = Guid.NewGuid();
        var documentId = Guid.NewGuid();
        var releasedAt = new DateTime(2026, 12, 23, 9, 0, 0, DateTimeKind.Utc);
        var modifiedAt = releasedAt.AddDays(1);
        var paths = new Dictionary<Guid, string>
        {
            [rootId] = "Corporate / QMS",
            [childId] = "Corporate / QMS / Procedures"
        };
        DocumentMasterListController.Entry[] entries =
        [
            new(childId, Guid.NewGuid(), null, "Legacy document", null, "released", null, null, null,
                null, modifiedAt, null, null, "Internal"),
            new(rootId, documentId, "000123", "QMS procedure", "Procedure", "pending_approval",
                "=QMS Procedure.DOCX", "final_release", "pending", "001.02", modifiedAt, releasedAt, "Previous reviewer", "Internal"),
            new(childId, Guid.NewGuid(), "000124", "Released procedure", "Procedure", "released",
                "Released Procedure.pdf", null, null, "Rev B", modifiedAt, releasedAt, "QA Reviewer", "External")
        ];

        var bytes = DocumentMasterListController.CreateWorkbook(entries, paths, paths[rootId], DateTime.UtcNow, 1);
        using var stream = new MemoryStream(bytes);
        using var workbook = new XLWorkbook(stream);
        var documents = workbook.Worksheet("Documents");

        Assert.Equal(XLDataType.Text, documents.Cell("A2").DataType);
        Assert.Equal("000123", documents.Cell("A2").GetString());
        Assert.Equal(documentId.ToString(), documents.Cell("B2").GetString());
        Assert.Equal("=QMS Procedure.DOCX", documents.Cell("C2").GetString());
        Assert.False(documents.Cell("C2").HasFormula);
        Assert.Equal("DOCX", documents.Cell("D2").GetString());
        Assert.Equal("Final Review", documents.Cell("F2").GetString());
        Assert.Equal(XLDataType.Text, documents.Cell("H2").DataType);
        Assert.Equal("001.02", documents.Cell("H2").GetString());
        Assert.True(documents.Cell("J2").IsEmpty());
        Assert.True(documents.Cell("K2").IsEmpty());
        Assert.Equal(paths[childId], documents.Cell("G3").GetString());
        Assert.Equal("Legacy document", documents.Cell("C3").GetString());
        Assert.True(documents.Cell("A3").IsEmpty());
        Assert.True(documents.Cell("J3").IsEmpty());
        Assert.True(documents.Cell("K3").IsEmpty());
        Assert.Equal("Rev B", documents.Cell("H4").GetString());
        Assert.Equal(modifiedAt, documents.Cell("I4").GetDateTime());
        Assert.Equal(releasedAt, documents.Cell("J4").GetDateTime());
        Assert.Equal("QA Reviewer", documents.Cell("K4").GetString());
        Assert.Equal("Internal", documents.Cell("L3").GetString());
        Assert.Equal("External", documents.Cell("L4").GetString());
        Assert.Equal(1, workbook.Worksheet("Export Details").Cell("B5").GetValue<int>());
    }

    [Fact]
    public void EmptyFolderStillGetsAWorkbookWithHeaders()
    {
        var bytes = DocumentMasterListController.CreateWorkbook([], new Dictionary<Guid, string>(),
            "Empty folder", DateTime.UtcNow, 0);
        using var stream = new MemoryStream(bytes);
        using var workbook = new XLWorkbook(stream);

        Assert.Equal("Doc ID", workbook.Worksheet("Documents").Cell("A1").GetString());
        Assert.Equal("Version", workbook.Worksheet("Documents").Cell("H1").GetString());
        Assert.Equal("Last Modified (UTC)", workbook.Worksheet("Documents").Cell("I1").GetString());
        Assert.Equal("Released Date (UTC)", workbook.Worksheet("Documents").Cell("J1").GetString());
        Assert.Equal("Released By", workbook.Worksheet("Documents").Cell("K1").GetString());
        Assert.Equal("Document Origin", workbook.Worksheet("Documents").Cell("L1").GetString());
        Assert.Equal(0, workbook.Worksheet("Export Details").Cell("B4").GetValue<int>());
    }
}
