using App.Core.Entities;

namespace App.Core.Collaboration;

public enum CollaborationAction
{
    ViewApplications,
    EditNotes,
    AssignApplications,
    ManageTeam,
    ManageStages,
}

public static class HiringTeamPermissions
{
    public static bool Can(HiringTeamRole role, CollaborationAction action) => action switch
    {
        CollaborationAction.ViewApplications => true,
        CollaborationAction.EditNotes or CollaborationAction.AssignApplications =>
            role is HiringTeamRole.Owner or HiringTeamRole.Reviewer,
        CollaborationAction.ManageTeam or CollaborationAction.ManageStages =>
            role is HiringTeamRole.Owner,
        _ => false,
    };
}
