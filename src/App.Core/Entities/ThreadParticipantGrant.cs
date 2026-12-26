using SharedKernel;

namespace App.Core.Entities;

/// <summary>
/// A recruiter address app-svc has made a participant of an application's mail thread in notif-svc.
/// Kept so the address can be taken off again when the recruiter loses access, even if notif-svc is
/// down at that moment or the recruiter has since left the company.
/// </summary>
public class ThreadParticipantGrant : Entity
{
    public const int EmailMaxLength = 320;

    public Guid ApplicationId { get; private set; }
    public Guid JobId { get; private set; }
    public Guid UserId { get; private set; }
    public string Email { get; private set; } = string.Empty;

    /// <summary>Set while notif-svc still has to remove the address.</summary>
    public DateTime? RevokeRequestedAtUtc { get; private set; }

    public int Attempts { get; private set; }
    public DateTime? NextAttemptAtUtc { get; private set; }

    protected ThreadParticipantGrant() { }

    public ThreadParticipantGrant(Guid applicationId, Guid jobId, Guid userId, string email)
    {
        ApplicationId = applicationId;
        JobId = jobId;
        UserId = userId;
        Email = email;
    }

    public void RequestRevocation()
    {
        if (RevokeRequestedAtUtc is not null)
            return;
        RevokeRequestedAtUtc = DateTime.UtcNow;
        Attempts = 0;
        NextAttemptAtUtc = null;
        Touch();
    }

    public void Keep()
    {
        if (RevokeRequestedAtUtc is null)
            return;
        RevokeRequestedAtUtc = null;
        NextAttemptAtUtc = null;
        Touch();
    }

    public void RecordFailure(DateTime nextAttemptAtUtc)
    {
        Attempts++;
        NextAttemptAtUtc = nextAttemptAtUtc;
        Touch();
    }
}
