using System.Net;
using App.Api.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace App.Tests;

/// <summary>Who is on an application's mail thread, and who is taken off it (MCP-NFR-05).</summary>
public class ThreadAccessPostgresTests : CollaborationTestBase
{
    private static string Email(Caller caller) => FakeCompanyDirectory.EmailOf(caller.Id);

    private Task<System.Text.Json.JsonElement> SendMailAsync(Guid applicationId, Caller sender) =>
        ExpectAsync(HttpStatusCode.OK, HttpMethod.Post, $"/api/applications/{applicationId}/email", sender,
            new { subject = "Hello", body = "World" });

    private string[] LastParticipants() =>
        Factory.Notif.Sent.Last().GetProperty("participants").EnumerateArray()
            .Select(address => address.GetString()!).Order().ToArray();

    private static string[] Addresses(params Caller[] callers) => callers.Select(Email).Order().ToArray();

    /// <summary>Runs one delivery cycle and returns the (application, address) pairs revoked so far.</summary>
    private async Task<(Guid ApplicationId, string Email)[]> RevocationsAsync()
    {
        await Factory.Services.GetRequiredService<ThreadRevocationWorker>().RevokePendingAsync(default);
        return Factory.Notif.Revoked
            .SelectMany(call => call.GetProperty("emails").EnumerateArray()
                .Select(email => (call.GetProperty("applicationId").GetGuid(), email.GetString()!)))
            .Order()
            .ToArray();
    }

    private static (Guid, string)[] Expected(Guid applicationId, params Caller[] callers) =>
        callers.Select(caller => (applicationId, Email(caller))).Order().ToArray();

    [Fact]
    public async Task Mail_SharesTheThreadWithTheHiringTeamAssigneesPosterAndOwner()
    {
        Factory.CompanyDirectory.Add(Poster.Id, CompanyOwner.Id);
        var setup = await SeedTeamAsync();
        var bystander = Recruiter();
        await ExpectAsync(HttpStatusCode.Created, HttpMethod.Post,
            $"/api/applications/{setup.Application.Id}/assignments", setup.Reviewer,
            new { userId = setup.Outsider.Id });

        await SendMailAsync(setup.Application.Id, setup.Reviewer);

        Assert.Equal(
            Addresses(setup.TeamOwner, setup.Reviewer, setup.Observer, setup.Outsider, Poster, CompanyOwner),
            LastParticipants());
        Assert.DoesNotContain(Email(bystander), LastParticipants());
        Assert.DoesNotContain("an@example.test", LastParticipants());
    }

    [Fact]
    public async Task Mail_IsStillSentWithoutTheDirectory_SharedWithTheSenderOnly()
    {
        var setup = await SeedTeamAsync();
        Factory.CompanyDirectory.Down = true;

        await SendMailAsync(setup.Application.Id, setup.Reviewer);

        Assert.Equal(Addresses(setup.Reviewer), LastParticipants());
    }

    [Fact]
    public async Task RemovedMember_AndUnassignedRecruiter_AreTakenOffTheThread()
    {
        var setup = await SeedTeamAsync();
        var app = setup.Application.Id;
        await ExpectAsync(HttpStatusCode.Created, HttpMethod.Post,
            $"/api/applications/{app}/assignments", setup.Reviewer, new { userId = setup.Outsider.Id });
        await ExpectAsync(HttpStatusCode.Created, HttpMethod.Post,
            $"/api/applications/{app}/assignments", setup.Reviewer, new { userId = setup.Observer.Id });
        await SendMailAsync(app, setup.Reviewer);

        // Still a team member after being unassigned: keeps the thread.
        await ExpectAsync(HttpStatusCode.NoContent, HttpMethod.Delete,
            $"/api/applications/{app}/assignments/{setup.Observer.Id}", setup.Reviewer);
        Assert.Empty(await RevocationsAsync());

        await ExpectAsync(HttpStatusCode.NoContent, HttpMethod.Delete,
            $"/api/applications/{app}/assignments/{setup.Outsider.Id}", setup.Reviewer);
        Assert.Equal(Expected(app, setup.Outsider), await RevocationsAsync());

        await ExpectAsync(HttpStatusCode.NoContent, HttpMethod.Delete,
            $"/api/hiring-teams/{setup.TeamId}/members/{setup.Observer.Id}", setup.TeamOwner);
        Assert.Equal(Expected(app, setup.Outsider, setup.Observer), await RevocationsAsync());
        Assert.False(await WithDbAsync(db => db.ThreadParticipantGrants.AnyAsync(g => g.UserId == setup.Observer.Id)));
    }

    [Fact]
    public async Task LaterMail_DoesNotBringBackARemovedInterviewer()
    {
        var setup = await SeedTeamAsync();
        var interview = await ScheduleAsync(setup.Application.Id, setup.Reviewer);
        await ExpectAsync(HttpStatusCode.NoContent, HttpMethod.Delete,
            $"/api/hiring-teams/{setup.TeamId}/members/{setup.Reviewer.Id}", setup.TeamOwner);

        await ExpectAsync(HttpStatusCode.OK, HttpMethod.Put, $"/api/interviews/{interview}", setup.TeamOwner,
            new { startsAtUtc = InterviewStart.AddDays(1), durationMinutes = 45 });

        Assert.Contains(Email(setup.TeamOwner), LastParticipants());
        Assert.DoesNotContain(Email(setup.Reviewer), LastParticipants());
        Assert.Equal("an@example.test", Factory.Notif.Sent.Last().GetProperty("to").GetString());
    }

    [Fact]
    public async Task RemovedMember_WhoIsStillAssigned_KeepsThatThreadOnly()
    {
        var setup = await SeedTeamAsync();
        var kept = setup.Application.Id;
        var lost = (await SeedApplicationAsync(setup.Application.JobId)).Id;
        await ExpectAsync(HttpStatusCode.Created, HttpMethod.Post,
            $"/api/applications/{kept}/assignments", setup.TeamOwner, new { userId = setup.Reviewer.Id });
        await SendMailAsync(kept, setup.Reviewer);
        await SendMailAsync(lost, setup.Reviewer);

        await ExpectAsync(HttpStatusCode.NoContent, HttpMethod.Delete,
            $"/api/hiring-teams/{setup.TeamId}/members/{setup.Reviewer.Id}", setup.TeamOwner);

        Assert.Equal(Expected(lost, setup.Reviewer), await RevocationsAsync());
    }

    [Fact]
    public async Task FirstTeam_TakesOutsidersOffExistingThreads_AndAddingThemBackInTimeCancelsIt()
    {
        var application = await SeedApplicationAsync();
        var sender = Recruiter();
        var joiner = Recruiter();
        await SendMailAsync(application.Id, sender);
        await SendMailAsync(application.Id, joiner);
        Factory.Notif.RevocationFails = true;

        var team = await ExpectAsync(HttpStatusCode.Created, HttpMethod.Post,
            $"/api/jobs/{application.JobId}/hiring-teams", Poster, new { name = "Closed" });
        await ExpectAsync(HttpStatusCode.Created, HttpMethod.Post,
            $"/api/hiring-teams/{team.GetProperty("id").GetGuid()}/members", Poster, new { userId = joiner.Id });
        Factory.Notif.RevocationFails = false;

        Assert.Equal(Expected(application.Id, sender), await RevocationsAsync());
    }

    [Fact]
    public async Task DeletingTheOnlyTeam_ReopensTheJob_SoNobodyIsTakenOff()
    {
        var setup = await SeedTeamAsync();
        await SendMailAsync(setup.Application.Id, setup.Reviewer);

        await ExpectAsync(HttpStatusCode.NoContent, HttpMethod.Delete,
            $"/api/hiring-teams/{setup.TeamId}", setup.TeamOwner);

        Assert.Empty(await RevocationsAsync());
    }

    [Fact]
    public async Task FailedRevocation_IsKeptAndRetried()
    {
        var setup = await SeedTeamAsync();
        var app = setup.Application.Id;
        await SendMailAsync(app, setup.Reviewer);
        Factory.Notif.RevocationFails = true;

        await ExpectAsync(HttpStatusCode.NoContent, HttpMethod.Delete,
            $"/api/hiring-teams/{setup.TeamId}/members/{setup.Observer.Id}", setup.TeamOwner);
        Assert.Empty(await RevocationsAsync());
        var pending = await WithDbAsync(db => db.ThreadParticipantGrants
            .SingleAsync(grant => grant.UserId == setup.Observer.Id));
        Assert.NotNull(pending.RevokeRequestedAtUtc);
        Assert.True(pending.Attempts >= 1);

        Factory.Notif.RevocationFails = false;
        await WithDbAsync(db => db.ThreadParticipantGrants
            .Where(grant => grant.Id == pending.Id)
            .ExecuteUpdateAsync(set => set.SetProperty(grant => grant.NextAttemptAtUtc, (DateTime?)null)));

        Assert.Equal(Expected(app, setup.Observer), await RevocationsAsync());
    }

    [Fact]
    public async Task Subjects_LongerThanTheMailServiceAccepts_AreRefused()
    {
        var application = await SeedApplicationAsync();
        var subject = string.Concat(Enumerable.Repeat("{{recruiter_name}}", 11));

        await ExpectAsync(HttpStatusCode.OK, HttpMethod.Post, $"/api/applications/{application.Id}/email", Poster,
            new { subject = "Hi {{job_title}}", body = "b" });
        var response = await SendAsync(HttpMethod.Post, $"/api/applications/{application.Id}/email",
            Poster, new { subject = subject + subject.Length, body = "b" });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }
}
