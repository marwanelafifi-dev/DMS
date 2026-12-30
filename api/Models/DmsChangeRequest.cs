namespace DMS.Api.Models;

public class ChangePlan
{
    public string Title { get; set; } = "";
    public Guid DepartmentId { get; set; }
    public Guid OwnerId { get; set; }
    public Guid[] AffectedDepartmentIds { get; set; } = [];
    public bool NoOtherDepartments { get; set; }
    public string Category { get; set; } = "";
    public string Source { get; set; } = "";
    public bool ProductDesign { get; set; }
    public string ExternalReference { get; set; } = "";
    public Guid? DocumentId { get; set; }
    public Guid? AuditRecordId { get; set; }
    public string Classification { get; set; } = "";
    public string PurposeBenefit { get; set; } = "";
    public string Description { get; set; } = "";
    public string AffectedProcesses { get; set; } = "";
    public string AffectedDocuments { get; set; } = "";
    public string AffectedSystems { get; set; } = "";
    public string AffectedCustomers { get; set; } = "";
    public string AffectedSuppliers { get; set; } = "";
    public string ConsequencesRisks { get; set; } = "";
    public string RiskRegisterReference { get; set; } = "";
    public string QmsIntegrity { get; set; } = "";
    public string ResourcesInformation { get; set; } = "";
    public string ResponsibilitiesAuthorities { get; set; } = "";
    public string CommunicationTraining { get; set; } = "";
    public string ImplementationPlan { get; set; } = "";
    public string EffectivenessCriteria { get; set; } = "";
    public DateOnly? TargetDate { get; set; }
    public DateOnly? ReviewDate { get; set; }
}

public class DmsChangeRequest : ChangePlan
{
    public Guid Id { get; set; }
    public string Number { get; set; } = "";
    public Guid RequesterId { get; set; }
    public string Status { get; set; } = "draft";
    public string Stage { get; set; } = "";
    public int Revision { get; set; } = 1;
    public int Version { get; set; } = 1;
    public DateTime? FirstSubmittedAt { get; set; }
    public DateTime? ImplementedAt { get; set; }
    public string Evaluation { get; set; } = "";
    public DateTime? EvaluatedAt { get; set; }
    public Guid? EvaluatedBy { get; set; }
    public Guid? FollowUpId { get; set; }
    public Guid? FollowUpPcarId { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

public class ChangeDepartmentHead
{
    public Guid DepartmentId { get; set; }
    public Guid UserId { get; set; }
}

public class ChangeReview
{
    public Guid Id { get; set; }
    public Guid ChangeRequestId { get; set; }
    public int Revision { get; set; }
    public Guid DepartmentId { get; set; }
    public Guid ReviewerId { get; set; }
    public DateTime? DecidedAt { get; set; }
}

public class ChangeAttachment
{
    public Guid Id { get; set; }
    public Guid ChangeRequestId { get; set; }
    public int Revision { get; set; }
    public string FileName { get; set; } = "";
    public string ObjectKey { get; set; } = "";
    public string ContentType { get; set; } = "";
    public bool Implementation { get; set; }
    public Guid UploadedBy { get; set; }
    public DateTime CreatedAt { get; set; }
}

public class ChangePcar
{
    public Guid ChangeRequestId { get; set; }
    public Guid TaskId { get; set; }
}
