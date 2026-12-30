namespace DMS.Api.Services;

// Small, side-effect-free compliance gates shared by the controller/service
// workflow and direct unit tests. Database lookups remain at the caller, but
// the actual policy decisions stay explicit and independently testable.
public record PcarResponse(bool? SimilarElsewhere, string? SimilarWhere, string? RiskUpdate, string? RiskReference, bool? QmsChangeNeeded, string? QmsChangeReference)
{
    public bool IsComplete => SimilarElsewhere.HasValue && (!SimilarElsewhere.Value || !string.IsNullOrWhiteSpace(SimilarWhere))
        && RiskUpdate is "updated" or "not_needed" && (RiskUpdate != "updated" || !string.IsNullOrWhiteSpace(RiskReference))
        && QmsChangeNeeded.HasValue && (!QmsChangeNeeded.Value || !string.IsNullOrWhiteSpace(QmsChangeReference));
}

public static class PcarComplianceRules
{
    public static readonly string[] Sources = ["audit", "management_review", "customer_complaint", "supplier", "nonconforming_output", "kpi", "risk", "other"];

    public static bool HasRequiredScope(IEnumerable<Guid> linkedDocumentIds, IEnumerable<Guid> linkedFolderIds) =>
        linkedDocumentIds.Any() || linkedFolderIds.Any();

    public static bool EveryLinkedFileIsReleased(IEnumerable<Guid> linkedDocumentIds, IEnumerable<Guid> releasedDocumentIds)
    {
        var requested = linkedDocumentIds.Distinct().ToHashSet();
        return requested.Count > 0 && requested.SetEquals(releasedDocumentIds.Distinct());
    }

    public static bool HasRequiredEvidence(int attachmentCount) => attachmentCount > 0;

    public static bool HasRequiredReturnNotes(bool approve, string? notes) => approve || !string.IsNullOrWhiteSpace(notes);

    public static bool IsEffectivenessDecisionConsistent(bool approve, string? effectiveness) =>
        approve ? effectiveness == "effective" : effectiveness == "ineffective";

    public static bool CanVerify(bool canVerifyPcars) => canVerifyPcars;
}
