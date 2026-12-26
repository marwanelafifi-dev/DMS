using DMS.Api.Controllers;
using DMS.Api.Models;
using DMS.Api.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DMS.Api.Tests;

public class ApprovalReleaseRulesTests
{
    [Theory]
    [InlineData("final_release")]
    [InlineData("vp_approval")]
    public void Release_updates_the_reviewed_version_document_and_workflow(string stage)
    {
        var documentId = Guid.NewGuid();
        var versionId = Guid.NewGuid();
        var actorId = Guid.NewGuid();
        var now = new DateTime(2026, 12, 11, 10, 0, 0, DateTimeKind.Utc);
        var document = new DmsDocument { DocumentId = documentId, CurrentVersionId = versionId, Status = "pending_approval" };
        var version = new DmsDocumentVersion { DocumentId = documentId, VersionId = versionId, Status = "pending_approval" };
        var approval = new DmsApprovalDocument { DocumentId = documentId, VersionId = versionId, CurrentStage = stage, Status = "pending" };

        var error = ApprovalReleaseRules.Apply(approval, document, version, actorId, " approved ", now);

        Assert.Null(error);
        Assert.Equal("released", document.Status);
        Assert.Equal("released", version.Status);
        Assert.Equal("released", approval.CurrentStage);
        Assert.Equal("approved", approval.Status);
        Assert.Equal(actorId, version.ApprovedById);
        Assert.Equal(now, version.ApprovedAt);
        Assert.Equal("approved", version.ApprovalComment);
    }

    [Theory]
    [InlineData("final_release")]
    [InlineData("vp_approval")]
    public void Obsolete_approval_preserves_the_original_release_record(string stage)
    {
        var documentId = Guid.NewGuid();
        var versionId = Guid.NewGuid();
        var originalReleaser = Guid.NewGuid();
        var releasedAt = DateTime.UtcNow.AddDays(-7);
        var document = new DmsDocument { DocumentId = documentId, CurrentVersionId = versionId, Status = "released" };
        var version = new DmsDocumentVersion
        {
            DocumentId = documentId, VersionId = versionId, Status = "released",
            ApprovedById = originalReleaser, ApprovedAt = releasedAt, ApprovalComment = "Original release"
        };
        var approval = new DmsApprovalDocument
        {
            DocumentId = documentId, VersionId = versionId, CurrentStage = stage, IsObsoleteRequest = true
        };

        Assert.Null(ApprovalReleaseRules.Apply(approval, document, version, Guid.NewGuid(), "Obsolete decision", DateTime.UtcNow));

        Assert.Equal("obsolete", document.Status);
        Assert.Equal("obsolete", version.Status);
        Assert.Equal("obsolete", approval.CurrentStage);
        Assert.Equal("approved", approval.Status);
        Assert.Equal(originalReleaser, version.ApprovedById);
        Assert.Equal(releasedAt, version.ApprovedAt);
        Assert.Equal("Original release", version.ApprovalComment);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Obsolete_request_rejects_a_missing_reason_before_lookup(string? reason)
    {
        var httpContext = new DefaultHttpContext();
        httpContext.Items["UserId"] = Guid.NewGuid();
        var controller = new ApprovalsController(null!, null!, null!, null!, null!, null!, NullLogger<ApprovalsController>.Instance)
        {
            ControllerContext = new ControllerContext { HttpContext = httpContext }
        };

        var response = await controller.RequestObsolescenceAsync(Guid.NewGuid(), new ObsoleteRequest(Guid.NewGuid(), reason));

        var badRequest = Assert.IsType<BadRequestObjectResult>(response.Result);
        Assert.Contains("Enter a reason", badRequest.Value?.ToString());
    }

    [Theory]
    [InlineData("changed")]
    [InlineData("missing")]
    [InlineData("checked_out")]
    [InlineData("wrong_document")]
    public void Invalid_reviewed_version_does_not_mutate_workflow(string problem)
    {
        var documentId = Guid.NewGuid();
        var versionId = Guid.NewGuid();
        var document = new DmsDocument { DocumentId = documentId, CurrentVersionId = problem == "changed" ? Guid.NewGuid() : versionId, Status = "pending_approval" };
        DmsDocumentVersion? version = problem == "missing" ? null : new DmsDocumentVersion { DocumentId = problem == "wrong_document" ? Guid.NewGuid() : documentId, VersionId = versionId, Status = "draft", IsCheckedOut = problem == "checked_out" };
        var approval = new DmsApprovalDocument { DocumentId = documentId, VersionId = versionId, CurrentStage = "vp_approval", Status = "pending" };

        Assert.NotNull(ApprovalReleaseRules.Apply(approval, document, version, Guid.NewGuid(), null, DateTime.UtcNow));
        Assert.Equal("pending_approval", document.Status);
        Assert.Equal("vp_approval", approval.CurrentStage);
        Assert.Equal("pending", approval.Status);
        if (version != null) Assert.Equal("draft", version.Status);
    }

    [Fact]
    public async Task Legacy_paths_refuse_submission_approval_and_rejection()
    {
        var service = new ApprovalService(null!, NullLogger<ApprovalService>.Instance);
        var documentId = Guid.NewGuid();
        var versionId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var results = new[]
        {
            await service.SubmitForApprovalAsync(documentId, versionId, userId),
            await service.ApproveAsync(documentId, versionId, userId),
            await service.RejectAsync(documentId, versionId, userId, "reason"),
        };
        Assert.All(results, result =>
        {
            Assert.False(result.Success);
            Assert.Equal("Invalid", result.Error);
            Assert.Contains("Document Workflow", result.Message);
        });
    }
}
