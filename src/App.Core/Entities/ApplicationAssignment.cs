using SharedKernel;

namespace App.Core.Entities;

public class ApplicationAssignment : Entity
{
    public Guid ApplicationId { get; private set; }
    public Application? Application { get; private set; }
    public Guid UserId { get; private set; }
    public Guid AssignedBy { get; private set; }

    private ApplicationAssignment() { }

    public ApplicationAssignment(Guid applicationId, Guid userId, Guid assignedBy)
    {
        if (applicationId == Guid.Empty)
            throw new ArgumentException("ApplicationId is required.", nameof(applicationId));
        if (userId == Guid.Empty)
            throw new ArgumentException("UserId is required.", nameof(userId));
        if (assignedBy == Guid.Empty)
            throw new ArgumentException("AssignedBy is required.", nameof(assignedBy));

        ApplicationId = applicationId;
        UserId = userId;
        AssignedBy = assignedBy;
    }
}
