using System.Net;
using App.Core.Entities;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace App.Tests;

/// <summary>Who may see and change what (SRS COLLAB-01, COLLAB-02, COLLAB-06).</summary>
public class RecruiterAccessPostgresTests : CollaborationTestBase
{
    // ── Only recruiters of the caller's company can be named ──

    [Fact]
    public async Task NamingSomeoneOutsideTheCompany_IsRejectedEverywhere()
    {
        var application = await SeedApplicationAsync();
        var me = Recruiter();
        var stranger = Guid.NewGuid();
        var team = await ExpectAsync(HttpStatusCode.Created, HttpMethod.Post,
            $"/api/jobs/{application.JobId}/hiring-teams", Poster, new { name = "Backend" });
        var taskId = await CreateTaskAsync(application.Id, Poster);
        var base_ = $"/api/applications/{application.Id}";

        await ExpectAsync(HttpStatusCode.BadRequest, HttpMethod.Post, $"{base_}/tasks", Poster,
            new { title = "Call", assigneeId = stranger });
        await ExpectAsync(HttpStatusCode.BadRequest, HttpMethod.Post, $"/api/tasks/{taskId}/assign", Poster,
            new { userId = stranger });
        await ExpectAsync(HttpStatusCode.BadRequest, HttpMethod.Post, $"{base_}/assignments", Poster,
            new { userId = stranger });
        await ExpectAsync(HttpStatusCode.BadRequest, HttpMethod.Post,
            $"/api/hiring-teams/{team.GetProperty("id").GetGuid()}/members", Poster, new { userId = stranger });
        await ExpectAsync(HttpStatusCode.BadRequest, HttpMethod.Post, $"{base_}/notes", Poster,
            new { body = $"@[X]({stranger}) look" });

        var note = await ExpectAsync(HttpStatusCode.Created, HttpMethod.Post, $"{base_}/notes", Poster,
            new { body = "plain" });
        await ExpectAsync(HttpStatusCode.BadRequest, HttpMethod.Put,
            $"{base_}/notes/{note.GetProperty("id").GetGuid()}", Poster, new { body = $"@[X]({stranger})" });

        Assert.Equal(0, await WithDbAsync(db => db.ApplicationAssignments.CountAsync()));
        Assert.Equal(0, await WithDbAsync(db => db.NoteMentions.CountAsync()));
        Assert.Equal(1, await WithDbAsync(db => db.HiringTeamMembers.CountAsync()));
        Assert.Equal(TestJobCompany.PosterId,
            await WithDbAsync(db => db.RecruiterTasks.Select(task => task.AssigneeId).SingleAsync()));
        Assert.NotEqual(me.Id, stranger);
    }

    [Fact]
    public async Task Directory_IsReadWithTheInternalToken_AndExposedToRecruiters()
    {
        var me = Recruiter();

        var directory = await ExpectAsync(HttpStatusCode.OK, HttpMethod.Get, "/api/hiring-teams/directory", me);

        var member = directory.GetProperty("items").EnumerateArray().Single();
        Assert.Equal(me.Id, member.GetProperty("userId").GetGuid());
        Assert.NotEmpty(member.GetProperty("fullName").GetString()!);
        Assert.NotEmpty(member.GetProperty("email").GetString()!);
        Assert.Equal(
            $"/api/internal/companies/{TestJobCompany.CompanyId}/members", Factory.CompanyDirectory.LastPath);
        Assert.Equal($"Bearer {FakeCompanyDirectory.Token}", Factory.CompanyDirectory.LastAuthorization);
        await ExpectAsync(HttpStatusCode.Forbidden, HttpMethod.Get, "/api/hiring-teams/directory", Admin);
        await ExpectAsync(HttpStatusCode.Forbidden, HttpMethod.Get, "/api/hiring-teams/directory",
            new Caller(Guid.NewGuid(), "User"));
    }

    [Fact]
    public async Task DirectoryUnavailable_FailsClosed()
    {
        var application = await SeedApplicationAsync();
        var colleague = Recruiter();
        Factory.CompanyDirectory.Down = true;

        await ExpectAsync(HttpStatusCode.ServiceUnavailable, HttpMethod.Get, "/api/hiring-teams/directory", Poster);
        await ExpectAsync(HttpStatusCode.ServiceUnavailable, HttpMethod.Post,
            $"/api/applications/{application.Id}/assignments", Poster, new { userId = colleague.Id });
        await ExpectAsync(HttpStatusCode.ServiceUnavailable, HttpMethod.Post,
            $"/api/applications/{application.Id}/tasks", Poster, new { title = "t", assigneeId = colleague.Id });

        Assert.Equal(0, await WithDbAsync(db => db.ApplicationAssignments.CountAsync()));
        Assert.Equal(0, await WithDbAsync(db => db.RecruiterTasks.CountAsync()));
    }

    // ── Hiring team roles ──

    [Fact]
    public async Task OutsideTheTeam_ACompanyRecruiterCanNeitherReadNorWork()
    {
        var setup = await SeedTeamAsync();
        var app = setup.Application;
        var interview = await ScheduleAsync(app.Id, setup.Reviewer);
        var task = await CreateTaskAsync(app.Id, setup.Reviewer);
        var stage = await CreateStageAsync(app.JobId, "Screen", setup.TeamOwner);

        foreach (var url in new[]
                 {
                     $"/api/applications/{app.Id}",
                     $"/api/applications/{app.Id}/history",
                     $"/api/applications/{app.Id}/allowed-transitions",
                     $"/api/applications/job/{app.JobId}",
                     $"/api/applications/{app.Id}/notes",
                     $"/api/applications/{app.Id}/tasks",
                     $"/api/applications/{app.Id}/assignments",
                     $"/api/applications/{app.Id}/activity",
                     $"/api/jobs/{app.JobId}/activity",
                     $"/api/jobs/{app.JobId}/hiring-teams",
                     $"/api/jobs/{app.JobId}/pipeline-stages",
                     $"/api/jobs/{app.JobId}/checklist-templates",
                     $"/api/interviews/{interview}",
                     $"/api/interviews/{interview}/ics",
                     $"/api/interviews/{interview}/feedback",
                 })
        {
            await ExpectAsync(HttpStatusCode.Forbidden, HttpMethod.Get, url, setup.Outsider);
        }

        await AssertCannotWorkAsync(setup, setup.Outsider, interview, task, stage);
    }

    [Fact]
    public async Task Observer_ReadsEverythingAndChangesNothing()
    {
        var setup = await SeedTeamAsync();
        var app = setup.Application;
        var interview = await ScheduleAsync(app.Id, setup.Reviewer);
        var task = await CreateTaskAsync(app.Id, setup.Reviewer);
        var stage = await CreateStageAsync(app.JobId, "Screen", setup.TeamOwner);

        foreach (var url in new[]
                 {
                     $"/api/applications/{app.Id}",
                     $"/api/applications/job/{app.JobId}",
                     $"/api/applications/{app.Id}/notes",
                     $"/api/applications/{app.Id}/tasks",
                     $"/api/jobs/{app.JobId}/pipeline-stages",
                     $"/api/interviews/{interview}",
                     $"/api/interviews/{interview}/feedback",
                 })
        {
            await ExpectAsync(HttpStatusCode.OK, HttpMethod.Get, url, setup.Observer);
        }

        await AssertCannotWorkAsync(setup, setup.Observer, interview, task, stage);

        // Assigning an observer does not turn them into a writer.
        await ExpectAsync(HttpStatusCode.Created, HttpMethod.Post,
            $"/api/applications/{app.Id}/assignments", setup.Reviewer, new { userId = setup.Observer.Id });
        await ExpectAsync(HttpStatusCode.Forbidden, HttpMethod.Post,
            $"/api/applications/{app.Id}/notes", setup.Observer, new { body = "x" });
    }

    private async Task AssertCannotWorkAsync(
        TeamSetup setup, Caller caller, Guid interview, Guid task, Guid stage)
    {
        var app = setup.Application;
        var forbidden = HttpStatusCode.Forbidden;
        var base_ = $"/api/applications/{app.Id}";

        await ExpectAsync(forbidden, HttpMethod.Put, $"{base_}/status", caller, new { status = "reviewed" });
        await ExpectAsync(forbidden, HttpMethod.Put, $"{base_}/stage", caller, new { stageId = stage });
        await ExpectAsync(forbidden, HttpMethod.Post, $"{base_}/email", caller, new { subject = "s", body = "b" });
        await ExpectAsync(forbidden, HttpMethod.Post, $"{base_}/notes", caller, new { body = "x" });
        await ExpectAsync(forbidden, HttpMethod.Post, $"{base_}/tasks", caller, new { title = "x" });
        await ExpectAsync(forbidden, HttpMethod.Post, $"{base_}/assignments", caller, new { userId = caller.Id });
        await ExpectAsync(forbidden, HttpMethod.Post, $"/api/tasks/{task}/complete", caller);
        await ExpectAsync(forbidden, HttpMethod.Put, $"/api/tasks/{task}", caller, new { title = "x" });
        await ExpectAsync(forbidden, HttpMethod.Delete, $"/api/tasks/{task}", caller);
        await ExpectAsync(forbidden, HttpMethod.Post, $"/api/tasks/{task}/checklist", caller, new { label = "x" });
        await ExpectAsync(forbidden, HttpMethod.Post, "/api/interviews", caller, Schedule(app.Id, false));
        await ExpectAsync(forbidden, HttpMethod.Put, $"/api/interviews/{interview}", caller,
            new { startsAtUtc = InterviewStart.AddDays(1), durationMinutes = 30 });
        await ExpectAsync(forbidden, HttpMethod.Post, $"/api/interviews/{interview}/cancel", caller);
        await ExpectAsync(forbidden, HttpMethod.Put, $"/api/interviews/{interview}/feedback", caller,
            new { recommendation = "Yes", competencies = new[] { new { name = "C#", score = 4 } } });
        await ExpectAsync(forbidden, HttpMethod.Post, $"/api/jobs/{app.JobId}/pipeline-stages", caller,
            new { name = "Other" });
        await ExpectAsync(forbidden, HttpMethod.Post, $"/api/hiring-teams/{setup.TeamId}/members", caller,
            new { userId = caller.Id });
        Assert.Empty(Factory.Notif.Sent);
    }

    [Fact]
    public async Task Reviewer_WorksApplications_ButDoesNotManageTheTeamOrPipeline()
    {
        var setup = await SeedTeamAsync();
        var app = setup.Application;

        await ExpectAsync(HttpStatusCode.Created, HttpMethod.Post,
            $"/api/applications/{app.Id}/notes", setup.Reviewer, new { body = "x" });
        await ExpectAsync(HttpStatusCode.OK, HttpMethod.Put,
            $"/api/applications/{app.Id}/status", setup.Reviewer, new { status = "reviewed" });
        await ScheduleAsync(app.Id, setup.Reviewer);

        var members = $"/api/hiring-teams/{setup.TeamId}/members";
        await ExpectAsync(HttpStatusCode.Forbidden, HttpMethod.Post, members, setup.Reviewer,
            new { userId = setup.Outsider.Id });
        await ExpectAsync(HttpStatusCode.Forbidden, HttpMethod.Put, $"{members}/{setup.Reviewer.Id}",
            setup.Reviewer, new { role = "Owner" });
        await ExpectAsync(HttpStatusCode.Forbidden, HttpMethod.Delete, $"{members}/{setup.Observer.Id}",
            setup.Reviewer);
        await ExpectAsync(HttpStatusCode.Forbidden, HttpMethod.Put, $"/api/hiring-teams/{setup.TeamId}",
            setup.Reviewer, new { name = "x" });
        await ExpectAsync(HttpStatusCode.Forbidden, HttpMethod.Delete, $"/api/hiring-teams/{setup.TeamId}",
            setup.Reviewer);
        await ExpectAsync(HttpStatusCode.Forbidden, HttpMethod.Post, $"/api/jobs/{app.JobId}/hiring-teams",
            setup.Reviewer, new { name = "mine" });
        await ExpectAsync(HttpStatusCode.Forbidden, HttpMethod.Post, $"/api/jobs/{app.JobId}/pipeline-stages",
            setup.Reviewer, new { name = "x" });
        await ExpectAsync(HttpStatusCode.Forbidden, HttpMethod.Post, $"/api/jobs/{app.JobId}/checklist-templates",
            setup.Reviewer, new { name = "x", items = new[] { new { label = "a" } } });
    }

    [Fact]
    public async Task PosterAndCompanyOwner_WorkTheJobWithoutBeingMembers()
    {
        var setup = await SeedTeamAsync();
        var app = setup.Application;

        foreach (var caller in new[] { Poster, CompanyOwner })
        {
            await ExpectAsync(HttpStatusCode.OK, HttpMethod.Get, $"/api/applications/{app.Id}", caller);
            await ExpectAsync(HttpStatusCode.Created, HttpMethod.Post,
                $"/api/applications/{app.Id}/notes", caller, new { body = "x" });
            await ExpectAsync(HttpStatusCode.Created, HttpMethod.Post,
                $"/api/jobs/{app.JobId}/pipeline-stages", caller, new { name = $"Stage {caller.Id}" });
        }

        // Only team owners and the company owner manage the team: the poster does not.
        await ExpectAsync(HttpStatusCode.Forbidden, HttpMethod.Post,
            $"/api/hiring-teams/{setup.TeamId}/members", Poster, new { userId = setup.Outsider.Id });
    }

    [Fact]
    public async Task Assignee_IsAdmittedToThatApplicationOnly()
    {
        var setup = await SeedTeamAsync();
        var app = setup.Application;
        var other = await SeedApplicationAsync(app.JobId);
        await ExpectAsync(HttpStatusCode.Created, HttpMethod.Post,
            $"/api/applications/{app.Id}/assignments", setup.Reviewer, new { userId = setup.Outsider.Id });

        await ExpectAsync(HttpStatusCode.OK, HttpMethod.Get, $"/api/applications/{app.Id}", setup.Outsider);
        await ExpectAsync(HttpStatusCode.Created, HttpMethod.Post,
            $"/api/applications/{app.Id}/notes", setup.Outsider, new { body = "x" });
        await ScheduleAsync(app.Id, setup.Outsider);
        await ExpectAsync(HttpStatusCode.Forbidden, HttpMethod.Get, $"/api/applications/{other.Id}", setup.Outsider);
        await ExpectAsync(HttpStatusCode.Forbidden, HttpMethod.Post,
            $"/api/applications/{other.Id}/notes", setup.Outsider, new { body = "x" });

        var list = await ExpectAsync(HttpStatusCode.OK, HttpMethod.Get,
            $"/api/applications/job/{app.JobId}", setup.Outsider);
        Assert.Equal([app.Id], Ids(list.GetProperty("items")));
        Assert.Equal(1, list.GetProperty("total").GetInt32());
    }

    [Fact]
    public async Task WithoutATeam_AnyCompanyRecruiterWorksTheJob()
    {
        var application = await SeedApplicationAsync();
        var me = Recruiter();

        await ExpectAsync(HttpStatusCode.Created, HttpMethod.Post,
            $"/api/applications/{application.Id}/notes", me, new { body = "x" });
        await CreateStageAsync(application.JobId, "Screen", me);
        await ExpectAsync(HttpStatusCode.OK, HttpMethod.Put,
            $"/api/applications/{application.Id}/status", me, new { status = "reviewed" });
    }

    [Fact]
    public async Task FirstTeam_IsStartedByThePosterOrCompanyOwnerOnly()
    {
        var application = await SeedApplicationAsync();
        var url = $"/api/jobs/{application.JobId}/hiring-teams";

        await ExpectAsync(HttpStatusCode.Forbidden, HttpMethod.Post, url, Recruiter(), new { name = "x" });
        await ExpectAsync(HttpStatusCode.Created, HttpMethod.Post, url, Poster, new { name = "x" });
        await ExpectAsync(HttpStatusCode.Created, HttpMethod.Post, url, CompanyOwner, new { name = "y" });
    }

    [Fact]
    public async Task TeamOwner_RenamesChangesRolesAndDeletes_KeepingAnOwner()
    {
        var setup = await SeedTeamAsync();
        var team = $"/api/hiring-teams/{setup.TeamId}";
        var owner = setup.TeamOwner;

        var renamed = await ExpectAsync(HttpStatusCode.OK, HttpMethod.Put, team, owner, new { name = "Platform" });
        Assert.Equal("Platform", renamed.GetProperty("name").GetString());

        var changed = await ExpectAsync(HttpStatusCode.OK, HttpMethod.Put,
            $"{team}/members/{setup.Observer.Id}", owner, new { role = "Reviewer" });
        Assert.Equal("Reviewer", changed.GetProperty("role").GetString());
        await ExpectAsync(HttpStatusCode.Created, HttpMethod.Post,
            $"/api/applications/{setup.Application.Id}/notes", setup.Observer, new { body = "now I can" });

        await ExpectAsync(HttpStatusCode.BadRequest, HttpMethod.Put,
            $"{team}/members/{setup.Observer.Id}", owner, new { role = "7" });
        await ExpectAsync(HttpStatusCode.NotFound, HttpMethod.Put,
            $"{team}/members/{Guid.NewGuid()}", owner, new { role = "Owner" });

        // The creator (company owner) and teamOwner are the two owners; the last one stays.
        await ExpectAsync(HttpStatusCode.NoContent, HttpMethod.Delete, $"{team}/members/{CompanyOwner.Id}", owner);
        await ExpectAsync(HttpStatusCode.Conflict, HttpMethod.Put,
            $"{team}/members/{owner.Id}", owner, new { role = "Reviewer" });
        await ExpectAsync(HttpStatusCode.Conflict, HttpMethod.Delete, $"{team}/members/{owner.Id}", owner);

        await ExpectAsync(HttpStatusCode.NoContent, HttpMethod.Delete, team, owner);
        Assert.Equal(0, await WithDbAsync(db => db.HiringTeamMembers.CountAsync()));
    }

    // ── Other companies and administrators ──

    [Fact]
    public async Task AnotherCompany_GetsNotFoundEverywhere()
    {
        var setup = await SeedTeamAsync();
        var app = setup.Application;
        var interview = await ScheduleAsync(app.Id, setup.Reviewer);
        var task = await CreateTaskAsync(app.Id, setup.Reviewer);
        var stage = await CreateStageAsync(app.JobId, "Screen", setup.TeamOwner);
        var template = (await ExpectAsync(HttpStatusCode.Created, HttpMethod.Post,
            $"/api/jobs/{app.JobId}/checklist-templates", setup.TeamOwner,
            new { name = "t", items = new[] { new { label = "a" } } })).GetProperty("id").GetGuid();
        var foreigner = ForeignRecruiter();
        var base_ = $"/api/applications/{app.Id}";
        var notFound = HttpStatusCode.NotFound;

        foreach (var url in new[]
                 {
                     base_, $"{base_}/notes", $"{base_}/tasks", $"{base_}/assignments", $"{base_}/activity",
                     $"/api/applications/job/{app.JobId}", $"/api/jobs/{app.JobId}/hiring-teams",
                     $"/api/jobs/{app.JobId}/pipeline-stages", $"/api/jobs/{app.JobId}/activity",
                     $"/api/jobs/{app.JobId}/checklist-templates", $"/api/interviews/{interview}",
                     $"/api/interviews/{interview}/ics", $"/api/interviews/{interview}/feedback",
                 })
        {
            await ExpectAsync(notFound, HttpMethod.Get, url, foreigner);
        }

        await ExpectAsync(notFound, HttpMethod.Put, $"{base_}/status", foreigner, new { status = "reviewed" });
        await ExpectAsync(notFound, HttpMethod.Put, $"{base_}/stage", foreigner, new { stageId = stage });
        await ExpectAsync(notFound, HttpMethod.Post, $"{base_}/email", foreigner, new { subject = "s", body = "b" });
        await ExpectAsync(notFound, HttpMethod.Post, $"{base_}/notes", foreigner, new { body = "x" });
        await ExpectAsync(notFound, HttpMethod.Post, "/api/interviews", foreigner, Schedule(app.Id, false));
        await ExpectAsync(notFound, HttpMethod.Post, $"/api/interviews/{interview}/cancel", foreigner);
        await ExpectAsync(notFound, HttpMethod.Post, $"/api/tasks/{task}/complete", foreigner);
        await ExpectAsync(notFound, HttpMethod.Put, $"/api/pipeline-stages/{stage}", foreigner, new { name = "x" });
        await ExpectAsync(notFound, HttpMethod.Delete, $"/api/checklist-templates/{template}", foreigner);
        await ExpectAsync(notFound, HttpMethod.Delete, $"/api/hiring-teams/{setup.TeamId}", foreigner);

        var interviews = await ExpectAsync(HttpStatusCode.OK, HttpMethod.Get, "/api/interviews", foreigner);
        Assert.Equal(0, interviews.GetArrayLength());
    }

    [Fact]
    public async Task Admin_KeepsOnlyWhatTheEarlierEndpointsAllowed()
    {
        var setup = await SeedTeamAsync();
        var app = setup.Application;
        var interview = await ScheduleAsync(app.Id, setup.Reviewer);
        var task = await CreateTaskAsync(app.Id, setup.Reviewer);

        await ExpectAsync(HttpStatusCode.OK, HttpMethod.Get, $"/api/applications/{app.Id}", Admin);
        await ExpectAsync(HttpStatusCode.OK, HttpMethod.Get, $"/api/applications/job/{app.JobId}", Admin);
        await ExpectAsync(HttpStatusCode.OK, HttpMethod.Get, $"/api/interviews/{interview}", Admin);

        foreach (var url in new[]
                 {
                     $"/api/applications/{app.Id}/notes", $"/api/applications/{app.Id}/tasks",
                     $"/api/applications/{app.Id}/activity", $"/api/jobs/{app.JobId}/hiring-teams",
                     "/api/tasks/mine", $"/api/interviews/{interview}/feedback",
                 })
        {
            await ExpectAsync(HttpStatusCode.Forbidden, HttpMethod.Get, url, Admin);
        }

        await ExpectAsync(HttpStatusCode.Forbidden, HttpMethod.Post, $"/api/tasks/{task}/complete", Admin);
    }

    // ── Interviews ──

    [Fact]
    public async Task Colleagues_ReadRescheduleAndCancelInterviews_WithinTheTeamRules()
    {
        var setup = await SeedTeamAsync();
        var interview = await ScheduleAsync(setup.Application.Id, setup.Reviewer);
        var url = $"/api/interviews/{interview}";

        await ExpectAsync(HttpStatusCode.OK, HttpMethod.Get, url, setup.TeamOwner);
        await ExpectAsync(HttpStatusCode.OK, HttpMethod.Put, url, setup.TeamOwner,
            new { startsAtUtc = InterviewStart.AddDays(1), durationMinutes = 30, sendUpdate = false });
        await ExpectAsync(HttpStatusCode.OK, HttpMethod.Post, $"{url}/cancel", CompanyOwner,
            new { sendUpdate = false });
    }

    [Fact]
    public async Task InterviewList_ShowsWhatTheCallerMayRead()
    {
        var setup = await SeedTeamAsync();
        var teamInterview = await ScheduleAsync(setup.Application.Id, setup.Reviewer);
        var open = await SeedApplicationAsync();
        var openInterview = await ScheduleAsync(open.Id, setup.Outsider);

        async Task<Guid[]> ListAsync(Caller caller, string query = "") =>
            Ids(await ExpectAsync(HttpStatusCode.OK, HttpMethod.Get, "/api/interviews" + query, caller))
                .Order().ToArray();

        var both = new[] { teamInterview, openInterview }.Order().ToArray();
        Assert.Equal(both, await ListAsync(setup.Observer));
        Assert.Equal(both, await ListAsync(CompanyOwner));
        Assert.Equal([openInterview], await ListAsync(setup.Outsider));
        Assert.Equal([openInterview], await ListAsync(setup.Outsider, "?mine=true"));
        Assert.Empty(await ListAsync(setup.Observer, "?mine=true"));
        Assert.Equal([teamInterview], await ListAsync(CompanyOwner, $"?jobId={setup.Application.JobId}"));
        Assert.Equal(both, await ListAsync(Admin));
        Assert.Equal([teamInterview], await ListAsync(new Caller(setup.Application.ApplicantId, "User")));

        await ExpectAsync(HttpStatusCode.Created, HttpMethod.Post,
            $"/api/applications/{setup.Application.Id}/assignments", setup.Reviewer,
            new { userId = setup.Outsider.Id });
        Assert.Equal(both, await ListAsync(setup.Outsider));
    }

    [Fact]
    public async Task Candidate_ReadsOwnInterview_ButNobodyElses()
    {
        var application = await SeedApplicationAsync();
        var interview = await ScheduleAsync(application.Id, Poster);
        var candidate = new Caller(application.ApplicantId, "User");

        await ExpectAsync(HttpStatusCode.OK, HttpMethod.Get, $"/api/interviews/{interview}", candidate);
        await ExpectAsync(HttpStatusCode.OK, HttpMethod.Get, $"/api/interviews/{interview}/ics", candidate);
        await ExpectAsync(HttpStatusCode.Forbidden, HttpMethod.Get, $"/api/interviews/{interview}",
            new Caller(Guid.NewGuid(), "User"));
        await ExpectAsync(HttpStatusCode.Forbidden, HttpMethod.Post, $"/api/interviews/{interview}/cancel", candidate);
    }

    // ── Task queue ──

    [Fact]
    public async Task MyTasks_DropsOtherCompaniesAndJobsTheTeamClosedToTheCaller()
    {
        var me = Recruiter();
        var open = await SeedApplicationAsync();
        var openTask = await CreateTaskAsync(open.Id, me);
        var teamJob = await SeedApplicationAsync();
        var assignedOnTeamJob = await SeedApplicationAsync(teamJob.JobId);
        var closedTask = await CreateTaskAsync(teamJob.Id, me);
        var assignedTask = await CreateTaskAsync(assignedOnTeamJob.Id, me);

        async Task<Guid[]> MineAsync(Caller caller) =>
            Ids((await ExpectAsync(HttpStatusCode.OK, HttpMethod.Get, "/api/tasks/mine", caller))
                .GetProperty("items")).Order().ToArray();

        Assert.Equal(new[] { openTask, closedTask, assignedTask }.Order(), await MineAsync(me));

        await ExpectAsync(HttpStatusCode.Created, HttpMethod.Post,
            $"/api/jobs/{teamJob.JobId}/hiring-teams", Poster, new { name = "Closed" });
        await ExpectAsync(HttpStatusCode.Created, HttpMethod.Post,
            $"/api/applications/{assignedOnTeamJob.Id}/assignments", Poster, new { userId = me.Id });

        Assert.Equal(new[] { openTask, assignedTask }.Order(), await MineAsync(me));
        // The same user after moving to another company sees none of them.
        Assert.Empty(await MineAsync(new Caller(me.Id, CompanyId: TestJobCompany.OtherCompanyId)));
    }

    [Fact]
    public async Task TaskAssignee_MustBeAbleToWorkTheApplication()
    {
        var setup = await SeedTeamAsync();
        var app = setup.Application;
        var task = await CreateTaskAsync(app.Id, setup.Reviewer);
        var assign = $"/api/tasks/{task}/assign";

        await ExpectAsync(HttpStatusCode.BadRequest, HttpMethod.Post, assign, setup.Reviewer,
            new { userId = setup.Outsider.Id });
        await ExpectAsync(HttpStatusCode.BadRequest, HttpMethod.Post, assign, setup.Reviewer,
            new { userId = setup.Observer.Id });
        await ExpectAsync(HttpStatusCode.OK, HttpMethod.Post, assign, setup.Reviewer,
            new { userId = setup.TeamOwner.Id });
        Assert.Equal(TaskVisibility.Team,
            await WithDbAsync(db => db.RecruiterTasks.Select(t => t.Visibility).SingleAsync()));
    }
}
