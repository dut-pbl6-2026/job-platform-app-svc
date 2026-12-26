using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using App.Core.Entities;
using App.Infrastructure.Data;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace App.Tests;

/// <summary>
/// Interview scheduling over HTTP with a fake notif-svc: what the candidate receives (subject and the
/// .ics SEQUENCE) and whether the API records that the invite went out.
/// </summary>
public class InterviewEndpointsTests : IDisposable
{
    private readonly ApplicationApiFactory _factory;
    private readonly List<JsonElement> _mails = [];
    private bool _mailDown;
    private readonly Guid _recruiterId = Guid.NewGuid();

    public InterviewEndpointsTests()
    {
        _factory = new ApplicationApiFactory
        {
            MailResponder = request =>
            {
                var body = request.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
                lock (_mails)
                    _mails.Add(JsonDocument.Parse(body).RootElement.Clone());
                return new HttpResponseMessage(_mailDown ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.Accepted);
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

    private async Task<Guid> SeedApplicationAsync()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await db.Database.EnsureCreatedAsync();
        var application = new Application(
            Guid.NewGuid(), Guid.NewGuid(), "/api/applications/cv/seed.pdf", "cover",
            "Nguyễn Văn An", "candidate@example.test");
        db.Applications.Add(application);
        await db.SaveChangesAsync();
        return application.Id;
    }

    private static readonly DateTime Start = DateTime.UtcNow.AddDays(3).Date.AddHours(2);

    private async Task<JsonElement> CreateAsync(HttpClient client, bool sendInvite = true)
    {
        var response = await client.PostAsJsonAsync("/api/interviews", new
        {
            applicationId = await SeedApplicationAsync(),
            startsAtUtc = Start,
            durationMinutes = 45,
            mode = "online",
            location = "https://meet.example.test/room",
            sendInvite,
        });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static async Task<JsonElement> PutAsync(HttpClient client, Guid id, DateTime start, bool sendUpdate = true)
    {
        var response = await client.PutAsJsonAsync($"/api/interviews/{id}", new
        {
            startsAtUtc = start,
            durationMinutes = 45,
            sendUpdate,
        });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static Guid IdOf(JsonElement created) => created.GetProperty("interview").GetProperty("id").GetGuid();

    private string LastIcs() => _mails[^1].GetProperty("icsContent").GetString()!;

    private string LastSubject() => _mails[^1].GetProperty("subject").GetString()!;

    [Fact]
    public async Task Invite_reschedule_and_cancel_raise_the_calendar_sequence_on_one_uid()
    {
        var client = Recruiter();
        var created = await CreateAsync(client);
        var id = IdOf(created);
        var uid = created.GetProperty("interview").GetProperty("calendarUid").GetString();
        Assert.Contains("SEQUENCE:0", LastIcs());

        await PutAsync(client, id, Start.AddHours(1));
        Assert.Contains("SEQUENCE:1", LastIcs());
        Assert.Contains($"UID:{uid}", LastIcs());

        var cancel = await client.PostAsJsonAsync($"/api/interviews/{id}/cancel", new { sendUpdate = true });
        Assert.Equal(HttpStatusCode.OK, cancel.StatusCode);
        Assert.Contains("SEQUENCE:2", LastIcs());
        Assert.Contains("METHOD:CANCEL", LastIcs());
        Assert.Contains($"UID:{uid}", LastIcs());
    }

    [Fact]
    public async Task A_new_time_is_mailed_as_a_change_not_as_a_first_invite()
    {
        var client = Recruiter();
        var id = IdOf(await CreateAsync(client));
        Assert.StartsWith("Thư mời phỏng vấn", LastSubject());

        await PutAsync(client, id, Start.AddHours(1));

        Assert.StartsWith("Thay đổi lịch phỏng vấn", LastSubject());
    }

    [Fact]
    public async Task A_failed_invite_is_recorded_and_sending_again_at_the_same_time_clears_it()
    {
        var client = Recruiter();
        _mailDown = true;
        var created = await CreateAsync(client);
        Assert.False(created.GetProperty("inviteSent").GetBoolean());
        var interview = created.GetProperty("interview");
        Assert.True(interview.GetProperty("inviteFailed").GetBoolean());
        Assert.Equal(JsonValueKind.Null, interview.GetProperty("inviteSentAt").ValueKind);

        _mailDown = false;
        var resent = await PutAsync(client, IdOf(created), Start);

        Assert.True(resent.GetProperty("inviteSent").GetBoolean());
        var after = resent.GetProperty("interview");
        Assert.False(after.GetProperty("inviteFailed").GetBoolean());
        Assert.NotEqual(JsonValueKind.Null, after.GetProperty("inviteSentAt").ValueKind);
        // Same time: the same event again, not a change.
        Assert.Contains("SEQUENCE:0", LastIcs());
        Assert.StartsWith("Thư mời phỏng vấn", LastSubject());
    }

    [Fact]
    public async Task An_interview_saved_without_an_invite_is_not_reported_as_failed()
    {
        var created = await CreateAsync(Recruiter(), sendInvite: false);

        var interview = created.GetProperty("interview");
        Assert.False(interview.GetProperty("inviteFailed").GetBoolean());
        Assert.Equal(JsonValueKind.Null, interview.GetProperty("inviteSentAt").ValueKind);
        Assert.Empty(_mails);
    }
}
