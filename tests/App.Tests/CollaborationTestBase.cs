using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using App.Core.Entities;
using App.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace App.Tests;

public sealed record Caller(Guid Id, string Role = "Recruiter", Guid? CompanyId = null);

/// <summary>A job with its hiring team: one member per role, plus colleagues outside it.</summary>
public sealed record TeamSetup(
    Application Application,
    Guid TeamId,
    Caller TeamOwner,
    Caller Reviewer,
    Caller Observer,
    Caller Outsider);

/// <summary>
/// Endpoint tests over real PostgreSQL (TEST_POSTGRES or localhost:5432). Every job belongs to
/// <see cref="TestJobCompany.CompanyId"/>, was posted by <see cref="TestJobCompany.PosterId"/>, and the
/// company is owned by <see cref="TestJobCompany.OwnerId"/>.
/// </summary>
public abstract class CollaborationTestBase : IAsyncLifetime
{
    protected readonly PostgresApplicationApiFactory Factory = new();
    private HttpClient _client = null!;

    protected static readonly Caller Poster = new(TestJobCompany.PosterId);
    protected static readonly Caller CompanyOwner = new(TestJobCompany.OwnerId);
    protected static readonly Caller Admin = new(Guid.NewGuid(), "Admin");

    public async Task InitializeAsync()
    {
        await Factory.InitializeAsync();
        _client = Factory.CreateClient();
    }

    public Task DisposeAsync()
    {
        _client.Dispose();
        Factory.Dispose();
        return Task.CompletedTask;
    }

    /// <summary>A recruiter of the company who is in its member directory.</summary>
    protected Caller Recruiter()
    {
        var caller = new Caller(Guid.NewGuid());
        Factory.CompanyDirectory.Add(caller.Id);
        return caller;
    }

    protected static Caller ForeignRecruiter() => new(Guid.NewGuid(), CompanyId: TestJobCompany.OtherCompanyId);

    protected async Task<HttpResponseMessage> SendAsync(
        HttpMethod method,
        string url,
        Caller caller,
        object? body = null,
        string? idempotencyKey = null)
    {
        var request = new HttpRequestMessage(method, url);
        request.Headers.Add("X-User-Id", caller.Id.ToString());
        request.Headers.Add("X-User-Role", caller.Role);
        if (caller.Role == "Recruiter")
            request.Headers.Add("X-User-Company", (caller.CompanyId ?? TestJobCompany.CompanyId).ToString());
        request.Headers.Add("X-User-Email", $"{caller.Id}@example.test");
        request.Headers.Add("X-User-Name", Uri.EscapeDataString("Trần Thị Lan"));
        if (idempotencyKey is not null)
            request.Headers.Add("Idempotency-Key", idempotencyKey);
        if (body is not null)
            request.Content = JsonContent.Create(body);
        return await _client.SendAsync(request);
    }

    /// <summary>Sends, asserts the status and returns the JSON body (default when there is none).</summary>
    protected async Task<JsonElement> ExpectAsync(
        HttpStatusCode status,
        HttpMethod method,
        string url,
        Caller caller,
        object? body = null,
        string? idempotencyKey = null)
    {
        var response = await SendAsync(method, url, caller, body, idempotencyKey);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(
            response.StatusCode == status,
            $"{method} {url}: expected {(int)status}, got {(int)response.StatusCode} {text}");
        return text.Length > 0 && response.Content.Headers.ContentType?.MediaType?.Contains("json") == true
            ? JsonDocument.Parse(text).RootElement.Clone()
            : default;
    }

    protected async Task<T> WithDbAsync<T>(Func<AppDbContext, Task<T>> query)
    {
        using var scope = Factory.Services.CreateScope();
        return await query(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }

    protected async Task<Application> SeedApplicationAsync(Guid? jobId = null)
    {
        var application = new Application(
            jobId ?? Guid.NewGuid(), Guid.NewGuid(), "cv/test.pdf",
            applicantName: "Nguyễn Văn An", applicantEmail: "an@example.test");
        await WithDbAsync(db =>
        {
            db.Applications.Add(application);
            return db.SaveChangesAsync();
        });
        return application;
    }

    protected async Task<TeamSetup> SeedTeamAsync()
    {
        var application = await SeedApplicationAsync();
        var teamOwner = Recruiter();
        var reviewer = Recruiter();
        var observer = Recruiter();
        var outsider = Recruiter();

        var team = await ExpectAsync(HttpStatusCode.Created, HttpMethod.Post,
            $"/api/jobs/{application.JobId}/hiring-teams", CompanyOwner, new { name = "Backend" });
        var teamId = team.GetProperty("id").GetGuid();
        foreach (var (member, role) in new[] { (teamOwner, "Owner"), (reviewer, "Reviewer"), (observer, "Observer") })
        {
            await ExpectAsync(HttpStatusCode.Created, HttpMethod.Post,
                $"/api/hiring-teams/{teamId}/members", CompanyOwner, new { userId = member.Id, role });
        }

        return new TeamSetup(application, teamId, teamOwner, reviewer, observer, outsider);
    }

    protected async Task<Guid> CreateStageAsync(Guid jobId, string name, Caller? caller = null)
    {
        var stage = await ExpectAsync(HttpStatusCode.Created, HttpMethod.Post,
            $"/api/jobs/{jobId}/pipeline-stages", caller ?? Poster, new { name });
        return stage.GetProperty("id").GetGuid();
    }

    protected async Task<Guid> CreateTaskAsync(Guid applicationId, Caller caller, object? body = null)
    {
        var task = await ExpectAsync(HttpStatusCode.Created, HttpMethod.Post,
            $"/api/applications/{applicationId}/tasks", caller, body ?? new { title = "Call" });
        return task.GetProperty("id").GetGuid();
    }

    protected async Task<Guid> ScheduleAsync(Guid applicationId, Caller caller)
    {
        var created = await ExpectAsync(HttpStatusCode.Created, HttpMethod.Post, "/api/interviews", caller,
            Schedule(applicationId, sendInvite: false));
        return created.GetProperty("interview").GetProperty("id").GetGuid();
    }

    protected static readonly DateTime InterviewStart = DateTime.UtcNow.Date.AddDays(7).AddHours(2);

    protected static object Schedule(Guid applicationId, bool sendInvite = true) => new
    {
        applicationId,
        startsAtUtc = InterviewStart,
        durationMinutes = 45,
        mode = "online",
        sendInvite,
    };

    protected static IEnumerable<Guid> Ids(JsonElement array, string property = "id") =>
        array.EnumerateArray().Select(item => item.GetProperty(property).GetGuid());
}
