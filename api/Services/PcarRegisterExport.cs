using ClosedXML.Excel;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace DMS.Api.Services;

internal static class PcarRegisterExport
{
    private static readonly string[] Columns = ["PCAR No.", "Title", "Severity", "Source", "Audit record", "Clause", "Owner", "Raised date",
        "Due date", "Status", "Submitted date", "Verifier", "Effectiveness result", "Closed date", "Overdue"];

    public static byte[] Excel(List<string?[]> rows) => Excel(rows, Columns, "PCAR register");

    public static byte[] Excel(List<string?[]> rows, string[] columns, string title)
    {
        using var book = new XLWorkbook();
        var sheet = book.Worksheets.Add(title);
        for (var i = 0; i < columns.Length; i++) sheet.Cell(1, i + 1).Value = columns[i];
        for (var r = 0; r < rows.Count; r++)
            for (var i = 0; i < columns.Length; i++) sheet.Cell(r + 2, i + 1).Value = rows[r][i] ?? "";
        sheet.Row(1).Style.Font.Bold = true;
        sheet.SheetView.FreezeRows(1);
        sheet.Columns().AdjustToContents(1, Math.Min(101, rows.Count + 1));
        sheet.RangeUsed()!.SetAutoFilter();
        using var stream = new MemoryStream();
        book.SaveAs(stream);
        return stream.ToArray();
    }

    public static byte[] Pdf(List<string?[]> rows) => Pdf(rows, Columns, "PCAR register");

    public static byte[] Pdf(List<string?[]> rows, string[] columns, string title) => Document.Create(doc => doc.Page(page =>
    {
        page.Size(PageSizes.A3.Landscape());
        page.Margin(20);
        page.Header().PaddingBottom(8).Text(title).Bold().FontSize(16);
        page.Content().DefaultTextStyle(x => x.FontSize(8)).Table(table =>
        {
            table.ColumnsDefinition(cols => { foreach (var col in columns) cols.RelativeColumn(col == "Title" ? 2 : 1); });
            table.Header(header => { foreach (var col in columns) header.Cell().Background(Colors.Grey.Lighten3).Padding(3).Text(col).Bold(); });
            foreach (var row in rows)
                foreach (var value in row) table.Cell().BorderBottom(0.5f).Padding(3).Text(value ?? "");
        });
        page.Footer().AlignRight().Text(x => x.CurrentPageNumber());
    })).GeneratePdf();
}
