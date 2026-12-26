using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using App.Core.Entities;
using App.Infrastructure.Data;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace App.Tests;

/// <summary>
/// Collaboration and task endpoints against real PostgreSQL (TEST_POSTGRES or localhost:5432).
/// The HTTP pipeline is the same as <see cref="CollaborationApiTests"/>; only the provider differs.
/// </summary>
public class PostgresCollaborationApiTests : IAsyncLifetime
{
    private readonly PostgresApplicationApiFactory _factory = new();
    private HttpClient _client = null!;

    public async Task InitializeAsync()
    {
        await _factory.InitializeAsync();
        _client = _factory.CreateClient();
    }

    public Task DisposeAsync()
    {
        _client.Dispose();
        _factory.Dispose();
        return Task.CompletedTask;
    }

    private async Task<Application> SeedApplicationAsync()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var application = new Application(
            Guid.NewGuid(), Guid.NewGuid(), "cv/test.pdf",
            applicantName: "Nguyễn Văn An", applicantEmail: "an@example.test");
        db.Applications.Add(application);
        await db.SaveChangesAsync();
        return application;
    }

    private HttpRequestMessage RecruiterRequest(
        HttpMethod method, string url, object? body = null, Guid? recruiterId = null)
    {
        var request = new HttpRequestMessage(method, url);
        request.Headers.Add("X-User-Id", (recruiterId ?? Guid.NewGuid()).ToString());
        request.Headers.Add("X-User-Role", "Recruiter");
        request.Headers.Add("X-User-Company", TestJobCompany.CompanyId.ToString());
        request.Headers.Add("X-User-Email", "recruiter@example.test");
        request.Headers.Add("X-User-Name", Uri.EscapeDataString("Trần Thị Lan"));
        if (body is not null)
            request.Content = JsonContent.Create(body);
        return request;
    }

    [Fact]
    public async Task NotesAndTasks_PersistOnPostgres()
    {
        var application = await SeedApplicationAsync();

        var note = await _client.SendAsync(RecruiterRequest(
            HttpMethod.Post,
            $"/api/applications/{application.Id}/notes",
            new { body = "Ghi chú trên Postgres.", visibility = "Team" }));
        Assert.Equal(HttpStatusCode.Created, note.StatusCode);

        var task = await _client.SendAsync(RecruiterRequest(
            HttpMethod.Post,
            $"/api/applications/{application.Id}/tasks",
            new { title = "Kiểm tra CV", priority = "High", visibility = "Team" }));
        Assert.True(task.StatusCode == HttpStatusCode.Created, await task.Content.ReadAsStringAsync());

        using var created = JsonDocument.Parse(await task.Content.ReadAsStringAsync());
        var taskId = created.RootElement.GetProperty("id").GetGuid();

        var item = await _client.SendAsync(RecruiterRequest(
            HttpMethod.Post, $"/api/tasks/{taskId}/checklist", new { label = "Gọi ứng viên" }));
        Assert.True(item.StatusCode == HttpStatusCode.Created, await item.Content.ReadAsStringAsync());

        using var notes = JsonDocument.Parse(await (await _client.SendAsync(RecruiterRequest(
            HttpMethod.Get, $"/api/applications/{application.Id}/notes"))).Content.ReadAsStringAsync());
        Assert.Equal(1, notes.RootElement.GetProperty("total").GetInt32());

        using var tasks = JsonDocument.Parse(await (await _client.SendAsync(RecruiterRequest(
            HttpMethod.Get, $"/api/applications/{application.Id}/tasks"))).Content.ReadAsStringAsync());
        var stored = tasks.RootElement.GetProperty("items").EnumerateArray().Single();
        Assert.Equal("Kiểm tra CV", stored.GetProperty("title").GetString());
        Assert.Equal(1, stored.GetProperty("checklist").GetArrayLength());
    }

    [Fact]
    public async Task HiringTeamsAndStages_PersistOnPostgres()
    {
        var jobId = Guid.NewGuid();
        var poster = TestJobCompany.PosterId;
        var colleague = Guid.NewGuid();
        _factory.CompanyDirectory.Add(colleague);

        var team = await _client.SendAsync(RecruiterRequest(
            HttpMethod.Post, $"/api/jobs/{jobId}/hiring-teams", new { name = "Nhóm Backend" }, poster));
        Assert.True(team.StatusCode == HttpStatusCode.Created, await team.Content.ReadAsStringAsync());

        using var teamBody = JsonDocument.Parse(await team.Content.ReadAsStringAsync());
        var teamId = teamBody.RootElement.GetProperty("id").GetGuid();

        var add = await _client.SendAsync(RecruiterRequest(
            HttpMethod.Post, $"/api/hiring-teams/{teamId}/members",
            new { userId = colleague, role = "Reviewer" }, poster));
        Assert.True(add.StatusCode == HttpStatusCode.Created, await add.Content.ReadAsStringAsync());

        var stage = await _client.SendAsync(RecruiterRequest(
            HttpMethod.Post, $"/api/jobs/{jobId}/pipeline-stages",
            new { name = "Sàng lọc", kind = "Active" }, poster));
        Assert.True(stage.StatusCode == HttpStatusCode.Created, await stage.Content.ReadAsStringAsync());

        using var stageBody = JsonDocument.Parse(await stage.Content.ReadAsStringAsync());
        var stageId = stageBody.RootElement.GetProperty("id").GetGuid();

        var update = await _client.SendAsync(RecruiterRequest(
            HttpMethod.Put, $"/api/pipeline-stages/{stageId}",
            new { name = "Phỏng vấn", kind = "Hired", sortOrder = 2 }, poster));
        Assert.Equal(HttpStatusCode.OK, update.StatusCode);

        using var teams = JsonDocument.Parse(await (await _client.SendAsync(RecruiterRequest(
            HttpMethod.Get, $"/api/jobs/{jobId}/hiring-teams", recruiterId: poster))).Content.ReadAsStringAsync());
        Assert.Equal(2, teams.RootElement.EnumerateArray().Single().GetProperty("members").GetArrayLength());

        using var stages = JsonDocument.Parse(await (await _client.SendAsync(RecruiterRequest(
            HttpMethod.Get, $"/api/jobs/{jobId}/pipeline-stages", recruiterId: poster))).Content.ReadAsStringAsync());
        var storedStage = stages.RootElement.EnumerateArray().Single();
        Assert.Equal("Phỏng vấn", storedStage.GetProperty("name").GetString());
        Assert.Equal("Hired", storedStage.GetProperty("kind").GetString());
    }

    [Fact]
    public async Task StatusUpdate_PersistsAndRecordsHistoryOnPostgres()
    {
        var application = await SeedApplicationAsync();
        var me = Guid.NewGuid();

        var update = await _client.SendAsync(RecruiterRequest(
            HttpMethod.Put, $"/api/applications/{application.Id}/status",
            new { status = "Reviewed", note = "Hồ sơ tốt" }, me));
        Assert.True(update.StatusCode == HttpStatusCode.OK, await update.Content.ReadAsStringAsync());

        using var detail = JsonDocument.Parse(await (await _client.SendAsync(RecruiterRequest(
            HttpMethod.Get, $"/api/applications/{application.Id}", recruiterId: me))).Content.ReadAsStringAsync());
        Assert.Equal("reviewed", detail.RootElement.GetProperty("status").GetString()!.ToLowerInvariant());

        using var history = JsonDocument.Parse(await (await _client.SendAsync(RecruiterRequest(
            HttpMethod.Get, $"/api/applications/{application.Id}/history", recruiterId: me))).Content.ReadAsStringAsync());
        Assert.NotEmpty(history.RootElement.EnumerateArray());

        using var byJob = JsonDocument.Parse(await (await _client.SendAsync(RecruiterRequest(
            HttpMethod.Get, $"/api/applications/job/{application.JobId}", recruiterId: me))).Content.ReadAsStringAsync());
        Assert.Contains(
            application.Id.ToString(),
            byJob.RootElement.GetRawText(),
            StringComparison.Ordinal);

        using var allowed = JsonDocument.Parse(await (await _client.SendAsync(RecruiterRequest(
            HttpMethod.Get, $"/api/applications/{application.Id}/allowed-transitions", recruiterId: me))).Content.ReadAsStringAsync());
        Assert.Contains(
            "Shortlisted",
            allowed.RootElement.GetRawText(),
            StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task TaskChecklistAndCompletion_PersistOnPostgres()
    {
        var application = await SeedApplicationAsync();

        var create = await _client.SendAsync(RecruiterRequest(
            HttpMethod.Post, $"/api/applications/{application.Id}/tasks",
            new { title = "Gọi ứng viên", priority = "Normal", visibility = "Team" }));
        Assert.True(create.StatusCode == HttpStatusCode.Created, await create.Content.ReadAsStringAsync());

        using var created = JsonDocument.Parse(await create.Content.ReadAsStringAsync());
        var taskId = created.RootElement.GetProperty("id").GetGuid();

        var item = await _client.SendAsync(RecruiterRequest(
            HttpMethod.Post, $"/api/tasks/{taskId}/checklist", new { label = "Chuẩn bị câu hỏi" }));
        Assert.True(item.StatusCode == HttpStatusCode.Created, await item.Content.ReadAsStringAsync());

        using var itemBody = JsonDocument.Parse(await item.Content.ReadAsStringAsync());
        var itemId = itemBody.RootElement.GetProperty("id").GetGuid();

        var toggle = await _client.SendAsync(RecruiterRequest(
            HttpMethod.Put, $"/api/checklist/{itemId}/toggle"));
        Assert.Equal(HttpStatusCode.OK, toggle.StatusCode);

        var complete = await _client.SendAsync(RecruiterRequest(
            HttpMethod.Post, $"/api/tasks/{taskId}/complete"));
        Assert.Equal(HttpStatusCode.OK, complete.StatusCode);

        using var tasks = JsonDocument.Parse(await (await _client.SendAsync(RecruiterRequest(
            HttpMethod.Get, $"/api/applications/{application.Id}/tasks"))).Content.ReadAsStringAsync());
        var stored = tasks.RootElement.GetProperty("items").EnumerateArray().Single();
        Assert.Equal("Done", stored.GetProperty("status").GetString());
        Assert.True(stored.GetProperty("checklist").EnumerateArray().Single().GetProperty("isDone").GetBoolean());
    }

    [Fact]
    public async Task EmailTemplates_PersistOnPostgres()
    {
        var me = Guid.NewGuid();

        var create = await _client.SendAsync(RecruiterRequest(
            HttpMethod.Post, "/api/email-templates",
            new { name = "Mời phỏng vấn", subject = "Mời", body = "Chào bạn" }, me));
        Assert.True(create.StatusCode == HttpStatusCode.Created, await create.Content.ReadAsStringAsync());

        using var created = JsonDocument.Parse(await create.Content.ReadAsStringAsync());
        var id = created.RootElement.GetProperty("id").GetGuid();

        var update = await _client.SendAsync(RecruiterRequest(
            HttpMethod.Put, $"/api/email-templates/{id}",
            new { name = "Mời phỏng vấn 2", subject = "Mời 2", body = "Chào 2" }, me));
        Assert.Equal(HttpStatusCode.OK, update.StatusCode);

        using var list = JsonDocument.Parse(await (await _client.SendAsync(RecruiterRequest(
            HttpMethod.Get, "/api/email-templates", recruiterId: me))).Content.ReadAsStringAsync());
        Assert.Contains("Mời phỏng vấn 2", list.RootElement.GetRawText(), StringComparison.Ordinal);

        var delete = await _client.SendAsync(RecruiterRequest(
            HttpMethod.Delete, $"/api/email-templates/{id}", recruiterId: me));
        Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
    }

    [Fact]
    public async Task Assignments_PersistOnPostgres()
    {
        var application = await SeedApplicationAsync();
        var assignee = Guid.NewGuid();
        _factory.CompanyDirectory.Add(assignee);

        var assign = await _client.SendAsync(RecruiterRequest(
            HttpMethod.Post, $"/api/applications/{application.Id}/assignments", new { userId = assignee }));
        Assert.True(assign.StatusCode == HttpStatusCode.Created, await assign.Content.ReadAsStringAsync());

        using var list = JsonDocument.Parse(await (await _client.SendAsync(RecruiterRequest(
            HttpMethod.Get, $"/api/applications/{application.Id}/assignments"))).Content.ReadAsStringAsync());
        Assert.Equal(assignee, list.RootElement.EnumerateArray().Single().GetProperty("userId").GetGuid());

        var remove = await _client.SendAsync(RecruiterRequest(
            HttpMethod.Delete, $"/api/applications/{application.Id}/assignments/{assignee}"));
        Assert.Equal(HttpStatusCode.NoContent, remove.StatusCode);
    }

    [Fact]
    public async Task Apply_CreatesAnApplicationAndRejectsADuplicateOnPostgres()
    {
        var jobId = Guid.NewGuid();
        var candidate = Guid.NewGuid();

        HttpRequestMessage Request()
        {
            var form = new MultipartFormDataContent
            {
                { new StringContent(jobId.ToString()), "job_id" },
                { new StringContent("Thư xin việc"), "cover_letter" },
                { new ByteArrayContent(System.Text.Encoding.ASCII.GetBytes("%PDF-1.4\n%%EOF")), "cv_file", "cv.pdf" },
            };
            var request = new HttpRequestMessage(HttpMethod.Post, "/api/applications") { Content = form };
            request.Headers.Add("X-User-Id", candidate.ToString());
            request.Headers.Add("X-User-Role", "User");
            request.Headers.Add("X-User-Email", "candidate@example.test");
            request.Headers.Add("X-User-Name", Uri.EscapeDataString("Nguyễn Văn An"));
            return request;
        }

        var first = await _client.SendAsync(Request());
        Assert.True(first.StatusCode == HttpStatusCode.Created, await first.Content.ReadAsStringAsync());

        var getMine = new HttpRequestMessage(HttpMethod.Get, "/api/applications/me");
        getMine.Headers.Add("X-User-Id", candidate.ToString());
        getMine.Headers.Add("X-User-Role", "User");
        using var mine = JsonDocument.Parse(
            await (await _client.SendAsync(getMine)).Content.ReadAsStringAsync());
        Assert.Contains(jobId.ToString(), mine.RootElement.GetRawText(), StringComparison.Ordinal);

        var createdId = mine.RootElement.GetProperty("items").EnumerateArray()
            .First().GetProperty("id").GetGuid();
        var detailRequest = new HttpRequestMessage(HttpMethod.Get, $"/api/applications/{createdId}");
        detailRequest.Headers.Add("X-User-Id", candidate.ToString());
        detailRequest.Headers.Add("X-User-Role", "User");
        var detail = await _client.SendAsync(detailRequest);
        Assert.Equal(HttpStatusCode.OK, detail.StatusCode);

        var second = await _client.SendAsync(Request());
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
    }

    [Fact]
    public async Task Interviews_CreateCancelAndIcsOnPostgres()
    {
        var application = await SeedApplicationAsync();
        var me = Guid.NewGuid();

        var create = await _client.SendAsync(RecruiterRequest(
            HttpMethod.Post, "/api/interviews",
            new
            {
                applicationId = application.Id,
                startsAtUtc = DateTime.UtcNow.AddDays(2),
                durationMinutes = 45,
                mode = "online",
                location = "https://meet.example.test/room",
                notes = "Mang portfolio",
                sendInvite = false,
            },
            me));
        Assert.True(create.StatusCode == HttpStatusCode.Created, await create.Content.ReadAsStringAsync());

        using var created = JsonDocument.Parse(await create.Content.ReadAsStringAsync());
        var interviewId = created.RootElement.GetProperty("interview").GetProperty("id").GetGuid();

        var ics = await _client.SendAsync(RecruiterRequest(
            HttpMethod.Get, $"/api/interviews/{interviewId}/ics", recruiterId: me));
        Assert.Equal(HttpStatusCode.OK, ics.StatusCode);
        Assert.Contains("BEGIN:VCALENDAR", await ics.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        var detail = await _client.SendAsync(RecruiterRequest(
            HttpMethod.Get, $"/api/interviews/{interviewId}", recruiterId: me));
        Assert.Equal(HttpStatusCode.OK, detail.StatusCode);

        var cancel = await _client.SendAsync(RecruiterRequest(
            HttpMethod.Post, $"/api/interviews/{interviewId}/cancel", new { sendUpdate = false }, me));
        Assert.Equal(HttpStatusCode.OK, cancel.StatusCode);

        var list = await _client.SendAsync(RecruiterRequest(
            HttpMethod.Get, "/api/interviews", recruiterId: me));
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        Assert.Contains(
            interviewId.ToString(),
            await list.Content.ReadAsStringAsync(),
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task InterviewEmail_WithNotifService_SendsOnPostgres()
    {
        var application = await SeedApplicationAsync();
        var me = Guid.NewGuid();

        var send = await _client.SendAsync(RecruiterRequest(
            HttpMethod.Post, $"/api/applications/{application.Id}/email",
            new { subject = "Mời phỏng vấn", body = "Chào bạn" }, me));

        Assert.Equal(HttpStatusCode.OK, send.StatusCode);
    }
}
