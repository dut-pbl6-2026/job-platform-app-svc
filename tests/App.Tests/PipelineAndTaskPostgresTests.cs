using System.Net;
using System.Text.Json;
using App.Core.Entities;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace App.Tests;

/// <summary>Pipeline moves, stage checklists, task states and the activity feed (COLLAB-03/04/05, TASK).</summary>
public class PipelineAndTaskPostgresTests : CollaborationTestBase
{
    private async Task<JsonElement> MoveAsync(
        Guid applicationId, Guid stageId, Guid? expected, HttpStatusCode status = HttpStatusCode.OK) =>
        await ExpectAsync(status, HttpMethod.Put, $"/api/applications/{applicationId}/stage", Poster,
            new { stageId, expectedStageId = expected });

    private async Task<Guid> CreateTemplateAsync(Guid jobId, Guid? stageId, params object[] items) =>
        (await ExpectAsync(HttpStatusCode.Created, HttpMethod.Post, $"/api/jobs/{jobId}/checklist-templates",
            Poster, new { name = "Screening", stageId, items })).GetProperty("id").GetGuid();

    [Fact]
    public async Task Move_SetsTheCurrentStage_AndRejectsStaleOrForeignStages()
    {
        var application = await SeedApplicationAsync();
        var screen = await CreateStageAsync(application.JobId, "Screen");
        var offer = await CreateStageAsync(application.JobId, "Offer");
        var otherJobStage = await CreateStageAsync(Guid.NewGuid(), "Screen");

        var moved = await MoveAsync(application.Id, screen, null);
        Assert.Equal(screen, moved.GetProperty("stageId").GetGuid());
        Assert.Equal(JsonValueKind.Null, moved.GetProperty("previousStageId").ValueKind);

        var stale = await MoveAsync(application.Id, offer, null, HttpStatusCode.Conflict);
        Assert.Equal(screen, stale.GetProperty("currentStageId").GetGuid());
        await MoveAsync(application.Id, otherJobStage, screen, HttpStatusCode.BadRequest);

        var detail = await ExpectAsync(HttpStatusCode.OK, HttpMethod.Get, $"/api/applications/{application.Id}", Poster);
        Assert.Equal(screen, detail.GetProperty("pipelineStageId").GetGuid());
        var list = await ExpectAsync(HttpStatusCode.OK, HttpMethod.Get,
            $"/api/applications/job/{application.JobId}", Poster);
        Assert.Equal(screen,
            list.GetProperty("items")[0].GetProperty("pipelineStageId").GetGuid());
        var candidate = await ExpectAsync(HttpStatusCode.OK, HttpMethod.Get,
            $"/api/applications/{application.Id}", new Caller(application.ApplicantId, "User"));
        Assert.False(candidate.TryGetProperty("pipelineStageId", out _));
    }

    [Fact]
    public async Task ConcurrentMoves_FromTheSameStage_OnlyOneWins()
    {
        var application = await SeedApplicationAsync();
        var stages = new List<Guid>();
        foreach (var name in new[] { "A", "B", "C", "D" })
            stages.Add(await CreateStageAsync(application.JobId, name));

        var responses = await Task.WhenAll(stages.Select(stage => SendAsync(
            HttpMethod.Put, $"/api/applications/{application.Id}/stage", Poster,
            new { stageId = stage, expectedStageId = (Guid?)null })));

        Assert.Single(responses, response => response.StatusCode == HttpStatusCode.OK);
        Assert.Equal(3, responses.Count(response => response.StatusCode == HttpStatusCode.Conflict));
    }

    [Fact]
    public async Task EnteringAStage_CreatesItsChecklistTasksOnce()
    {
        var application = await SeedApplicationAsync();
        var screen = await CreateStageAsync(application.JobId, "Screen");
        var offer = await CreateStageAsync(application.JobId, "Offer");
        await CreateTemplateAsync(application.JobId, screen,
            new { label = "Read CV" },
            new { label = "Phone screen", createsTask = true, dueOffsetDays = 2 });
        await CreateTemplateAsync(application.JobId, null, new { label = "Manual only" });

        var first = await MoveAsync(application.Id, screen, null);
        Assert.Equal(2, first.GetProperty("createdTaskIds").GetArrayLength());
        await MoveAsync(application.Id, offer, screen);
        var again = await MoveAsync(application.Id, screen, offer);

        Assert.Equal(0, again.GetProperty("createdTaskIds").GetArrayLength());
        var tasks = await WithDbAsync(db => db.RecruiterTasks.Include(task => task.Checklist).ToListAsync());
        Assert.Equal(2, tasks.Count);
        Assert.Equal(2, tasks.Sum(task => task.Checklist.Count));
        Assert.All(tasks, task => Assert.Equal(TestJobCompany.PosterId, task.AssigneeId));
        Assert.Single(tasks, task => task.DueAtUtc > DateTime.UtcNow.AddDays(1));
    }

    [Fact]
    public async Task EnteringAStage_DoesNotRepeatAHandAppliedTemplate()
    {
        var application = await SeedApplicationAsync();
        var screen = await CreateStageAsync(application.JobId, "Screen");
        var template = await CreateTemplateAsync(application.JobId, screen, new { label = "Read CV" });
        await ExpectAsync(HttpStatusCode.Created, HttpMethod.Post,
            $"/api/applications/{application.Id}/checklists/apply", Poster, new { templateId = template });

        var moved = await MoveAsync(application.Id, screen, null);

        Assert.Equal(0, moved.GetProperty("createdTaskIds").GetArrayLength());
    }

    [Fact]
    public async Task Stages_RejectDuplicateNames_AndDeletionWhileInUse()
    {
        var application = await SeedApplicationAsync();
        var screen = await CreateStageAsync(application.JobId, "Screen");
        var offer = await CreateStageAsync(application.JobId, "Offer");
        var template = await CreateTemplateAsync(application.JobId, offer, new { label = "Send offer" });

        await ExpectAsync(HttpStatusCode.Conflict, HttpMethod.Post,
            $"/api/jobs/{application.JobId}/pipeline-stages", Poster, new { name = " Screen " });
        await ExpectAsync(HttpStatusCode.Conflict, HttpMethod.Put,
            $"/api/pipeline-stages/{offer}", Poster, new { name = "Screen" });
        await ExpectAsync(HttpStatusCode.OK, HttpMethod.Put,
            $"/api/pipeline-stages/{offer}", Poster, new { name = "Offer", sortOrder = 9 });
        await ExpectAsync(HttpStatusCode.BadRequest, HttpMethod.Put,
            $"/api/pipeline-stages/{offer}", Poster, new { kind = "12" });

        await MoveAsync(application.Id, screen, null);
        await ExpectAsync(HttpStatusCode.Conflict, HttpMethod.Delete, $"/api/pipeline-stages/{screen}", Poster);
        await ExpectAsync(HttpStatusCode.NoContent, HttpMethod.Delete, $"/api/pipeline-stages/{offer}", Poster);

        Assert.Null(await WithDbAsync(db => db.StageChecklistTemplates
            .Where(t => t.Id == template).Select(t => t.StageId).SingleAsync()));
    }

    [Fact]
    public async Task Template_Update_ReplacesItems()
    {
        var application = await SeedApplicationAsync();
        var screen = await CreateStageAsync(application.JobId, "Screen");
        var template = await CreateTemplateAsync(application.JobId, null, new { label = "old" });
        var url = $"/api/checklist-templates/{template}";

        var updated = await ExpectAsync(HttpStatusCode.OK, HttpMethod.Put, url, Poster, new
        {
            name = "New",
            stageId = screen,
            items = new object[] { new { label = "a" }, new { label = "b", createsTask = true, dueOffsetDays = 1 } },
        });

        Assert.Equal("New", updated.GetProperty("name").GetString());
        Assert.Equal(screen, updated.GetProperty("stageId").GetGuid());
        Assert.Equal(["a", "b"],
            updated.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("label").GetString()));
        Assert.Equal(2, await WithDbAsync(db => db.StageChecklistTemplateItems.CountAsync()));

        await ExpectAsync(HttpStatusCode.BadRequest, HttpMethod.Put, url, Poster,
            new { name = "x", stageId = Guid.NewGuid(), items = new[] { new { label = "a" } } });
        await ExpectAsync(HttpStatusCode.BadRequest, HttpMethod.Put, url, Poster,
            new { name = "x", items = Array.Empty<object>() });
    }

    [Fact]
    public async Task Task_Update_KeepsOmittedFields_AndClearsExplicitNulls()
    {
        var application = await SeedApplicationAsync();
        var me = Recruiter();
        var due = DateTime.UtcNow.Date.AddDays(3);
        var task = await CreateTaskAsync(application.Id, me, new
        {
            title = "Private",
            description = "details",
            dueAtUtc = due,
            priority = "High",
            visibility = "Personal",
        });

        var kept = await ExpectAsync(HttpStatusCode.OK, HttpMethod.Put, $"/api/tasks/{task}", me,
            new { title = "Renamed" });

        Assert.Equal("Renamed", kept.GetProperty("title").GetString());
        Assert.Equal("details", kept.GetProperty("description").GetString());
        Assert.Equal("High", kept.GetProperty("priority").GetString());
        Assert.Equal("Personal", kept.GetProperty("visibility").GetString());
        Assert.Equal(due, kept.GetProperty("dueAtUtc").GetDateTime());

        var cleared = await ExpectAsync(HttpStatusCode.OK, HttpMethod.Put, $"/api/tasks/{task}", me,
            new { description = (string?)null, dueAtUtc = (DateTime?)null });
        Assert.Equal(JsonValueKind.Null, cleared.GetProperty("description").ValueKind);
        Assert.Equal(JsonValueKind.Null, cleared.GetProperty("dueAtUtc").ValueKind);
        Assert.Equal("Personal", cleared.GetProperty("visibility").GetString());

        // Another recruiter cannot tell it exists.
        await ExpectAsync(HttpStatusCode.NotFound, HttpMethod.Put, $"/api/tasks/{task}", Poster,
            new { title = "x" });
        await ExpectAsync(HttpStatusCode.NotFound, HttpMethod.Post, $"/api/tasks/{task}/complete", Poster);
    }

    [Fact]
    public async Task Task_MovesThroughItsStates_AndRejectsInvalidTransitions()
    {
        var application = await SeedApplicationAsync();
        var task = await CreateTaskAsync(application.Id, Poster);

        async Task<string?> DoAsync(string action) =>
            (await ExpectAsync(HttpStatusCode.OK, HttpMethod.Post, $"/api/tasks/{task}/{action}", Poster))
            .GetProperty("status").GetString();
        Task RejectAsync(string action) =>
            ExpectAsync(HttpStatusCode.Conflict, HttpMethod.Post, $"/api/tasks/{task}/{action}", Poster);

        Assert.Equal("InProgress", await DoAsync("start"));
        Assert.Equal("Blocked", await DoAsync("block"));
        Assert.Equal("InProgress", await DoAsync("start"));
        Assert.Equal("Done", await DoAsync("complete"));
        await RejectAsync("start");
        await RejectAsync("block");
        await ExpectAsync(HttpStatusCode.Conflict, HttpMethod.Put, $"/api/tasks/{task}", Poster, new { title = "x" });
        Assert.Equal("Todo", await DoAsync("reopen"));
        Assert.Equal("Cancelled", await DoAsync("cancel"));
        await RejectAsync("complete");
        Assert.Equal("Todo", await DoAsync("reopen"));
    }

    [Fact]
    public async Task ChangingTheDueDate_ArmsTheReminderAgain()
    {
        var application = await SeedApplicationAsync();
        var due = DateTime.UtcNow.Date.AddDays(1);
        var task = await CreateTaskAsync(application.Id, Poster, new { title = "t", dueAtUtc = due });
        await WithDbAsync(async db =>
        {
            (await db.RecruiterTasks.SingleAsync()).MarkReminded();
            return await db.SaveChangesAsync();
        });
        Task<DateTime?> RemindedAsync() =>
            WithDbAsync(db => db.RecruiterTasks.Select(t => t.RemindedAtUtc).SingleAsync());

        await ExpectAsync(HttpStatusCode.OK, HttpMethod.Put, $"/api/tasks/{task}", Poster, new { title = "same day" });
        Assert.NotNull(await RemindedAsync());

        await ExpectAsync(HttpStatusCode.OK, HttpMethod.Put, $"/api/tasks/{task}", Poster,
            new { dueAtUtc = due.AddDays(1) });
        Assert.Null(await RemindedAsync());
    }

    [Theory]
    [InlineData("+07:00", 7)]
    [InlineData("-03:00", -3)]
    [InlineData("", 0)]
    public async Task DatesWithAnOffsetOrNoZone_AreStoredAsUtc(string zone, int offsetHours)
    {
        var application = await SeedApplicationAsync();
        var local = DateTime.UtcNow.Date.AddDays(10).AddHours(9);
        var sent = local.ToString("yyyy-MM-dd'T'HH:mm:ss") + zone;
        var utc = local.AddHours(-offsetHours);

        var task = await ExpectAsync(HttpStatusCode.Created, HttpMethod.Post,
            $"/api/applications/{application.Id}/tasks", Poster, new { title = "t", dueAtUtc = sent });
        Assert.Equal(utc, task.GetProperty("dueAtUtc").GetDateTime());
        var updated = await ExpectAsync(HttpStatusCode.OK, HttpMethod.Put,
            $"/api/tasks/{task.GetProperty("id").GetGuid()}", Poster, new { dueAtUtc = sent });
        Assert.Equal(utc, updated.GetProperty("dueAtUtc").GetDateTime());

        var interview = await ExpectAsync(HttpStatusCode.Created, HttpMethod.Post, "/api/interviews", Poster,
            new { applicationId = application.Id, startsAtUtc = sent, durationMinutes = 30, mode = "online" });
        Assert.Equal(utc, interview.GetProperty("interview").GetProperty("startsAtUtc").GetDateTime());
        var id = interview.GetProperty("interview").GetProperty("id").GetGuid();
        await ExpectAsync(HttpStatusCode.OK, HttpMethod.Put, $"/api/interviews/{id}", Poster,
            new { startsAtUtc = sent, durationMinutes = 40 });
        await ExpectAsync(HttpStatusCode.OK, HttpMethod.Get,
            $"/api/interviews?from={Uri.EscapeDataString(sent)}&to={Uri.EscapeDataString(sent)}", Poster);
    }

    // ── Notes ──

    [Fact]
    public async Task EditingANote_CanAddAndRemoveMentions()
    {
        var application = await SeedApplicationAsync();
        var first = Recruiter();
        var second = Recruiter();
        var notes = $"/api/applications/{application.Id}/notes";
        var note = await ExpectAsync(HttpStatusCode.Created, HttpMethod.Post, notes, Poster,
            new { body = "no mention yet" });
        var url = $"{notes}/{note.GetProperty("id").GetGuid()}";

        var added = await ExpectAsync(HttpStatusCode.OK, HttpMethod.Put, url, Poster,
            new { body = $"@[A]({first.Id})" });
        Assert.Equal([first.Id], added.GetProperty("mentionedUserIds").EnumerateArray().Select(x => x.GetGuid()));

        var swapped = await ExpectAsync(HttpStatusCode.OK, HttpMethod.Put, url, Poster,
            new { body = $"@[B]({second.Id})" });
        Assert.Equal([second.Id], swapped.GetProperty("mentionedUserIds").EnumerateArray().Select(x => x.GetGuid()));
        Assert.Equal(second.Id, await WithDbAsync(db => db.NoteMentions.Select(m => m.MentionedUserId).SingleAsync()));
    }

    [Fact]
    public async Task Replies_CannotProbeOrExposePrivateNotes()
    {
        var application = await SeedApplicationAsync();
        var me = Recruiter();
        var notes = $"/api/applications/{application.Id}/notes";
        var secret = (await ExpectAsync(HttpStatusCode.Created, HttpMethod.Post, notes, Poster,
            new { body = "secret", visibility = "Private" })).GetProperty("id").GetGuid();

        await ExpectAsync(HttpStatusCode.BadRequest, HttpMethod.Post, notes, me,
            new { body = "reply", parentNoteId = secret });
        await ExpectAsync(HttpStatusCode.BadRequest, HttpMethod.Post, notes, Poster,
            new { body = "reply", parentNoteId = secret, visibility = "Team" });
        var reply = await ExpectAsync(HttpStatusCode.Created, HttpMethod.Post, notes, Poster,
            new { body = "reply", parentNoteId = secret });

        Assert.Equal("Private", reply.GetProperty("visibility").GetString());
        var seen = await ExpectAsync(HttpStatusCode.OK, HttpMethod.Get, notes, me);
        Assert.Equal(0, seen.GetProperty("total").GetInt32());
    }

    // ── Activity feed ──

    [Fact]
    public async Task Activity_RecordsChanges_WithoutPrivateNotesOrPersonalTasks()
    {
        var setup = await SeedTeamAsync();
        var app = setup.Application;
        var owner = setup.TeamOwner;
        var notes = $"/api/applications/{app.Id}/notes";

        var stage = await CreateStageAsync(app.JobId, "Screen", owner);
        await ExpectAsync(HttpStatusCode.OK, HttpMethod.Put, $"/api/applications/{app.Id}/stage", owner,
            new { stageId = stage });
        await ExpectAsync(HttpStatusCode.Created, HttpMethod.Post,
            $"/api/applications/{app.Id}/assignments", owner, new { userId = setup.Reviewer.Id });
        await ExpectAsync(HttpStatusCode.Created, HttpMethod.Post, notes, owner, new { body = "team-body" });
        await ExpectAsync(HttpStatusCode.Created, HttpMethod.Post, notes, owner,
            new { body = "private-body", visibility = "Private" });
        var task = await CreateTaskAsync(app.Id, owner, new { title = "Shared task" });
        await ExpectAsync(HttpStatusCode.OK, HttpMethod.Post, $"/api/tasks/{task}/start", owner);
        await CreateTaskAsync(app.Id, owner, new { title = "Personal secret", visibility = "Personal" });
        var later = await CreateTaskAsync(app.Id, owner, new { title = "Later hidden" });
        await ExpectAsync(HttpStatusCode.OK, HttpMethod.Put, $"/api/tasks/{later}", owner,
            new { visibility = "Personal" });

        var feed = await ExpectAsync(HttpStatusCode.OK, HttpMethod.Get,
            $"/api/jobs/{app.JobId}/activity?size=100", setup.Observer);

        var types = feed.GetProperty("items").EnumerateArray()
            .Select(item => item.GetProperty("type").GetString()!).ToList();
        Assert.Equal(feed.GetProperty("total").GetInt32(), types.Count);
        foreach (var expected in new[]
                 {
                     "team.created", "team.member_added", "stage.created", "application.stage_moved",
                     "assignment.added", "note.created", "task.created", "task.status_changed",
                 })
        {
            Assert.Contains(expected, types);
        }

        Assert.Single(types, "note.created");
        var raw = feed.GetRawText();
        Assert.DoesNotContain("body", raw);
        Assert.DoesNotContain("Personal secret", raw);
        Assert.DoesNotContain("Later hidden", raw);

        var forApplication = await ExpectAsync(HttpStatusCode.OK, HttpMethod.Get,
            $"/api/applications/{app.Id}/activity?size=100", setup.Reviewer);
        Assert.All(forApplication.GetProperty("items").EnumerateArray(),
            item => Assert.Equal(app.Id, item.GetProperty("applicationId").GetGuid()));
        Assert.True(forApplication.GetProperty("total").GetInt32() >= 4);
    }

    [Fact]
    public async Task Activity_ForAnAssigneeOutsideTheTeam_IsLimitedToTheirApplications()
    {
        var setup = await SeedTeamAsync();
        var app = setup.Application;
        var other = await SeedApplicationAsync(app.JobId);
        await ExpectAsync(HttpStatusCode.Created, HttpMethod.Post,
            $"/api/applications/{app.Id}/assignments", setup.Reviewer, new { userId = setup.Outsider.Id });
        await ExpectAsync(HttpStatusCode.Created, HttpMethod.Post,
            $"/api/applications/{other.Id}/notes", setup.Reviewer, new { body = "x" });

        var feed = await ExpectAsync(HttpStatusCode.OK, HttpMethod.Get,
            $"/api/jobs/{app.JobId}/activity", setup.Outsider);

        Assert.All(feed.GetProperty("items").EnumerateArray(),
            item => Assert.Equal(app.Id, item.GetProperty("applicationId").GetGuid()));
        Assert.Equal(1, feed.GetProperty("total").GetInt32());
    }
}
