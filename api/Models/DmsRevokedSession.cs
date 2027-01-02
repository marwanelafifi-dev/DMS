namespace DMS.Api.Models;

public class DmsRevokedSession
{
    public Guid SessionId { get; set; }
    public DateTime ExpiresAt { get; set; }
}
