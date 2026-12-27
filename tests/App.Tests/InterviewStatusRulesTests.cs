using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using App.Core.Entities;
using App.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace App.Tests;

/// <summary>
/// Interviews follow the application: only an open application can be invited, one upcoming interview
/// at a time, and rejecting a candidate calls off the interviews still ahead of them.
/// </summary>
public class InterviewStatusRulesTests : IDisposable
{
    private readonly ApplicationApiFactory _factory;
    private readonly List<JsonElement> _mails = [];
    private readonly Guid _recruiterId = Guid.NewGuid();

    public InterviewStatusRulesTests()
    {
        _factory = new ApplicationApiFactory
        {
            MailResponder = request =>
            {
                var body = request.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
                lock (_mails)
                    _mails.Add(JsonDocument.Parse(body).RootElement.Clone());
                return new HttpResponseMessage(HttpStatusCode.Accepted);
            },
        };
    }

    public void Dispose() => _factory.Dispose();

    private HttpClient Recruiter()
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-User-Id", _recruiterId.ToString());
        client.DefaultRequestHeaders.Add("X-User-Role", "Recruiter");
        client.DefaultRequestHeaders.Add("X-User-Company", TestJobCompany.CompanyId.ToString());
        client.DefaultRequestHeaders.Add("X-User-Email", "recruiter@example.test");
        return client;
    }

    private async Task<Guid> SeedApplicationAsync(params ApplicationStatus[] path)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await db.Database.EnsureCreatedAsync();
        var application = new Application(
            Guid.NewGuid(), Guid.NewGuid(), "/api/applications/cv/seed.pdf", "cover",
            "Nguyễn Văn An", "candidate@example.test");
        foreach (var step in path)
            application.UpdateStatus(step, _recruiterId);
        db.Applications.Add(application);
        await db.SaveChangesAsync();
        return application.Id;
    }

    private static Task<HttpResponseMessage> ScheduleAsync(HttpClient client, Guid applicationId, DateTime? start = null) =>
        client.PostAsJsonAsync("/api/interviews", new
        {
            applicationId,
            startsAtUtc = start ?? DateTime.UtcNow.AddDays(3).Date.AddHours(2),
            durationMinutes = 45,
            mode = "online",
            location = "https://meet.example.test/room",
            sendInvite = true,
        });

    private static async Task<string?> ErrorCodeAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        return body.TryGetProperty("errorCode", out var code) ? code.GetString() : null;
    }

    public static TheoryData<ApplicationStatus[]> OpenPaths => new()
    {
        Array.Empty<ApplicationStatus>(),
        new[] { ApplicationStatus.Reviewed },
        new[] { ApplicationStatus.Reviewed, ApplicationStatus.Shortlisted },
    };

    [Theory]
    [MemberData(nameof(OpenPaths))]
    public async Task An_open_application_can_be_invited(ApplicationStatus[] path)
    {
        var response = await ScheduleAsync(Recruiter(), await SeedApplicationAsync(path));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    public static TheoryData<ApplicationStatus[]> DecidedPaths => new()
    {
        new[] { ApplicationStatus.Rejected },
        new[] { ApplicationStatus.Reviewed, ApplicationStatus.Shortlisted, ApplicationStatus.Accepted },
    };

    [Theory]
    [MemberData(nameof(DecidedPaths))]
    public async Task A_decided_application_cannot_be_invited(ApplicationStatus[] path)
    {
        var response = await ScheduleAsync(Recruiter(), await SeedApplicationAsync(path));

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("APPLICATION_NOT_INTERVIEWABLE", await ErrorCodeAsync(response));
        Assert.Empty(_mails);
    }

    [Fact]
    public async Task A_second_invite_for_the_same_time_is_refused()
    {
        var client = Recruiter();
        var applicationId = await SeedApplicationAsync(ApplicationStatus.Reviewed);
        var startsAt = new DateTime(DateTime.UtcNow.Year + 1, 3, 1, 9, 0, 0, DateTimeKind.Utc);
        Assert.Equal(HttpStatusCode.Created, (await ScheduleAsync(client, applicationId, startsAt)).StatusCode);

        var second = await ScheduleAsync(client, applicationId, startsAt);

        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        Assert.Equal("INTERVIEW_ALREADY_SCHEDULED", await ErrorCodeAsync(second));
        Assert.Single(_mails);
    }

    private static readonly DateTime Nine =
        new(DateTime.UtcNow.Year + 1, 3, 1, 9, 0, 0, DateTimeKind.Utc);

    private static async Task<Guid> InterviewIdAsync(HttpResponseMessage created)
    {
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var body = await created.Content.ReadFromJsonAsync<JsonElement>();
        return body.GetProperty("interview").GetProperty("id").GetGuid();
    }

    private static Task<HttpResponseMessage> MoveAsync(HttpClient client, Guid id, DateTime start, int minutes = 45) =>
        client.PutAsJsonAsync($"/api/interviews/{id}", new { startsAtUtc = start, durationMinutes = minutes, sendUpdate = false });

    // Every interview here lasts 45 minutes and one is already booked at 09:00.
    [Theory]
    [InlineData(-44, false)]
    [InlineData(30, false)]
    [InlineData(44, false)]
    [InlineData(-45, true)]
    [InlineData(45, true)]
    public async Task An_interview_cannot_overlap_another_of_the_same_application(int minutesFromNine, bool allowed)
    {
        var client = Recruiter();
        var applicationId = await SeedApplicationAsync(ApplicationStatus.Reviewed);
        await InterviewIdAsync(await ScheduleAsync(client, applicationId, Nine));

        var second = await ScheduleAsync(client, applicationId, Nine.AddMinutes(minutesFromNine));

        Assert.Equal(allowed ? HttpStatusCode.Created : HttpStatusCode.Conflict, second.StatusCode);
        if (!allowed)
            Assert.Equal("INTERVIEW_ALREADY_SCHEDULED", await ErrorCodeAsync(second));
    }

    [Theory]
    [InlineData(0, 45)]
    [InlineData(60, 45)]
    [InlineData(-30, 45)]
    [InlineData(-60, 90)]
    public async Task An_interview_cannot_be_moved_over_another(int minutesFromNine, int duration)
    {
        var client = Recruiter();
        var applicationId = await SeedApplicationAsync(ApplicationStatus.Reviewed);
        await InterviewIdAsync(await ScheduleAsync(client, applicationId, Nine));
        await InterviewIdAsync(await ScheduleAsync(client, applicationId, Nine.AddMinutes(60)));
        var moved = await InterviewIdAsync(await ScheduleAsync(client, applicationId, Nine.AddDays(1)));

        var response = await MoveAsync(client, moved, Nine.AddMinutes(minutesFromNine), duration);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("INTERVIEW_ALREADY_SCHEDULED", await ErrorCodeAsync(response));
        var kept = await client.GetFromJsonAsync<JsonElement>($"/api/interviews/{moved}");
        Assert.Equal(Nine.AddDays(1), kept.GetProperty("startsAtUtc").GetDateTime().ToUniversalTime());
    }

    [Fact]
    public async Task An_interview_can_be_moved_within_its_own_time()
    {
        var client = Recruiter();
        var id = await InterviewIdAsync(await ScheduleAsync(client, await SeedApplicationAsync(), Nine));

        Assert.Equal(HttpStatusCode.OK, (await MoveAsync(client, id, Nine.AddMinutes(15))).StatusCode);
    }

    [Fact]
    public async Task Another_candidate_can_be_interviewed_at_the_same_time()
    {
        var client = Recruiter();
        await InterviewIdAsync(await ScheduleAsync(client, await SeedApplicationAsync(), Nine));

        await InterviewIdAsync(await ScheduleAsync(client, await SeedApplicationAsync(), Nine));
    }

    // Interviews that already overlap (saved before the rule) must still be able to send their invite again.
    [Fact]
    public async Task Sending_again_without_a_new_time_is_not_an_overlap()
    {
        var client = Recruiter();
        var applicationId = await SeedApplicationAsync(ApplicationStatus.Reviewed);
        var first = await InterviewIdAsync(await ScheduleAsync(client, applicationId, Nine));
        var second = await InterviewIdAsync(await ScheduleAsync(client, applicationId, Nine.AddDays(1)));
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            (await db.Interviews.FindAsync(second))!.Reschedule(Nine, 45);
            await db.SaveChangesAsync();
        }

        Assert.Equal(HttpStatusCode.OK, (await MoveAsync(client, first, Nine)).StatusCode);
    }

    [Theory]
    [InlineData("location", 300)]
    [InlineData("notes", 2000)]
    public async Task Text_too_long_to_keep_is_refused_not_cut(string field, int limit)
    {
        var client = Recruiter();
        var applicationId = await SeedApplicationAsync(ApplicationStatus.Reviewed);
        Task<HttpResponseMessage> PostAsync(int length, int day) => client.PostAsJsonAsync("/api/interviews", new Dictionary<string, object>
        {
            ["applicationId"] = applicationId,
            ["startsAtUtc"] = Nine.AddDays(day),
            ["durationMinutes"] = 45,
            ["mode"] = "online",
            ["sendInvite"] = false,
            [field] = $" {new string('a', length)} ",
        });

        var refused = await PostAsync(limit + 1, 0);
        var kept = await PostAsync(limit, 1);

        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        var body = await refused.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(body.GetProperty("errors").TryGetProperty(field, out _));
        Assert.Equal(HttpStatusCode.Created, kept.StatusCode);
        var saved = (await kept.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("interview");
        Assert.Equal(limit, saved.GetProperty(field).GetString()!.Length);
    }

    [Fact]
    public async Task A_later_round_can_be_booked_ahead()
    {
        var client = Recruiter();
        var applicationId = await SeedApplicationAsync(ApplicationStatus.Reviewed);
        Assert.Equal(HttpStatusCode.Created, (await ScheduleAsync(client, applicationId)).StatusCode);

        var second = await ScheduleAsync(client, applicationId, DateTime.UtcNow.AddDays(30));

        Assert.Equal(HttpStatusCode.Created, second.StatusCode);
        Assert.Equal(2, _mails.Count);
    }

    [Fact]
    public async Task A_cancelled_interview_does_not_block_a_new_one()
    {
        var client = Recruiter();
        var applicationId = await SeedApplicationAsync(ApplicationStatus.Reviewed);
        var first = await (await ScheduleAsync(client, applicationId)).Content.ReadFromJsonAsync<JsonElement>();
        var id = first.GetProperty("interview").GetProperty("id").GetGuid();
        (await client.PostAsJsonAsync($"/api/interviews/{id}/cancel", new { sendUpdate = false })).EnsureSuccessStatusCode();

        var again = await ScheduleAsync(client, applicationId, DateTime.UtcNow.AddDays(5));

        Assert.Equal(HttpStatusCode.Created, again.StatusCode);
    }

    [Fact]
    public async Task Rejecting_a_candidate_cancels_their_upcoming_interview_and_tells_the_calendar()
    {
        var client = Recruiter();
        var applicationId = await SeedApplicationAsync(ApplicationStatus.Reviewed);
        (await ScheduleAsync(client, applicationId)).EnsureSuccessStatusCode();
        _mails.Clear();

        var response = await client.PutAsJsonAsync($"/api/applications/{applicationId}/status", new { status = "rejected" });

        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(1, body.GetProperty("cancelled_interviews").GetInt32());
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Equal(InterviewStatus.Cancelled, (await db.Interviews.SingleAsync(i => i.ApplicationId == applicationId)).Status);
        var mail = Assert.Single(_mails);
        Assert.Contains("METHOD:CANCEL", mail.GetProperty("icsContent").GetString());
    }

    [Fact]
    public async Task Moving_a_candidate_forward_keeps_their_interview()
    {
        var client = Recruiter();
        var applicationId = await SeedApplicationAsync(ApplicationStatus.Reviewed);
        (await ScheduleAsync(client, applicationId)).EnsureSuccessStatusCode();

        var response = await client.PutAsJsonAsync($"/api/applications/{applicationId}/status", new { status = "shortlisted" });

        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(0, body.GetProperty("cancelled_interviews").GetInt32());
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Equal(InterviewStatus.Scheduled, (await db.Interviews.SingleAsync(i => i.ApplicationId == applicationId)).Status);
    }

    [Fact]
    public async Task An_interview_reports_when_it_last_changed()
    {
        // The bell orders interview items by updatedAt, so a cancellation shows up as new.
        var client = Recruiter();
        var created = await (await ScheduleAsync(client, await SeedApplicationAsync())).Content.ReadFromJsonAsync<JsonElement>();
        var id = created.GetProperty("interview").GetProperty("id").GetGuid();
        var createdAt = created.GetProperty("interview").GetProperty("updatedAt").GetDateTime();

        var cancelled = await (await client.PostAsJsonAsync($"/api/interviews/{id}/cancel", new { sendUpdate = false }))
            .Content.ReadFromJsonAsync<JsonElement>();

        Assert.True(cancelled.GetProperty("interview").GetProperty("updatedAt").GetDateTime() >= createdAt);
        Assert.Equal("cancelled", cancelled.GetProperty("interview").GetProperty("status").GetString());
    }
}
