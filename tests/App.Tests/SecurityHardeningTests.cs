using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using App.Api.Services;
using App.Core;
using App.Core.Entities;
using App.Infrastructure.Data;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace App.Tests;

/// <summary>What candidates may not see, the quoted .ics CN and the hourly email cap.</summary>
public class SecurityHardeningTests : IDisposable
{
    private readonly ApplicationApiFactory _factory;
    private readonly Guid _recruiterId = Guid.NewGuid();
    private readonly Guid _candidateId = Guid.NewGuid();
    private bool _mailDown;

    public SecurityHardeningTests()
    {
        _factory = new ApplicationApiFactory
        {
            MailResponder = _ => new HttpResponseMessage(
                _mailDown ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.Accepted),
        };
    }

    public void Dispose() => _factory.Dispose();

    private HttpClient Client(Guid userId, string role)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-User-Id", userId.ToString());
        client.DefaultRequestHeaders.Add("X-User-Role", role);
        if (role == "Recruiter")
            client.DefaultRequestHeaders.Add("X-User-Company", TestJobCompany.CompanyId.ToString());
        client.DefaultRequestHeaders.Add("X-User-Email", $"{userId}@example.test");
        return client;
    }

    private async Task<Guid> SeedApplicationAsync()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var application = new Application(
            Guid.NewGuid(), _candidateId, "/api/applications/cv/seed.pdf", "cover",
            "Nguyễn Văn An", "candidate@example.test");
        db.Applications.Add(application);
        await db.SaveChangesAsync();
        return application.Id;
    }

    private static Task<HttpResponseMessage> SendEmailAsync(HttpClient client, Guid applicationId, string? key = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"/api/applications/{applicationId}/email")
        {
            Content = JsonContent.Create(new { subject = "Hello", body = "World" }),
        };
        if (key is not null)
            request.Headers.Add("Idempotency-Key", key);
        return client.SendAsync(request);
    }

    private static async Task<JsonElement> GetJsonAsync(HttpClient client, string url) =>
        await client.GetFromJsonAsync<JsonElement>(url);

    [Fact]
    public async Task Candidates_do_not_see_the_recruiter_fields()
    {
        var recruiter = Client(_recruiterId, "Recruiter");
        var candidate = Client(_candidateId, "Candidate");
        var applicationId = await SeedApplicationAsync();
        var created = await recruiter.PostAsJsonAsync("/api/interviews", new
        {
            applicationId,
            startsAtUtc = DateTime.UtcNow.AddDays(3),
            durationMinutes = 45,
            mode = "online",
            sendInvite = true,
        });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var id = (await created.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("interview").GetProperty("id").GetGuid();

        var listed = (await GetJsonAsync(candidate, "/api/interviews"))[0];
        foreach (var dto in new[] { listed, await GetJsonAsync(candidate, $"/api/interviews/{id}") })
        {
            Assert.Equal(Guid.Empty, dto.GetProperty("recruiterId").GetGuid());
            Assert.Equal(string.Empty, dto.GetProperty("recruiterEmail").GetString());
            Assert.Equal(JsonValueKind.Null, dto.GetProperty("inviteSentAt").ValueKind);
            Assert.False(dto.GetProperty("inviteFailed").GetBoolean());
        }

        var seen = await GetJsonAsync(recruiter, $"/api/interviews/{id}");
        Assert.Equal(_recruiterId, seen.GetProperty("recruiterId").GetGuid());
        Assert.Equal($"{_recruiterId}@example.test", seen.GetProperty("recruiterEmail").GetString());
        Assert.NotEqual(JsonValueKind.Null, seen.GetProperty("inviteSentAt").ValueKind);
    }

    [Fact]
    public async Task Candidates_do_not_see_who_changed_the_status()
    {
        var recruiter = Client(_recruiterId, "Recruiter");
        var candidate = Client(_candidateId, "Candidate");
        var applicationId = await SeedApplicationAsync();
        var updated = await recruiter.PutAsJsonAsync(
            $"/api/applications/{applicationId}/status", new { status = "reviewed" });
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);

        static Guid ChangedBy(JsonElement history) => history.EnumerateArray()
            .Single(h => h.GetProperty("status").GetString() == "reviewed")
            .GetProperty("changedBy").GetGuid();

        var url = $"/api/applications/{applicationId}";
        Assert.Equal(Guid.Empty, ChangedBy((await GetJsonAsync(candidate, url)).GetProperty("statusHistory")));
        Assert.Equal(Guid.Empty, ChangedBy(await GetJsonAsync(candidate, $"{url}/history")));
        Assert.Equal(_recruiterId, ChangedBy(await GetJsonAsync(recruiter, $"{url}/history")));
    }

    [Fact]
    public void Calendar_names_are_quoted_so_they_cannot_add_parameters()
    {
        var interview = new Interview(
            Guid.NewGuid(), Guid.NewGuid(), "Developer", TestJobCompany.CompanyId,
            Guid.NewGuid(), "An; \"ROLE=CHAIR\": Văn,\r\nAn", "candidate@example.test",
            Guid.NewGuid(), "Lan, HR", "recruiter@example.test",
            DateTime.UtcNow.AddDays(1), 45, InterviewMode.Online, "room", null);

        var ics = IcsBuilder.BuildInvite(interview).Replace("\r\n ", "");

        Assert.Contains("ORGANIZER;CN=\"Lan, HR\":mailto:recruiter@example.test", ics);
        Assert.Contains("ATTENDEE;CN=\"An; ROLE=CHAIR: Văn,  An\";ROLE=REQ-PARTICIPANT", ics);
    }

    [Fact]
    public async Task Only_new_successful_sends_count_toward_the_hourly_limit()
    {
        var recruiter = Client(_recruiterId, "Recruiter");
        var applicationId = await SeedApplicationAsync();

        _mailDown = true;
        for (var i = 0; i <= EmailQuota.MaxPerHour; i++)
            Assert.Equal(HttpStatusCode.BadGateway, (await SendEmailAsync(recruiter, applicationId)).StatusCode);
        _mailDown = false;

        for (var i = 0; i <= EmailQuota.MaxPerHour; i++)
            Assert.Equal(HttpStatusCode.OK, (await SendEmailAsync(recruiter, applicationId, "same")).StatusCode);
        for (var i = 1; i < EmailQuota.MaxPerHour; i++)
            Assert.Equal(HttpStatusCode.OK, (await SendEmailAsync(recruiter, applicationId)).StatusCode);

        Assert.Equal(HttpStatusCode.TooManyRequests, (await SendEmailAsync(recruiter, applicationId)).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await SendEmailAsync(recruiter, applicationId, "new")).StatusCode);
        // A retry of a message that already went out is still answered at the limit.
        Assert.Equal(HttpStatusCode.OK, (await SendEmailAsync(recruiter, applicationId, "same")).StatusCode);
    }

    [Fact]
    public void Email_quota_holds_under_concurrency_and_resets_after_an_hour()
    {
        var clock = new ManualClock();
        var quota = new EmailQuota(clock);

        var slots = new EmailQuota.Reservation?[EmailQuota.MaxPerHour * 3];
        Parallel.For(0, slots.Length, i => slots[i] = quota.TryReserve("company", null));
        Assert.Equal(EmailQuota.MaxPerHour, slots.Count(s => s is not null));

        var held = slots.First(s => s is not null)!;
        held.Release();
        held.Release();
        var first = quota.TryReserve("company", "key");
        Assert.NotNull(first);
        Assert.Null(quota.TryReserve("company", null));
        Assert.NotNull(quota.TryReserve("other", null));

        clock.Now += TimeSpan.FromHours(1);
        Assert.NotNull(quota.TryReserve("company", null));
    }

    [Fact]
    public void Concurrent_sends_under_one_key_are_counted_once()
    {
        var quota = new EmailQuota(new ManualClock());
        var first = quota.TryReserve("company", "key")!;
        var duplicate = quota.TryReserve("company", "key")!;
        first.Commit();
        duplicate.Commit();

        var free = 0;
        while (quota.TryReserve("company", null) is not null)
            free++;
        Assert.Equal(EmailQuota.MaxPerHour - 1, free);
    }

    private sealed class ManualClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
