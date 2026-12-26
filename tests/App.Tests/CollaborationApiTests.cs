using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using App.Core.Entities;
using App.Infrastructure.Data;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace App.Tests;

/// <summary>
/// HTTP-level tests for the collaboration and task endpoints (SRS Part 11, COLLAB/TASK).
/// Isolation is per seeded application; the factory uses its in-memory provider.
/// </summary>
public class CollaborationApiTests : IDisposable
{
    private readonly ApplicationApiFactory _factory = new();
    private readonly HttpClient _client;

    public CollaborationApiTests()
    {
        _client = _factory.CreateClient();
    }

    public void Dispose()
    {
        _client.Dispose();
        _factory.Dispose();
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

    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request) =>
        await _client.SendAsync(request);

    private static async Task<JsonDocument> JsonAsync(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync());

    [Fact]
    public async Task Notes_CreateListReplyAndDelete()
    {
        var application = await SeedApplicationAsync();
        var mentioned = Guid.NewGuid();
        var author = Guid.NewGuid();
        _factory.CompanyDirectory.Add(mentioned);

        var create = await SendAsync(RecruiterRequest(
            HttpMethod.Post,
            $"/api/applications/{application.Id}/notes",
            new
            {
                body = $"Nhờ @[An]({mentioned}) kiểm tra hồ sơ.",
                visibility = "Team",
            },
            author));
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);

        using var created = await JsonAsync(create);
        var noteId = created.RootElement.GetProperty("id").GetGuid();
        Assert.Contains(mentioned, created.RootElement.GetProperty("mentionedUserIds")
            .EnumerateArray().Select(item => item.GetGuid()));

        var reply = await SendAsync(RecruiterRequest(
            HttpMethod.Post,
            $"/api/applications/{application.Id}/notes",
            new { body = "Đã kiểm tra.", visibility = "Team", parentNoteId = noteId },
            author));
        Assert.Equal(HttpStatusCode.Created, reply.StatusCode);

        using (var list = await JsonAsync(await SendAsync(RecruiterRequest(
            HttpMethod.Get, $"/api/applications/{application.Id}/notes"))))
        {
            Assert.Equal(2, list.RootElement.GetProperty("total").GetInt32());
        }

        var delete = await SendAsync(RecruiterRequest(
            HttpMethod.Delete, $"/api/applications/{application.Id}/notes/{noteId}", recruiterId: author));
        Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);

        using (var after = await JsonAsync(await SendAsync(RecruiterRequest(
            HttpMethod.Get, $"/api/applications/{application.Id}/notes"))))
        {
            Assert.Equal(1, after.RootElement.GetProperty("total").GetInt32());
        }
    }

    [Fact]
    public async Task PrivateNote_IsVisibleOnlyToItsAuthor()
    {
        var application = await SeedApplicationAsync();
        var author = Guid.NewGuid();

        await SendAsync(RecruiterRequest(
            HttpMethod.Post,
            $"/api/applications/{application.Id}/notes",
            new { body = "Riêng tư.", visibility = "Private" },
            author));

        using (var own = await JsonAsync(await SendAsync(RecruiterRequest(
            HttpMethod.Get, $"/api/applications/{application.Id}/notes", recruiterId: author))))
        {
            Assert.Equal(1, own.RootElement.GetProperty("total").GetInt32());
        }

        using (var other = await JsonAsync(await SendAsync(RecruiterRequest(
            HttpMethod.Get, $"/api/applications/{application.Id}/notes", recruiterId: Guid.NewGuid()))))
        {
            Assert.Equal(0, other.RootElement.GetProperty("total").GetInt32());
        }
    }

    [Fact]
    public async Task Assignments_AssignListAndUnassign()
    {
        var application = await SeedApplicationAsync();
        var assignee = Guid.NewGuid();
        _factory.CompanyDirectory.Add(assignee);

        var assign = await SendAsync(RecruiterRequest(
            HttpMethod.Post,
            $"/api/applications/{application.Id}/assignments",
            new { userId = assignee }));
        Assert.Equal(HttpStatusCode.Created, assign.StatusCode);

        using (var list = await JsonAsync(await SendAsync(RecruiterRequest(
            HttpMethod.Get, $"/api/applications/{application.Id}/assignments"))))
        {
            Assert.Equal(assignee, list.RootElement.EnumerateArray().Single().GetProperty("userId").GetGuid());
        }

        var remove = await SendAsync(RecruiterRequest(
            HttpMethod.Delete, $"/api/applications/{application.Id}/assignments/{assignee}"));
        Assert.Equal(HttpStatusCode.NoContent, remove.StatusCode);
    }

    [Fact]
    public async Task Tasks_CreateCompleteAndToggleChecklist()
    {
        var application = await SeedApplicationAsync();

        var create = await SendAsync(RecruiterRequest(
            HttpMethod.Post,
            $"/api/applications/{application.Id}/tasks",
            new { title = "Kiểm tra CV", priority = "High", visibility = "Team" }));
        Assert.True(
            create.StatusCode == HttpStatusCode.Created,
            await create.Content.ReadAsStringAsync());

        using var created = await JsonAsync(create);
        var taskId = created.RootElement.GetProperty("id").GetGuid();

        var item = await SendAsync(RecruiterRequest(
            HttpMethod.Post, $"/api/tasks/{taskId}/checklist", new { label = "Gọi ứng viên" }));
        Assert.True(
            item.StatusCode == HttpStatusCode.Created,
            await item.Content.ReadAsStringAsync());

        using var itemBody = await JsonAsync(item);
        var itemId = itemBody.RootElement.GetProperty("id").GetGuid();

        var toggle = await SendAsync(RecruiterRequest(
            HttpMethod.Put, $"/api/checklist/{itemId}/toggle"));
        Assert.Equal(HttpStatusCode.OK, toggle.StatusCode);
        using (var toggled = await JsonAsync(toggle))
        {
            Assert.True(toggled.RootElement.GetProperty("isDone").GetBoolean());
        }

        var complete = await SendAsync(RecruiterRequest(
            HttpMethod.Post, $"/api/tasks/{taskId}/complete"));
        Assert.Equal(HttpStatusCode.OK, complete.StatusCode);
        using (var completed = await JsonAsync(complete))
        {
            Assert.Equal("Done", completed.RootElement.GetProperty("status").GetString());
        }
    }

    [Fact]
    public async Task HiringTeams_CreateAddAndRemoveMember()
    {
        var jobId = Guid.NewGuid();
        var creator = TestJobCompany.PosterId;
        var member = Guid.NewGuid();
        _factory.CompanyDirectory.Add(member);

        var create = await SendAsync(RecruiterRequest(
            HttpMethod.Post, $"/api/jobs/{jobId}/hiring-teams", new { name = "Nhóm Backend" }, creator));
        Assert.True(
            create.StatusCode == HttpStatusCode.Created,
            await create.Content.ReadAsStringAsync());

        using var team = await JsonAsync(create);
        var teamId = team.RootElement.GetProperty("id").GetGuid();

        var add = await SendAsync(RecruiterRequest(
            HttpMethod.Post, $"/api/hiring-teams/{teamId}/members",
            new { userId = member, role = "Reviewer" }, creator));
        Assert.True(
            add.StatusCode == HttpStatusCode.Created,
            await add.Content.ReadAsStringAsync());

        using (var list = await JsonAsync(await SendAsync(RecruiterRequest(
            HttpMethod.Get, $"/api/jobs/{jobId}/hiring-teams", recruiterId: creator))))
        {
            var members = list.RootElement.EnumerateArray().Single().GetProperty("members");
            Assert.Equal(2, members.GetArrayLength());
        }

        var remove = await SendAsync(RecruiterRequest(
            HttpMethod.Delete, $"/api/hiring-teams/{teamId}/members/{member}", recruiterId: creator));
        Assert.Equal(HttpStatusCode.NoContent, remove.StatusCode);
    }

    [Fact]
    public async Task PipelineStages_CreateUpdateAndDelete()
    {
        var jobId = Guid.NewGuid();

        var create = await SendAsync(RecruiterRequest(
            HttpMethod.Post, $"/api/jobs/{jobId}/pipeline-stages",
            new { name = "Sàng lọc", kind = "Active" }));
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);

        using var created = await JsonAsync(create);
        var stageId = created.RootElement.GetProperty("id").GetGuid();

        var update = await SendAsync(RecruiterRequest(
            HttpMethod.Put, $"/api/pipeline-stages/{stageId}",
            new { name = "Phỏng vấn", kind = "Hired", sortOrder = 3 }));
        Assert.Equal(HttpStatusCode.OK, update.StatusCode);
        using (var updated = await JsonAsync(update))
        {
            Assert.Equal("Phỏng vấn", updated.RootElement.GetProperty("name").GetString());
            Assert.Equal("Hired", updated.RootElement.GetProperty("kind").GetString());
        }

        var delete = await SendAsync(RecruiterRequest(
            HttpMethod.Delete, $"/api/pipeline-stages/{stageId}"));
        Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);

        using (var list = await JsonAsync(await SendAsync(RecruiterRequest(
            HttpMethod.Get, $"/api/jobs/{jobId}/pipeline-stages"))))
        {
            Assert.Equal(0, list.RootElement.GetArrayLength());
        }
    }
}
