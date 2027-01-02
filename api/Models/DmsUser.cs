namespace DMS.Api.Models;

public class DmsUser
{
    public Guid UserId { get; set; }
    public string Email { get; set; } = string.Empty;
    public string FullName { get; set; } = string.Empty;
    public string? SsoSubject { get; set; }
    public string? PasswordHash { get; set; }
    [System.Text.Json.Serialization.JsonIgnore]
    public Guid CredentialVersion { get; set; }
    [System.Text.Json.Serialization.JsonIgnore]
    public Guid? ActiveSessionId { get; set; }
    public DateTime? PasswordChangedAt { get; set; }
    public string? AvatarUrl { get; set; }
    public byte[]? MfaSecret { get; set; }
    public string? Role { get; set; }
    public string? Department { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime? LastLoginAt { get; set; }
    public DateTime? LastHeartbeatAt { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}
