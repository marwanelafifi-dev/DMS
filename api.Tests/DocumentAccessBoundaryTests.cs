using DMS.Api.Controllers;
using DMS.Api.Models;
using DMS.Api.Services;
using Xunit;

namespace DMS.Api.Tests;

public class DocumentAccessBoundaryTests
{
    [Fact]
    public void Checkout_lookup_matches_both_document_and_version()
    {
        var version = new DmsDocumentVersion { DocumentId = Guid.NewGuid(), VersionId = Guid.NewGuid() };
        Assert.True(CheckoutService.VersionMatches(version.DocumentId, version.VersionId).Compile()(version));
        Assert.False(CheckoutService.VersionMatches(Guid.NewGuid(), version.VersionId).Compile()(version));
        Assert.False(CheckoutService.VersionMatches(version.DocumentId, Guid.NewGuid()).Compile()(version));
    }

    [Theory]
    [InlineData("manual.PDF", "application/pdf")]
    [InlineData("manual.pdf.html", "application/octet-stream")]
    [InlineData("data.svg", "application/octet-stream")]
    public void Download_media_type_is_determined_by_server(string name, string expected) =>
        Assert.Equal(expected, DocumentsController.DownloadContentType(name));

    [Fact]
    public void Evidence_requirement_mutations_honor_the_department_scope()
    {
        var corporate = Guid.NewGuid();
        var qms = Guid.NewGuid();
        var procedures = Guid.NewGuid();
        var department = Guid.NewGuid();
        var process = Guid.NewGuid();
        var folders = new Dictionary<Guid, (Guid?, string)> {
            [corporate] = (null, "Corporate"), [qms] = (corporate, "QMS"), [procedures] = (qms, "Procedures"),
            [department] = (procedures, "IT"), [process] = (department, "ISO 27001")
        };
        Assert.Null(EvidenceRequirementsController.ResolveStandard(process, folders, new(false, [Guid.NewGuid()])));
        Assert.Equal("ISO 27001:2022", EvidenceRequirementsController.ResolveStandard(process, folders, new(false, [department])));
        Assert.Equal("ISO 27001:2022", EvidenceRequirementsController.ResolveStandard(process, folders, new(true, [])));
    }
}
