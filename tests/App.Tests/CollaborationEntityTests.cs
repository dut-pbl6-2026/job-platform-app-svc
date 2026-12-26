using App.Core.Collaboration;
using App.Core.Entities;
using Xunit;

namespace App.Tests;

public class CollaborationEntityTests
{
    private static Guid Id() => Guid.NewGuid();

    [Fact]
    public void HiringTeam_trims_its_name_and_rejects_blank_fields()
    {
        var team = new HiringTeam(Id(), Id(), "  Nhóm tuyển dụng  ", Id());

        Assert.Equal("Nhóm tuyển dụng", team.Name);
        Assert.Throws<ArgumentException>(() => new HiringTeam(Id(), Id(), " ", Id()));
        Assert.Throws<ArgumentException>(() => new HiringTeam(Guid.Empty, Id(), "Team", Id()));
        Assert.Throws<ArgumentException>(() => new HiringTeam(Id(), Guid.Empty, "Team", Id()));
        Assert.Throws<ArgumentException>(() => new HiringTeam(Id(), Id(), new string('x', HiringTeam.NameMaxLength + 1), Id()));
    }

    [Fact]
    public void HiringTeamMember_changes_role()
    {
        var member = new HiringTeamMember(Id(), Id(), HiringTeamRole.Reviewer, Id());

        member.ChangeRole(HiringTeamRole.Owner);

        Assert.Equal(HiringTeamRole.Owner, member.Role);
    }

    [Fact]
    public void ApplicationAssignment_rejects_empty_ids()
    {
        Assert.Throws<ArgumentException>(() => new ApplicationAssignment(Guid.Empty, Id(), Id()));
        Assert.Throws<ArgumentException>(() => new ApplicationAssignment(Id(), Guid.Empty, Id()));
        Assert.Throws<ArgumentException>(() => new ApplicationAssignment(Id(), Id(), Guid.Empty));
    }

    [Fact]
    public void ApplicationNote_edits_and_soft_deletes()
    {
        var note = new ApplicationNote(Id(), Id(), "  Nội dung  ", authorName: "Nguyễn Văn An");
        var created = note.UpdatedAt;

        Assert.Equal("Nội dung", note.Body);
        Assert.Equal("Nguyễn Văn An", note.AuthorName);
        Assert.False(note.IsDeleted);

        note.Edit("Nội dung mới");

        Assert.Equal("Nội dung mới", note.Body);
        Assert.NotNull(note.EditedAt);
        Assert.True(note.UpdatedAt >= created);

        note.SoftDelete();
        Assert.True(note.IsDeleted);
        Assert.Throws<InvalidOperationException>(() => note.Edit("Không được sửa"));

        var deletedAt = note.DeletedAt;
        note.SoftDelete();
        Assert.Equal(deletedAt, note.DeletedAt);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void ApplicationNote_rejects_blank_bodies(string body)
    {
        Assert.Throws<ArgumentException>(() => new ApplicationNote(Id(), Id(), body));
    }

    [Fact]
    public void ApplicationNote_rejects_oversized_body()
    {
        Assert.Throws<ArgumentException>(
            () => new ApplicationNote(Id(), Id(), new string('x', ApplicationNote.BodyMaxLength + 1)));
    }

    [Fact]
    public void NoteMention_records_the_first_notification_only()
    {
        var mention = new NoteMention(Id(), Id());

        mention.MarkNotified();
        var notifiedAt = mention.NotifiedAt;
        mention.MarkNotified();

        Assert.NotNull(notifiedAt);
        Assert.Equal(notifiedAt, mention.NotifiedAt);
    }

    [Fact]
    public void PipelineStage_validates_and_updates()
    {
        var stage = new PipelineStage(Id(), "  Sàng lọc  ", 0, PipelineStageKind.Active, Id());

        Assert.Equal("Sàng lọc", stage.Name);
        Assert.Throws<ArgumentOutOfRangeException>(() => stage.Reorder(-1));
        stage.Reorder(2);
        stage.ChangeKind(PipelineStageKind.Hired);
        Assert.Equal(2, stage.SortOrder);
        Assert.Equal(PipelineStageKind.Hired, stage.Kind);
    }

    [Theory]
    [InlineData(HiringTeamRole.Owner, CollaborationAction.ManageTeam, true)]
    [InlineData(HiringTeamRole.Owner, CollaborationAction.ManageStages, true)]
    [InlineData(HiringTeamRole.Owner, CollaborationAction.EditNotes, true)]
    [InlineData(HiringTeamRole.Reviewer, CollaborationAction.EditNotes, true)]
    [InlineData(HiringTeamRole.Reviewer, CollaborationAction.AssignApplications, true)]
    [InlineData(HiringTeamRole.Reviewer, CollaborationAction.ManageTeam, false)]
    [InlineData(HiringTeamRole.Reviewer, CollaborationAction.ManageStages, false)]
    [InlineData(HiringTeamRole.Observer, CollaborationAction.ViewApplications, true)]
    [InlineData(HiringTeamRole.Observer, CollaborationAction.EditNotes, false)]
    [InlineData(HiringTeamRole.Observer, CollaborationAction.AssignApplications, false)]
    [InlineData(HiringTeamRole.Observer, CollaborationAction.ManageTeam, false)]
    public void HiringTeamPermissions_follow_the_role_matrix(
        HiringTeamRole role, CollaborationAction action, bool expected)
    {
        Assert.Equal(expected, HiringTeamPermissions.Can(role, action));
    }
}
