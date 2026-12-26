using App.Api.Services;
using App.Core.DTOs;
using App.Core.Entities;
using App.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace App.Api.Endpoints;

public static partial class CollaborationEndpoints
{
    private const string TaskStatusMessage = "Status must be 'Todo', 'InProgress', 'Blocked', 'Done' or 'Cancelled'.";
    private const string PriorityMessage = "Priority must be 'Low', 'Normal', 'High' or 'Urgent'.";
    private const string TaskVisibilityMessage = "Visibility must be 'Personal' or 'Team'.";

    private static void MapTaskEndpoints(IEndpointRouteBuilder app)
    {
        var applications = app.MapGroup("/api/applications").WithTags("Tasks");
        applications.MapGet("/{applicationId:guid}/tasks", ListTasks);
        applications.MapPost("/{applicationId:guid}/tasks", CreateTask);
        applications.MapPost("/{applicationId:guid}/checklists/apply", ApplyChecklist);

        var tasks = app.MapGroup("/api/tasks").WithTags("Tasks");
        tasks.MapGet("/mine", MyTasks);
        tasks.MapPut("/{taskId:guid}", UpdateTask);
        tasks.MapDelete("/{taskId:guid}", DeleteTask);
        tasks.MapPost("/{taskId:guid}/assign", AssignTask);
        tasks.MapPost("/{taskId:guid}/start", StartTask);
        tasks.MapPost("/{taskId:guid}/block", BlockTask);
        tasks.MapPost("/{taskId:guid}/cancel", CancelTask);
        tasks.MapPost("/{taskId:guid}/reopen", ReopenTask);
        tasks.MapPost("/{taskId:guid}/complete", CompleteTask);
        tasks.MapPost("/{taskId:guid}/checklist", AddChecklistItem);
        tasks.MapDelete("/{taskId:guid}/checklist/{itemId:guid}", DeleteChecklistItem);

        var checklist = app.MapGroup("/api/checklist").WithTags("Tasks");
        checklist.MapPut("/{itemId:guid}/toggle", ToggleChecklistItem);

        var jobs = app.MapGroup("/api/jobs").WithTags("Tasks");
        jobs.MapGet("/{jobId:guid}/checklist-templates", ListTemplates);
        jobs.MapPost("/{jobId:guid}/checklist-templates", CreateTemplate);

        var templates = app.MapGroup("/api/checklist-templates").WithTags("Tasks");
        templates.MapPut("/{templateId:guid}", UpdateTemplate);
        templates.MapDelete("/{templateId:guid}", DeleteTemplate);
    }

    private static async Task<IResult> ListTasks(
        Guid applicationId,
        string? status,
        int? page,
        int? size,
        HttpContext ctx,
        AppDbContext db,
        JobServiceClient jobClient)
    {
        var (denied, _, scope) = await ResolveApplicationAsync(ctx, applicationId, db, jobClient, write: false);
        if (denied is not null) return denied;

        var userId = scope!.UserId;
        var query = db.RecruiterTasks
            .Where(task => task.ApplicationId == applicationId
                           && (task.Visibility == TaskVisibility.Team
                               || task.CreatedBy == userId
                               || task.AssigneeId == userId))
            .Include(task => task.Checklist)
            .AsQueryable();

        if (status is not null)
        {
            if (!EnumNames.TryParse(status, out RecruiterTaskStatus parsed))
                return BadRequest(TaskStatusMessage);
            query = query.Where(task => task.Status == parsed);
        }

        return await TaskPageAsync(query, page, size, ctx.RequestAborted);
    }

    private static async Task<IResult> MyTasks(
        string? status,
        bool? overdue,
        int? page,
        int? size,
        HttpContext ctx,
        AppDbContext db,
        JobServiceClient jobClient)
    {
        var (denied, userId, _) = RecruiterAccess.RequireRecruiter(ctx);
        if (denied is not null) return denied;

        var query = db.RecruiterTasks
            .Where(task => task.AssigneeId == userId)
            .Include(task => task.Checklist)
            .AsQueryable();

        if (status is not null)
        {
            if (!EnumNames.TryParse(status, out RecruiterTaskStatus parsed))
                return BadRequest(TaskStatusMessage);
            query = query.Where(task => task.Status == parsed);
        }

        if (overdue == true)
        {
            var now = DateTime.UtcNow;
            query = query.Where(task =>
                task.DueAtUtc != null
                && task.DueAtUtc < now
                && task.Status != RecruiterTaskStatus.Done
                && task.Status != RecruiterTaskStatus.Cancelled);
        }

        // Tasks of another company, or of a job whose hiring team no longer admits the caller, drop out.
        var jobIds = await query.Select(task => task.JobId).Distinct().ToListAsync(ctx.RequestAborted);
        var (refused, visible) = await RecruiterAccess.VisibleJobsAsync(ctx, db, jobClient, jobIds);
        if (refused is not null) return refused;

        var (readable, company, assigned) = visible!;
        query = query.Where(task =>
            readable.Contains(task.JobId)
            || (company.Contains(task.JobId)
                && task.ApplicationId != null
                && assigned.Contains(task.ApplicationId.Value)));

        return await TaskPageAsync(query, page, size, ctx.RequestAborted);
    }

    private static async Task<IResult> TaskPageAsync(
        IQueryable<RecruiterTask> query, int? page, int? size, CancellationToken ct)
    {
        var (pageNumber, pageSize) = Paging(page, size);
        var total = await query.CountAsync(ct);
        var items = await query
            .OrderBy(task => task.DueAtUtc == null)
            .ThenBy(task => task.DueAtUtc)
            .ThenByDescending(task => task.CreatedAt)
            .Skip(pageNumber * pageSize)
            .Take(pageSize)
            .ToListAsync(ct);

        var now = DateTime.UtcNow;
        return Results.Ok(new
        {
            items = items.Select(task => ToTaskDto(task, now)).ToArray(),
            page = pageNumber,
            size = pageSize,
            total,
        });
    }

    private static async Task<IResult> CreateTask(
        Guid applicationId,
        TaskCreateRequest request,
        HttpContext ctx,
        AppDbContext db,
        JobServiceClient jobClient,
        CompanyDirectoryClient directory)
    {
        var (denied, application, scope) = await ResolveApplicationAsync(ctx, applicationId, db, jobClient, write: true);
        if (denied is not null) return denied;

        var priority = TaskPriority.Normal;
        if (request.Priority is not null && !EnumNames.TryParse(request.Priority, out priority))
            return BadRequest(PriorityMessage);

        var visibility = TaskVisibility.Team;
        if (request.Visibility is not null && !EnumNames.TryParse(request.Visibility, out visibility))
            return BadRequest(TaskVisibilityMessage);

        var assignee = request.AssigneeId ?? scope!.UserId;
        var invalid = await EnsureAssignableAsync(ctx, db, directory, scope!, applicationId, assignee);
        if (invalid is not null) return invalid;

        RecruiterTask task;
        try
        {
            task = new RecruiterTask(
                application!.JobId,
                scope!.UserId,
                request.Title ?? "",
                applicationId: applicationId,
                description: request.Description,
                assigneeId: assignee,
                dueAtUtc: request.DueAtUtc,
                priority: priority,
                visibility: visibility);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(ex.Message);
        }

        db.RecruiterTasks.Add(task);
        RecordTask(db, ctx, scope, task, "task.created", subjectUserId: task.AssigneeId);
        await db.SaveChangesAsync(ctx.RequestAborted);

        return Results.Created($"/api/tasks/{task.Id}", ToTaskDto(task, DateTime.UtcNow));
    }

    private static async Task<IResult> UpdateTask(
        Guid taskId,
        TaskUpdateRequest request,
        HttpContext ctx,
        AppDbContext db,
        JobServiceClient jobClient)
    {
        var (denied, task, scope) = await ResolveTaskAsync(ctx, taskId, db, jobClient, write: true);
        if (denied is not null) return denied;

        var priority = task!.Priority;
        if (request.Priority is not null && !EnumNames.TryParse(request.Priority, out priority))
            return BadRequest(PriorityMessage);

        var visibility = task.Visibility;
        if (request.Visibility is not null && !EnumNames.TryParse(request.Visibility, out visibility))
            return BadRequest(TaskVisibilityMessage);

        var hiding = visibility == TaskVisibility.Personal && task.Visibility == TaskVisibility.Team;
        if (hiding && task.CreatedBy != scope!.UserId && task.AssigneeId != scope.UserId)
            return RecruiterAccess.Forbidden("Only the creator or assignee can make a task personal.");

        try
        {
            task.Update(
                request.Title ?? task.Title,
                request.HasDescription ? request.Description : task.Description,
                request.HasDueAtUtc ? request.DueAtUtc : task.DueAtUtc,
                priority,
                visibility);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(ex.Message);
        }
        catch (InvalidOperationException ex)
        {
            return Conflict(ex.Message);
        }

        if (hiding)
        {
            // The feed must not keep naming a task that is now private.
            db.ActivityEvents.RemoveRange(
                await db.ActivityEvents.Where(activity => activity.SubjectId == task.Id)
                    .ToListAsync(ctx.RequestAborted));
        }

        RecordTask(db, ctx, scope!, task, "task.updated");
        await db.SaveChangesAsync(ctx.RequestAborted);
        return Results.Ok(ToTaskDto(task, DateTime.UtcNow));
    }

    private static async Task<IResult> DeleteTask(
        Guid taskId,
        HttpContext ctx,
        AppDbContext db,
        JobServiceClient jobClient)
    {
        var (denied, task, scope) = await ResolveTaskAsync(ctx, taskId, db, jobClient, write: true);
        if (denied is not null) return denied;

        db.RecruiterTasks.Remove(task!);
        RecordTask(db, ctx, scope!, task!, "task.deleted");
        await db.SaveChangesAsync(ctx.RequestAborted);
        return Results.NoContent();
    }

    private static async Task<IResult> AssignTask(
        Guid taskId,
        TaskAssignRequest request,
        HttpContext ctx,
        AppDbContext db,
        JobServiceClient jobClient,
        CompanyDirectoryClient directory)
    {
        var (denied, task, scope) = await ResolveTaskAsync(ctx, taskId, db, jobClient, write: true);
        if (denied is not null) return denied;
        if (request.UserId == Guid.Empty)
            return BadRequest("UserId is required.");

        var invalid = await EnsureAssignableAsync(ctx, db, directory, scope!, task!.ApplicationId, request.UserId);
        if (invalid is not null) return invalid;

        task.Assign(request.UserId);
        RecordTask(db, ctx, scope!, task, "task.assigned", subjectUserId: request.UserId);
        await db.SaveChangesAsync(ctx.RequestAborted);
        return Results.Ok(ToTaskDto(task, DateTime.UtcNow));
    }

    private static Task<IResult> StartTask(Guid taskId, HttpContext ctx, AppDbContext db, JobServiceClient jobClient) =>
        ChangeTaskStatusAsync(taskId, ctx, db, jobClient, task => task.Start());

    private static Task<IResult> BlockTask(Guid taskId, HttpContext ctx, AppDbContext db, JobServiceClient jobClient) =>
        ChangeTaskStatusAsync(taskId, ctx, db, jobClient, task => task.Block());

    private static Task<IResult> CancelTask(Guid taskId, HttpContext ctx, AppDbContext db, JobServiceClient jobClient) =>
        ChangeTaskStatusAsync(taskId, ctx, db, jobClient, task => task.Cancel());

    private static Task<IResult> ReopenTask(Guid taskId, HttpContext ctx, AppDbContext db, JobServiceClient jobClient) =>
        ChangeTaskStatusAsync(taskId, ctx, db, jobClient, task => task.Reopen());

    private static Task<IResult> CompleteTask(Guid taskId, HttpContext ctx, AppDbContext db, JobServiceClient jobClient) =>
        ChangeTaskStatusAsync(taskId, ctx, db, jobClient, task => task.Complete());

    private static async Task<IResult> ChangeTaskStatusAsync(
        Guid taskId,
        HttpContext ctx,
        AppDbContext db,
        JobServiceClient jobClient,
        Action<RecruiterTask> transition)
    {
        var (denied, task, scope) = await ResolveTaskAsync(ctx, taskId, db, jobClient, write: true);
        if (denied is not null) return denied;

        var previous = task!.Status;
        try
        {
            transition(task);
        }
        catch (InvalidOperationException ex)
        {
            return Conflict(ex.Message);
        }

        RecordTask(db, ctx, scope!, task, "task.status_changed",
            from: previous.ToString(), to: task.Status.ToString());
        await db.SaveChangesAsync(ctx.RequestAborted);
        return Results.Ok(ToTaskDto(task, DateTime.UtcNow));
    }

    private static async Task<IResult> AddChecklistItem(
        Guid taskId,
        ChecklistItemCreateRequest request,
        HttpContext ctx,
        AppDbContext db,
        JobServiceClient jobClient)
    {
        var (denied, task, scope) = await ResolveTaskAsync(ctx, taskId, db, jobClient, write: true);
        if (denied is not null) return denied;

        ChecklistItem item;
        try
        {
            item = new ChecklistItem(task!.Id, request.Label ?? "", task.Checklist.Count);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(ex.Message);
        }

        db.ChecklistItems.Add(item);
        RecordTask(db, ctx, scope!, task, "task.checklist_item_added", to: item.Label);
        await db.SaveChangesAsync(ctx.RequestAborted);

        return Results.Created($"/api/tasks/{taskId}/checklist/{item.Id}", ToChecklistDto(item));
    }

    private static async Task<IResult> ToggleChecklistItem(
        Guid itemId,
        HttpContext ctx,
        AppDbContext db,
        JobServiceClient jobClient)
    {
        var (denied, _, _) = RecruiterAccess.RequireRecruiter(ctx);
        if (denied is not null) return denied;

        var taskId = await db.ChecklistItems
            .Where(candidate => candidate.Id == itemId)
            .Select(candidate => (Guid?)candidate.TaskId)
            .FirstOrDefaultAsync(ctx.RequestAborted);
        if (taskId is null)
            return NotFound("Checklist item not found.");

        var (refused, task, scope) = await ResolveTaskAsync(ctx, taskId.Value, db, jobClient, write: true);
        if (refused is not null) return refused;

        var item = task!.Checklist.First(candidate => candidate.Id == itemId);
        item.Toggle(scope!.UserId);
        RecordTask(db, ctx, scope, task,
            item.IsDone ? "task.checklist_item_completed" : "task.checklist_item_reopened", to: item.Label);
        await db.SaveChangesAsync(ctx.RequestAborted);

        return Results.Ok(ToChecklistDto(item));
    }

    private static async Task<IResult> DeleteChecklistItem(
        Guid taskId,
        Guid itemId,
        HttpContext ctx,
        AppDbContext db,
        JobServiceClient jobClient)
    {
        var (denied, task, scope) = await ResolveTaskAsync(ctx, taskId, db, jobClient, write: true);
        if (denied is not null) return denied;

        var item = task!.Checklist.FirstOrDefault(candidate => candidate.Id == itemId);
        if (item is null)
            return NotFound("Checklist item not found.");

        db.ChecklistItems.Remove(item);
        RecordTask(db, ctx, scope!, task, "task.checklist_item_removed", from: item.Label);
        await db.SaveChangesAsync(ctx.RequestAborted);
        return Results.NoContent();
    }

    private static async Task<IResult> ListTemplates(
        Guid jobId,
        HttpContext ctx,
        AppDbContext db,
        JobServiceClient jobClient)
    {
        var (denied, _) = await ResolveJobReadAsync(ctx, jobId, db, jobClient);
        if (denied is not null) return denied;

        var templates = await db.StageChecklistTemplates
            .Where(template => template.JobId == jobId)
            .Include(template => template.Items)
            .OrderBy(template => template.CreatedAt)
            .ToListAsync(ctx.RequestAborted);

        return Results.Ok(templates.Select(ToTemplateDto));
    }

    private static async Task<IResult> CreateTemplate(
        Guid jobId,
        ChecklistTemplateCreateRequest request,
        HttpContext ctx,
        AppDbContext db,
        JobServiceClient jobClient)
    {
        var (denied, scope) = await ResolveJobConfigureAsync(ctx, jobId, db, jobClient);
        if (denied is not null) return denied;

        var invalid = await ValidateTemplateAsync(db, jobId, request.StageId, request.Items, ctx.RequestAborted);
        if (invalid is not null) return invalid;

        StageChecklistTemplate template;
        try
        {
            template = new StageChecklistTemplate(jobId, request.StageId, request.Name ?? "", scope!.UserId);
            foreach (var item in BuildTemplateItems(template.Id, request.Items!))
                template.Items.Add(item);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(ex.Message);
        }

        db.StageChecklistTemplates.Add(template);
        await db.SaveChangesAsync(ctx.RequestAborted);

        return Results.Created($"/api/jobs/{jobId}/checklist-templates/{template.Id}", new { template.Id });
    }

    private static async Task<IResult> UpdateTemplate(
        Guid templateId,
        ChecklistTemplateUpdateRequest request,
        HttpContext ctx,
        AppDbContext db,
        JobServiceClient jobClient)
    {
        var (denied, template) = await ResolveTemplateAsync(ctx, templateId, db, jobClient);
        if (denied is not null) return denied;

        var invalid = await ValidateTemplateAsync(
            db, template!.JobId, request.StageId, request.Items, ctx.RequestAborted);
        if (invalid is not null) return invalid;

        List<StageChecklistTemplateItem> items;
        try
        {
            template.Rename(request.Name ?? "");
            items = BuildTemplateItems(template.Id, request.Items!);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(ex.Message);
        }

        template.AssignStage(request.StageId);
        db.StageChecklistTemplateItems.RemoveRange(template.Items.ToArray());
        db.StageChecklistTemplateItems.AddRange(items);
        await db.SaveChangesAsync(ctx.RequestAborted);

        return Results.Ok(ToTemplateDto(template));
    }

    private static async Task<IResult> DeleteTemplate(
        Guid templateId,
        HttpContext ctx,
        AppDbContext db,
        JobServiceClient jobClient)
    {
        var (denied, template) = await ResolveTemplateAsync(ctx, templateId, db, jobClient);
        if (denied is not null) return denied;

        db.StageChecklistTemplates.Remove(template!);
        await db.SaveChangesAsync(ctx.RequestAborted);
        return Results.NoContent();
    }

    private static async Task<(IResult? Denied, StageChecklistTemplate? Template)> ResolveTemplateAsync(
        HttpContext ctx,
        Guid templateId,
        AppDbContext db,
        JobServiceClient jobClient)
    {
        var (denied, _, _) = RecruiterAccess.RequireRecruiter(ctx);
        if (denied is not null)
            return (denied, null);

        var template = await db.StageChecklistTemplates
            .Include(candidate => candidate.Items)
            .FirstOrDefaultAsync(candidate => candidate.Id == templateId, ctx.RequestAborted);
        if (template is null)
            return (NotFound("Checklist template not found."), null);

        var (refused, _) = await ResolveJobConfigureAsync(
            ctx, template.JobId, db, jobClient, "Checklist template not found.");
        return (refused, template);
    }

    private static async Task<IResult?> ValidateTemplateAsync(
        AppDbContext db,
        Guid jobId,
        Guid? stageId,
        IReadOnlyList<ChecklistTemplateItemRequest>? items,
        CancellationToken ct)
    {
        if (items is null || items.Count == 0)
            return BadRequest("At least one checklist item is required.");

        return stageId is null
               || await db.PipelineStages.AnyAsync(stage => stage.Id == stageId && stage.JobId == jobId, ct)
            ? null
            : BadRequest("Stage not found for this job.");
    }

    private static List<StageChecklistTemplateItem> BuildTemplateItems(
        Guid templateId, IReadOnlyList<ChecklistTemplateItemRequest> items) =>
        items
            .Select((item, index) => new StageChecklistTemplateItem(
                templateId, item.Label ?? "", item.CreatesTask, item.DueOffsetDays, index))
            .ToList();

    private static async Task<IResult> ApplyChecklist(
        Guid applicationId,
        ApplyChecklistRequest request,
        HttpContext ctx,
        AppDbContext db,
        JobServiceClient jobClient)
    {
        var (denied, application, scope) = await ResolveApplicationAsync(ctx, applicationId, db, jobClient, write: true);
        if (denied is not null) return denied;

        var template = await db.StageChecklistTemplates
            .Include(candidate => candidate.Items)
            .FirstOrDefaultAsync(candidate => candidate.Id == request.TemplateId, ctx.RequestAborted);

        if (template is null || template.JobId != application!.JobId)
            return NotFound("Checklist template not found.");

        var created = AddTemplateTasks(ctx, db, scope!, application, template);
        await db.SaveChangesAsync(ctx.RequestAborted);

        return Results.Created($"/api/tasks/{created[0].Id}", new
        {
            taskId = created[0].Id,
            createdTasks = created.Select(task => task.Id).ToArray(),
        });
    }

    /// <summary>
    /// One task carrying the whole checklist, then one per item marked to create its own. All assigned to
    /// the caller.
    /// </summary>
    private static List<RecruiterTask> AddTemplateTasks(
        HttpContext ctx,
        AppDbContext db,
        JobScope scope,
        Application application,
        StageChecklistTemplate template)
    {
        var now = DateTime.UtcNow;
        var parent = new RecruiterTask(
            application.JobId,
            scope.UserId,
            template.Name,
            applicationId: application.Id,
            templateId: template.Id,
            assigneeId: scope.UserId);

        var created = new List<RecruiterTask> { parent };
        foreach (var item in template.Items.OrderBy(item => item.SortOrder))
        {
            parent.Checklist.Add(new ChecklistItem(parent.Id, item.Label, item.SortOrder));

            if (!item.CreatesTask)
                continue;

            created.Add(new RecruiterTask(
                application.JobId,
                scope.UserId,
                item.Label,
                applicationId: application.Id,
                templateId: template.Id,
                assigneeId: scope.UserId,
                dueAtUtc: item.DueOffsetDays is null ? null : now.AddDays(item.DueOffsetDays.Value)));
        }

        db.RecruiterTasks.AddRange(created);
        foreach (var task in created)
            RecordTask(db, ctx, scope, task, "task.created", subjectUserId: task.AssigneeId);

        return created;
    }

    /// <summary>An assignee is a recruiter of the company who can actually work the task.</summary>
    private static async Task<IResult?> EnsureAssignableAsync(
        HttpContext ctx,
        AppDbContext db,
        CompanyDirectoryClient directory,
        JobScope scope,
        Guid? applicationId,
        Guid assigneeId)
    {
        if (assigneeId == scope.UserId)
            return null;

        var invalid = await RecruiterAccess.EnsureCompanyRecruitersAsync(
            ctx, directory, scope.Job.CompanyId, scope.UserId, assigneeId);
        if (invalid is not null)
            return invalid;

        var assigned = applicationId is { } id
                       && await RecruiterAccess.IsAssignedAsync(db, id, assigneeId, ctx.RequestAborted);
        return scope.AccessFor(assigneeId).CanWork(assigned)
            ? null
            : BadRequest("The assignee cannot work this application: add them to the hiring team or assign it first.");
    }

    private static async Task<(IResult? Denied, RecruiterTask? Task, JobScope? Scope)> ResolveTaskAsync(
        HttpContext ctx,
        Guid taskId,
        AppDbContext db,
        JobServiceClient jobClient,
        bool write)
    {
        var (denied, userId, _) = RecruiterAccess.RequireRecruiter(ctx);
        if (denied is not null)
            return (denied, null, null);

        var task = await db.RecruiterTasks
            .Include(candidate => candidate.Checklist)
            .FirstOrDefaultAsync(candidate => candidate.Id == taskId, ctx.RequestAborted);
        if (task is null)
            return (NotFound("Task not found."), null, null);

        var (refused, scope) = await RecruiterAccess.ResolveJobAsync(ctx, db, jobClient, task.JobId, "Task not found.");
        if (refused is not null)
            return (refused, null, null);

        var assigned = task.ApplicationId is { } applicationId
                       && await RecruiterAccess.IsAssignedAsync(db, applicationId, userId, ctx.RequestAborted);
        if (!scope!.Access.CanRead(assigned))
            return (RecruiterAccess.NotOnTeam(), null, null);
        if (task.Visibility == TaskVisibility.Personal && task.CreatedBy != userId && task.AssigneeId != userId)
            return (NotFound("Task not found."), null, null);
        if (write && !scope.Access.CanWork(assigned))
            return (RecruiterAccess.NotOnTeam(), null, null);

        return (null, task, scope);
    }

    private static void RecordTask(
        AppDbContext db,
        HttpContext ctx,
        JobScope scope,
        RecruiterTask task,
        string type,
        Guid? subjectUserId = null,
        string? from = null,
        string? to = null)
    {
        if (task.Visibility == TaskVisibility.Team)
        {
            Record(db, ctx, scope, type, task.Id,
                applicationId: task.ApplicationId, subjectUserId: subjectUserId, label: task.Title, from: from, to: to);
        }
    }

    private static object ToTemplateDto(StageChecklistTemplate template) => new
    {
        template.Id,
        template.JobId,
        template.StageId,
        template.Name,
        template.CreatedBy,
        items = template.Items
            .OrderBy(item => item.SortOrder)
            .Select(item => new
            {
                item.Id,
                item.Label,
                item.CreatesTask,
                item.DueOffsetDays,
                item.SortOrder,
            })
            .ToArray(),
    };

    private static ChecklistItemDto ToChecklistDto(ChecklistItem item) => new(
        item.Id, item.Label, item.IsDone, item.DoneBy, item.DoneAt, item.SortOrder);

    private static TaskDto ToTaskDto(RecruiterTask task, DateTime nowUtc) => new(
        task.Id,
        task.JobId,
        task.ApplicationId,
        task.TemplateId,
        task.Title,
        task.Description,
        task.CreatedBy,
        task.AssigneeId,
        task.DueAtUtc,
        task.Priority.ToString(),
        task.Status.ToString(),
        task.Visibility.ToString(),
        task.CompletedAt,
        task.IsOverdue(nowUtc),
        task.Checklist
            .OrderBy(item => item.SortOrder)
            .Select(ToChecklistDto)
            .ToArray());
}
