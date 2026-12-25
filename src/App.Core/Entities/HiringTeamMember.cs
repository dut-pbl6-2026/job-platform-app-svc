using SharedKernel;

namespace App.Core.Entities;

public class HiringTeamMember : Entity
{
    public Guid HiringTeamId { get; private set; }
    public HiringTeam? HiringTeam { get; private set; }
    public Guid UserId { get; private set; }
    public HiringTeamRole Role { get; private set; }
    public Guid AddedBy { get; private set; }

    private HiringTeamMember() { }

    public HiringTeamMember(Guid hiringTeamId, Guid userId, HiringTeamRole role, Guid addedBy)
    {
        if (hiringTeamId == Guid.Empty)
            throw new ArgumentException("HiringTeamId is required.", nameof(hiringTeamId));
        if (userId == Guid.Empty)
            throw new ArgumentException("UserId is required.", nameof(userId));
        if (addedBy == Guid.Empty)
            throw new ArgumentException("AddedBy is required.", nameof(addedBy));

        HiringTeamId = hiringTeamId;
        UserId = userId;
        Role = role;
        AddedBy = addedBy;
    }

    public void ChangeRole(HiringTeamRole role)
    {
        Role = role;
        Touch();
    }
}
