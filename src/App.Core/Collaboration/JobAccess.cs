using App.Core.Entities;

namespace App.Core.Collaboration;

/// <summary>
/// What one recruiter of the job's company may do on that job (SRS COLLAB-06). Callers establish the
/// company match first: nobody outside the company gets a <see cref="JobAccess"/>.
/// </summary>
/// <param name="HasTeam">The job has at least one hiring team, which restricts who may work it.</param>
/// <param name="TeamRole">Strongest role across the job's teams, null when not a member.</param>
public sealed record JobAccess(bool HasTeam, HiringTeamRole? TeamRole, bool IsCompanyOwner, bool IsPoster)
{
    private bool Privileged => IsCompanyOwner || IsPoster;

    /// <summary>Observers stay read-only even when an application is also assigned to them.</summary>
    private bool IsObserver => !Privileged && TeamRole == HiringTeamRole.Observer;

    public bool CanReadAll => Privileged || !HasTeam || TeamRole is not null;

    public bool CanRead(bool assigned) => CanReadAll || assigned;

    public bool CanWork(bool assigned) =>
        !IsObserver
        && (assigned
            || Privileged
            || !HasTeam
            || (TeamRole is { } role && HiringTeamPermissions.Can(role, CollaborationAction.EditNotes)));

    /// <summary>Pipeline stages and checklist templates.</summary>
    public bool CanConfigure =>
        Privileged
        || !HasTeam
        || (TeamRole is { } role && HiringTeamPermissions.Can(role, CollaborationAction.ManageStages));

    /// <summary>The first team restricts the job, so only the poster or the company owner may start it.</summary>
    public bool CanCreateTeam => IsCompanyOwner || (HasTeam ? TeamRole == HiringTeamRole.Owner : IsPoster);

    /// <summary>Rename, delete and change members of one team.</summary>
    public bool CanManage(HiringTeamRole? roleInThatTeam) =>
        IsCompanyOwner
        || (roleInThatTeam is { } role && HiringTeamPermissions.Can(role, CollaborationAction.ManageTeam));
}
