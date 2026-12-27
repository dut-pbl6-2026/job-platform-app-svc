using System.Net;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace App.Tests;

/// <summary>Scorecards, the notif-svc email contract, idempotent retries and ICS revisions.</summary>
public class InterviewAndEmailPostgresTests : CollaborationTestBase
{
    private static object Scorecard(int score = 4, string recommendation = "Yes") => new
    {
        competencies = new[] { new { name = "C#", score } },
        notes = "solid",
        recommendation,
    };

    [Fact]
    public async Task Feedback_IsOnePerAuthor_VisibleToTheHiringTeam_NeverToTheCandidate()
    {
        var setup = await SeedTeamAsync();
        var interview = await ScheduleAsync(setup.Application.Id, setup.Reviewer);
        var url = $"/api/interviews/{interview}/feedback";

        var created = await ExpectAsync(HttpStatusCode.Created, HttpMethod.Put, url, setup.Reviewer, Scorecard());
        Assert.Equal(setup.Reviewer.Id, created.GetProperty("authorId").GetGuid());
        var revised = await ExpectAsync(HttpStatusCode.OK, HttpMethod.Put, url, setup.Reviewer,
            Scorecard(5, "StrongYes"));
        Assert.Equal(created.GetProperty("id").GetGuid(), revised.GetProperty("id").GetGuid());
        await ExpectAsync(HttpStatusCode.Created, HttpMethod.Put, url, setup.TeamOwner, Scorecard(2, "No"));

        var list = await ExpectAsync(HttpStatusCode.OK, HttpMethod.Get, url, setup.Observer);
        Assert.Equal(2, list.GetArrayLength());
        var mine = list.EnumerateArray().Single(f => f.GetProperty("authorId").GetGuid() == setup.Reviewer.Id);
        Assert.Equal("StrongYes", mine.GetProperty("recommendation").GetString());
        Assert.Equal(5, mine.GetProperty("competencies")[0].GetProperty("score").GetInt32());

        var candidate = new Caller(setup.Application.ApplicantId, "User");
        await ExpectAsync(HttpStatusCode.Forbidden, HttpMethod.Get, url, candidate);
        await ExpectAsync(HttpStatusCode.Forbidden, HttpMethod.Put, url, candidate, Scorecard());
        var own = await ExpectAsync(HttpStatusCode.OK, HttpMethod.Get, $"/api/interviews/{interview}", candidate);
        Assert.DoesNotContain("solid", own.GetRawText());
        Assert.DoesNotContain("recommendation", own.GetRawText(), StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(0, "Yes")]
    [InlineData(6, "Yes")]
    [InlineData(3, "Maybe")]
    [InlineData(3, "2")]
    public async Task Feedback_RejectsInvalidScorecards(int score, string recommendation)
    {
        var application = await SeedApplicationAsync();
        var interview = await ScheduleAsync(application.Id, Poster);

        await ExpectAsync(HttpStatusCode.BadRequest, HttpMethod.Put,
            $"/api/interviews/{interview}/feedback", Poster, Scorecard(score, recommendation));
    }

    [Fact]
    public async Task ApplicationEmail_CarriesTheContractFields_WithAStableKey()
    {
        var application = await SeedApplicationAsync();
        var url = $"/api/applications/{application.Id}/email";
        var body = new { subject = "Hello", body = "World" };

        var first = await ExpectAsync(HttpStatusCode.OK, HttpMethod.Post, url, Poster, body, "retry-1");
        await ExpectAsync(HttpStatusCode.OK, HttpMethod.Post, url, Poster, body, "retry-1");
        await ExpectAsync(HttpStatusCode.OK, HttpMethod.Post, url, Poster, body, "retry-2");

        Assert.Equal(Factory.Notif.ThreadId, first.GetProperty("threadId").GetGuid());
        var sent = Factory.Notif.Sent.ToArray();
        var keys = sent.Select(mail => mail.GetProperty("idempotencyKey").GetString()!).ToArray();
        Assert.Equal(keys[0], keys[1]);
        Assert.NotEqual(keys[0], keys[2]);
        Assert.All(keys, key => Assert.InRange(key.Length, 1, 128));
        Assert.Equal(application.Id, sent[0].GetProperty("applicationId").GetGuid());
        Assert.Equal(TestJobCompany.CompanyId, sent[0].GetProperty("companyId").GetGuid());
        Assert.Equal($"{Poster.Id}@example.test", sent[0].GetProperty("participants")[0].GetString());
        Assert.Equal("an@example.test", sent[0].GetProperty("to").GetString());
        await ExpectAsync(HttpStatusCode.BadRequest, HttpMethod.Post, url, Poster, body, new string('k', 201));
    }

    [Fact]
    public async Task InterviewMail_IsKeyedByRevision_AndCalendarSequenceAdvances()
    {
        var application = await SeedApplicationAsync();
        var created = await ExpectAsync(HttpStatusCode.Created, HttpMethod.Post, "/api/interviews", Poster,
            Schedule(application.Id));
        var id = created.GetProperty("interview").GetProperty("id").GetGuid();
        Assert.Equal(Factory.Notif.ThreadId, created.GetProperty("emailThreadId").GetGuid());
        var url = $"/api/interviews/{id}";

        async Task<string> CalendarAsync() =>
            await (await SendAsync(HttpMethod.Get, $"{url}/ics", Poster)).Content.ReadAsStringAsync();

        Assert.Contains("SEQUENCE:0", await CalendarAsync());
        await ExpectAsync(HttpStatusCode.OK, HttpMethod.Put, url, Poster,
            new { startsAtUtc = InterviewStart.AddDays(1), durationMinutes = 45 });
        Assert.Contains("SEQUENCE:1", await CalendarAsync());
        await ExpectAsync(HttpStatusCode.OK, HttpMethod.Put, url, Poster,
            new { startsAtUtc = InterviewStart.AddDays(2), durationMinutes = 45 });
        Assert.Contains("SEQUENCE:2", await CalendarAsync());
        await ExpectAsync(HttpStatusCode.OK, HttpMethod.Post, $"{url}/cancel", Poster);
        Assert.Contains("SEQUENCE:3", await CalendarAsync());

        var sent = Factory.Notif.Sent.ToArray();
        Assert.Equal(
            [$"interview-invite-{id}-0", $"interview-invite-{id}-1", $"interview-invite-{id}-2", $"interview-cancel-{id}-3"],
            sent.Select(mail => mail.GetProperty("idempotencyKey").GetString()));
        Assert.All(sent, mail =>
        {
            Assert.Equal("an@example.test", mail.GetProperty("to").GetString());
            Assert.Equal(application.Id, mail.GetProperty("applicationId").GetGuid());
            Assert.Equal(TestJobCompany.CompanyId, mail.GetProperty("companyId").GetGuid());
            Assert.NotEqual(0, mail.GetProperty("participants").GetArrayLength());
            Assert.Contains("BEGIN:VCALENDAR", mail.GetProperty("icsContent").GetString());
        });
    }

    [Fact]
    public async Task Interviews_OfOneApplication_CannotOverlap()
    {
        var application = await SeedApplicationAsync();
        await ExpectAsync(HttpStatusCode.Created, HttpMethod.Post, "/api/interviews", Poster, Schedule(application.Id));
        object At(int minutes) => new
        {
            applicationId = application.Id,
            startsAtUtc = InterviewStart.AddMinutes(minutes),
            durationMinutes = 45,
            mode = "online",
            sendInvite = false,
        };

        await ExpectAsync(HttpStatusCode.Conflict, HttpMethod.Post, "/api/interviews", Poster, At(15));
        var later = await ExpectAsync(HttpStatusCode.Created, HttpMethod.Post, "/api/interviews", Poster, At(24 * 60));
        await ExpectAsync(HttpStatusCode.Conflict, HttpMethod.Put,
            $"/api/interviews/{later.GetProperty("interview").GetProperty("id").GetGuid()}", Poster,
            new { startsAtUtc = InterviewStart.AddMinutes(-15), durationMinutes = 45, sendUpdate = false });
    }

    [Fact]
    public async Task Scheduling_WithAnIdempotencyKey_CreatesOneInterview()
    {
        var application = await SeedApplicationAsync();
        var other = await SeedApplicationAsync();

        var first = await ExpectAsync(HttpStatusCode.Created, HttpMethod.Post, "/api/interviews", Poster,
            Schedule(application.Id), "book-1");
        var replay = await ExpectAsync(HttpStatusCode.Created, HttpMethod.Post, "/api/interviews", Poster,
            Schedule(application.Id), "book-1");

        Assert.Equal(
            first.GetProperty("interview").GetProperty("id").GetGuid(),
            replay.GetProperty("interview").GetProperty("id").GetGuid());
        Assert.Equal(1, await WithDbAsync(db => db.Interviews.CountAsync()));
        Assert.Single(Factory.Notif.Sent.Select(mail => mail.GetProperty("idempotencyKey").GetString()).Distinct());
        await ExpectAsync(HttpStatusCode.Conflict, HttpMethod.Post, "/api/interviews", Poster,
            Schedule(other.Id), "book-1");
    }
}
