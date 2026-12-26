using App.Api.Services;
using App.Core.DTOs;
using App.Core.Entities;
using App.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace App.Api.Endpoints;

public static partial class CollaborationEndpoints
{
    private static void MapActivityEndpoints(IEndpointRouteBuilder app)
    {
        app.MapGet("/api/jobs/{jobId:guid}/activity", JobActivity).WithTags("Activity");
        app.MapGet("/api/applications/{applicationId:guid}/activity", ApplicationActivity).WithTags("Activity");
    }

    private static async Task<IResult> JobActivity(
        Guid jobId,
        int? page,
        int? size,
        HttpContext ctx,
        AppDbContext db,
        JobServiceClient jobClient)
    {
        var (denied, scope) = await ResolveJobReadAsync(ctx, jobId, db, jobClient);
        if (denied is not null) return denied;

        var query = db.ActivityEvents.AsNoTracking().Where(activity => activity.JobId == jobId);
        if (!scope!.Access.CanReadAll)
        {
            var assigned = await RecruiterAccess.AssignedApplicationsAsync(db, scope, ctx.RequestAborted);
            query = query.Where(activity =>
                activity.ApplicationId != null && assigned.Contains(activity.ApplicationId.Value));
        }

        return await ActivityPageAsync(query, page, size, ctx.RequestAborted);
    }

    private static async Task<IResult> ApplicationActivity(
        Guid applicationId,
        int? page,
        int? size,
        HttpContext ctx,
        AppDbContext db,
        JobServiceClient jobClient)
    {
        var (denied, _, _) = await ResolveApplicationAsync(ctx, applicationId, db, jobClient, write: false);
        if (denied is not null) return denied;

        var query = db.ActivityEvents.AsNoTracking().Where(activity => activity.ApplicationId == applicationId);
        return await ActivityPageAsync(query, page, size, ctx.RequestAborted);
    }

    private static async Task<IResult> ActivityPageAsync(
        IQueryable<ActivityEvent> query, int? page, int? size, CancellationToken ct)
    {
        var (pageNumber, pageSize) = Paging(page, size);
        var total = await query.CountAsync(ct);
        var items = await query
            .OrderByDescending(activity => activity.CreatedAt)
            .ThenBy(activity => activity.Id)
            .Skip(pageNumber * pageSize)
            .Take(pageSize)
            .Select(activity => new ActivityDto(
                activity.Id,
                activity.JobId,
                activity.ApplicationId,
                activity.Type,
                activity.ActorId,
                activity.ActorName,
                activity.SubjectId,
                activity.SubjectUserId,
                activity.Label,
                activity.FromValue,
                activity.ToValue,
                activity.CreatedAt))
            .ToListAsync(ct);

        return Results.Ok(new { items, page = pageNumber, size = pageSize, total });
    }

    private static void Record(
        AppDbContext db,
        HttpContext ctx,
        JobScope scope,
        string type,
        Guid subjectId,
        Guid? applicationId = null,
        Guid? subjectUserId = null,
        string? label = null,
        string? from = null,
        string? to = null) =>
        db.ActivityEvents.Add(new ActivityEvent(
            scope.JobId,
            scope.UserId,
            ActorName(ctx),
            type,
            subjectId,
            applicationId,
            subjectUserId,
            label,
            from,
            to));
}
