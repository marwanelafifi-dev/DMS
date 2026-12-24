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
    }

    [Fact]
    public void WorkbookPreservesTextIdsAndShowsCurrentStatusAndFolderPath()
    {
        var rootId = Guid.NewGuid();
        var childId = Guid.NewGuid();
        var documentId = Guid.NewGuid();
        var paths = new Dictionary<Guid, string>
        {
            [rootId] = "Corporate / QMS",
            [childId] = "Corporate / QMS / Procedures"
        };
        DocumentMasterListController.Entry[] entries =
        [
            new(childId, Guid.NewGuid(), null, "Legacy document", null, "archived", null, null, null),
            new(rootId, documentId, "000123", "QMS procedure", "Procedure", "pending_approval",
                "=QMS Procedure.DOCX", "final_release", "pending")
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
        Assert.Equal(paths[childId], documents.Cell("G3").GetString());
        Assert.Equal("Legacy document", documents.Cell("C3").GetString());
        Assert.True(documents.Cell("A3").IsEmpty());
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
        Assert.Equal(0, workbook.Worksheet("Export Details").Cell("B4").GetValue<int>());
    }
}
