using App.Api.Services;
using App.Core.DTOs;
using App.Core.Entities;
using App.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace App.Api.Endpoints;

public static partial class CollaborationEndpoints
{
    private const string DuplicateStageMessage = "A pipeline stage with this name already exists for the job.";
    private const string StageKindMessage = "Kind must be 'Active', 'Hired' or 'Rejected'.";

    private static void MapStageEndpoints(IEndpointRouteBuilder app)
    {
        var jobs = app.MapGroup("/api/jobs").WithTags("Pipeline");
        jobs.MapGet("/{jobId:guid}/pipeline-stages", ListStages);
        jobs.MapPost("/{jobId:guid}/pipeline-stages", CreateStage);

        var stages = app.MapGroup("/api/pipeline-stages").WithTags("Pipeline");
        stages.MapPut("/{stageId:guid}", UpdateStage);
        stages.MapDelete("/{stageId:guid}", DeleteStage);

        app.MapPut("/api/applications/{applicationId:guid}/stage", MoveStage).WithTags("Pipeline");
    }

    private static async Task<IResult> ListStages(
        Guid jobId,
        HttpContext ctx,
        AppDbContext db,
        JobServiceClient jobClient)
    {
        var (denied, _) = await ResolveJobReadAsync(ctx, jobId, db, jobClient);
        if (denied is not null) return denied;

        var stages = await db.PipelineStages
            .Where(stage => stage.JobId == jobId)
            .OrderBy(stage => stage.SortOrder)
            .ToListAsync(ctx.RequestAborted);

        return Results.Ok(stages.Select(ToDto));
    }

    private static async Task<IResult> CreateStage(
        Guid jobId,
        PipelineStageRequest request,
        HttpContext ctx,
        AppDbContext db,
        JobServiceClient jobClient)
    {
        var (denied, scope) = await ResolveJobConfigureAsync(ctx, jobId, db, jobClient);
        if (denied is not null) return denied;

        var kind = PipelineStageKind.Active;
        if (request.Kind is not null && !EnumNames.TryParse(request.Kind, out kind))
            return BadRequest(StageKindMessage);

        var name = request.Name?.Trim();
        if (string.IsNullOrEmpty(name))
            return BadRequest("Name is required.");

        if (await StageNameTakenAsync(db, jobId, name, exceptId: null, ctx.RequestAborted))
            return Conflict(DuplicateStageMessage);

        var sortOrder = request.SortOrder
                        ?? (await db.PipelineStages
                            .Where(stage => stage.JobId == jobId)
                            .Select(stage => (int?)stage.SortOrder)
                            .MaxAsync(ctx.RequestAborted) ?? -1) + 1;

        PipelineStage stage;
        try
        {
            stage = new PipelineStage(jobId, name, sortOrder, kind, scope!.UserId);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(ex.Message);
        }

        db.PipelineStages.Add(stage);
        Record(db, ctx, scope, "stage.created", stage.Id, label: stage.Name);
        try
        {
            await db.SaveChangesAsync(ctx.RequestAborted);
        }
        catch (DbUpdateException)
        {
            return Conflict(DuplicateStageMessage);
        }

        return Results.Created($"/api/pipeline-stages/{stage.Id}", ToDto(stage));
    }

    private static async Task<IResult> UpdateStage(
        Guid stageId,
        PipelineStageRequest request,
        HttpContext ctx,
        AppDbContext db,
        JobServiceClient jobClient)
    {
        var (denied, stage, scope) = await ResolveStageAsync(ctx, stageId, db, jobClient);
        if (denied is not null) return denied;

        var previous = stage!.Name;
        try
        {
            if (request.Kind is not null)
            {
                if (!EnumNames.TryParse(request.Kind, out PipelineStageKind kind))
                    return BadRequest(StageKindMessage);
                stage.ChangeKind(kind);
            }

            if (request.SortOrder is not null)
                stage.Reorder(request.SortOrder.Value);

            if (request.Name is not null)
                stage.Rename(request.Name);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(ex.Message);
        }

        if (stage.Name != previous
            && await StageNameTakenAsync(db, stage.JobId, stage.Name, stage.Id, ctx.RequestAborted))
            return Conflict(DuplicateStageMessage);

        var renamed = stage.Name != previous;
        Record(db, ctx, scope!, "stage.updated", stage.Id,
            label: stage.Name, from: renamed ? previous : null, to: renamed ? stage.Name : null);
        try
        {
            await db.SaveChangesAsync(ctx.RequestAborted);
        }
        catch (DbUpdateException)
        {
            return Conflict(DuplicateStageMessage);
        }

        return Results.Ok(ToDto(stage));
    }

    private static async Task<IResult> DeleteStage(
        Guid stageId,
        HttpContext ctx,
        AppDbContext db,
        JobServiceClient jobClient)
    {
        const string inUse = "Move the applications in this stage to another one before deleting it.";

        var (denied, stage, scope) = await ResolveStageAsync(ctx, stageId, db, jobClient);
        if (denied is not null) return denied;

        if (await db.Applications.AnyAsync(application => application.PipelineStageId == stageId, ctx.RequestAborted))
            return Conflict(inUse);

        var templates = await db.StageChecklistTemplates
            .Where(template => template.StageId == stageId)
            .ToListAsync(ctx.RequestAborted);
        foreach (var template in templates)
            template.AssignStage(null);

        db.PipelineStages.Remove(stage!);
        Record(db, ctx, scope!, "stage.deleted", stage!.Id, label: stage.Name);
        try
        {
            await db.SaveChangesAsync(ctx.RequestAborted);
        }
        catch (DbUpdateException)
        {
            return Conflict(inUse);
        }

        return Results.NoContent();
    }

    private static async Task<IResult> MoveStage(
        Guid applicationId,
        StageMoveRequest request,
        HttpContext ctx,
        AppDbContext db,
        JobServiceClient jobClient)
    {
        const string movedMessage = "The application was moved by someone else. Reload and try again.";

        var (denied, application, scope) = await ResolveApplicationAsync(ctx, applicationId, db, jobClient, write: true);
        if (denied is not null) return denied;

        var stage = await db.PipelineStages.FirstOrDefaultAsync(
            candidate => candidate.Id == request.StageId && candidate.JobId == application!.JobId,
            ctx.RequestAborted);
        if (stage is null)
            return BadRequest("Stage not found for this job.");

        var previous = application!.PipelineStageId;
        if (previous != request.ExpectedStageId)
            return Results.Conflict(new { message = movedMessage, currentStageId = previous });
        if (previous == stage.Id)
            return Results.Ok(new StageMoveDto(applicationId, stage.Id, previous, []));

        var previousName = previous is null
            ? null
            : await db.PipelineStages
                .Where(candidate => candidate.Id == previous)
                .Select(candidate => candidate.Name)
                .FirstOrDefaultAsync(ctx.RequestAborted);

        application.MoveToStage(stage.Id);
        Record(db, ctx, scope!, "application.stage_moved", stage.Id,
            applicationId: applicationId, label: stage.Name, from: previousName, to: stage.Name);
        var created = await CreateStageTasksAsync(ctx, db, scope!, application, stage.Id);

        try
        {
            await db.SaveChangesAsync(ctx.RequestAborted);
        }
        catch (DbUpdateException)
        {
            // Includes the row version conflict of two concurrent moves.
            return Conflict(movedMessage);
        }

        return Results.Ok(new StageMoveDto(applicationId, stage.Id, previous, created));
    }

    /// <summary>Creates the tasks of the stage's templates that never ran for this application (TASK-03).</summary>
    private static async Task<IReadOnlyList<Guid>> CreateStageTasksAsync(
        HttpContext ctx,
        AppDbContext db,
        JobScope scope,
        Application application,
        Guid stageId)
    {
        var done = db.StageTaskRuns.Where(run => run.ApplicationId == application.Id);
        var applied = db.RecruiterTasks.Where(task => task.ApplicationId == application.Id);
        var templates = await db.StageChecklistTemplates
            .Where(template => template.JobId == application.JobId
                               && template.StageId == stageId
                               && !done.Any(run => run.TemplateId == template.Id)
                               && !applied.Any(task => task.TemplateId == template.Id))
            .Include(template => template.Items)
            .OrderBy(template => template.CreatedAt)
            .ToListAsync(ctx.RequestAborted);

        var created = new List<Guid>();
        foreach (var template in templates)
        {
            db.StageTaskRuns.Add(new StageTaskRun(application.Id, template.Id));
            created.AddRange(AddTemplateTasks(ctx, db, scope, application, template).Select(task => task.Id));
        }

        return created;
    }

    private static async Task<(IResult? Denied, PipelineStage? Stage, JobScope? Scope)> ResolveStageAsync(
        HttpContext ctx,
        Guid stageId,
        AppDbContext db,
        JobServiceClient jobClient)
    {
        var (denied, _, _) = RecruiterAccess.RequireRecruiter(ctx);
        if (denied is not null)
            return (denied, null, null);

        var stage = await db.PipelineStages
            .FirstOrDefaultAsync(candidate => candidate.Id == stageId, ctx.RequestAborted);
        if (stage is null)
            return (NotFound("Pipeline stage not found."), null, null);

        var (refused, scope) = await ResolveJobConfigureAsync(
            ctx, stage.JobId, db, jobClient, "Pipeline stage not found.");
        return (refused, stage, scope);
    }

    private static Task<bool> StageNameTakenAsync(
        AppDbContext db, Guid jobId, string name, Guid? exceptId, CancellationToken ct) =>
        db.PipelineStages.AnyAsync(
            stage => stage.JobId == jobId && stage.Name == name && stage.Id != exceptId, ct);

    private static PipelineStageDto ToDto(PipelineStage stage) => new(
        stage.Id, stage.JobId, stage.Name, stage.SortOrder, stage.Kind.ToString());
}
