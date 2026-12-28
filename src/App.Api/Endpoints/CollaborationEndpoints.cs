using System.Security.Claims;
using App.Api.Services;
using App.Core.DTOs;
using App.Core.Entities;
using App.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace App.Api.Endpoints;

/// <summary>
/// Recruiter collaboration (SRS COLLAB, TASK). Recruiters only; who may read or change what follows
/// <see cref="RecruiterAccess"/>.
/// </summary>
public static partial class CollaborationEndpoints
{
    public static IEndpointRouteBuilder MapCollaborationEndpoints(this IEndpointRouteBuilder app)
    {
        var applications = app.MapGroup("/api/applications").WithTags("Collaboration");
        applications.MapGet("/{applicationId:guid}/notes", ListNotes);
        applications.MapPost("/{applicationId:guid}/notes", CreateNote);
        applications.MapPut("/{applicationId:guid}/notes/{noteId:guid}", UpdateNote);
        applications.MapDelete("/{applicationId:guid}/notes/{noteId:guid}", DeleteNote);
        applications.MapGet("/{applicationId:guid}/assignments", ListAssignments);
        applications.MapPost("/{applicationId:guid}/assignments", Assign);
        applications.MapDelete("/{applicationId:guid}/assignments/{userId:guid}", Unassign);

        MapTeamEndpoints(app);
        MapStageEndpoints(app);
        MapTaskEndpoints(app);
        MapActivityEndpoints(app);

        return app;
    }

    private static async Task<(IResult? Denied, Application? Application, JobScope? Scope)> ResolveApplicationAsync(
        HttpContext ctx,
        Guid applicationId,
        AppDbContext db,
        JobServiceClient jobClient,
        bool write)
    {
        var (denied, _, _) = RecruiterAccess.RequireRecruiter(ctx);
        if (denied is not null)
            return (denied, null, null);

        var application = await db.Applications
            .FirstOrDefaultAsync(candidate => candidate.Id == applicationId, ctx.RequestAborted);
        if (application is null)
            return (NotFound("Application not found."), null, null);

        var (refused, scope) = await RecruiterAccess.ResolveApplicationAsync(
            ctx, db, jobClient, application.Id, application.JobId, write);
        return (refused, application, scope);
    }

    /// <summary>Job-level configuration is readable by whoever can read at least one of its applications.</summary>
    private static async Task<(IResult? Denied, JobScope? Scope)> ResolveJobReadAsync(
        HttpContext ctx, Guid jobId, AppDbContext db, JobServiceClient jobClient, string notFoundMessage = "Job not found.")
    {
        var (denied, scope) = await RecruiterAccess.ResolveJobAsync(ctx, db, jobClient, jobId, notFoundMessage);
        if (denied is not null)
            return (denied, null);
        if (scope!.Access.CanReadAll)
            return (null, scope);

        var assigned = await RecruiterAccess.AssignedApplicationsAsync(db, scope, ctx.RequestAborted);
        return assigned.Count > 0 ? (null, scope) : (RecruiterAccess.NotOnTeam(), null);
    }

    private static async Task<(IResult? Denied, JobScope? Scope)> ResolveJobConfigureAsync(
        HttpContext ctx, Guid jobId, AppDbContext db, JobServiceClient jobClient, string notFoundMessage = "Job not found.")
    {
        var (denied, scope) = await RecruiterAccess.ResolveJobAsync(ctx, db, jobClient, jobId, notFoundMessage);
        if (denied is not null)
            return (denied, null);

        return scope!.Access.CanConfigure ? (null, scope) : (RecruiterAccess.NotOnTeam(), null);
    }

    private static async Task<IResult> ListNotes(
        Guid applicationId,
        int? page,
        int? size,
        HttpContext ctx,
        AppDbContext db,
        JobServiceClient jobClient)
    {
        var (denied, _, scope) = await ResolveApplicationAsync(ctx, applicationId, db, jobClient, write: false);
        if (denied is not null) return denied;

        var userId = scope!.UserId;
        var query = db.ApplicationNotes
            .Where(note => note.ApplicationId == applicationId
                           && note.DeletedAt == null
                           && (note.Visibility == NoteVisibility.Team || note.AuthorId == userId))
            .Include(note => note.Mentions);

        var (pageNumber, pageSize) = Paging(page, size);
        var total = await query.CountAsync(ctx.RequestAborted);
        var items = await query
            .OrderByDescending(note => note.CreatedAt)
            .Skip(pageNumber * pageSize)
            .Take(pageSize)
            .ToListAsync(ctx.RequestAborted);

        return Results.Ok(new
        {
            items = items.Select(ToDto).ToArray(),
            page = pageNumber,
            size = pageSize,
            total,
        });
    }

    private static async Task<IResult> CreateNote(
        Guid applicationId,
        NoteCreateRequest request,
        HttpContext ctx,
        AppDbContext db,
        JobServiceClient jobClient,
        CompanyDirectoryClient directory)
    {
        var (denied, application, scope) = await ResolveApplicationAsync(ctx, applicationId, db, jobClient, write: true);
        if (denied is not null) return denied;

        NoteVisibility visibility = NoteVisibility.Team;
        if (request.Visibility is not null && !EnumNames.TryParse(request.Visibility, out visibility))
            return BadRequest("Visibility must be 'Team' or 'Private'.");

        if (request.ParentNoteId is not null)
        {
            // Another user's private note must look absent, not merely refused.
            var parent = await db.ApplicationNotes.AsNoTracking().FirstOrDefaultAsync(
                note => note.Id == request.ParentNoteId
                        && note.ApplicationId == applicationId
                        && note.DeletedAt == null
                        && (note.Visibility == NoteVisibility.Team || note.AuthorId == scope!.UserId),
                ctx.RequestAborted);
            if (parent is null)
                return BadRequest("Parent note not found.");

            // A team reply to a private note would reach readers who cannot see what it replies to.
            if (parent.Visibility == NoteVisibility.Private)
            {
                if (request.Visibility is not null && visibility != NoteVisibility.Private)
                    return BadRequest("A reply to a private note must be private.");
                visibility = NoteVisibility.Private;
            }
        }

        var body = RichTextHtmlSanitizer.Sanitize(request.Body);
        if (!RichTextHtmlSanitizer.HasText(body))
            return BadRequest("Body is required.");

        ApplicationNote note;
        try
        {
            note = new ApplicationNote(
                applicationId,
                scope!.UserId,
                body,
                visibility,
                request.ParentNoteId,
                ActorName(ctx));
        }
        catch (ArgumentException ex)
        {
            return BadRequest(ex.Message);
        }

        var mentions = Core.Collaboration.MentionExtractor.Extract(note.Body);
        var invalid = await RecruiterAccess.EnsureCompanyRecruitersAsync(
            ctx, directory, scope.Job.CompanyId, scope.UserId, mentions);
        if (invalid is not null) return invalid;

        foreach (var mentioned in mentions)
            note.Mentions.Add(new NoteMention(note.Id, mentioned));

        db.ApplicationNotes.Add(note);
        RecordNote(db, ctx, scope, application!, note, "note.created");
        await db.SaveChangesAsync(ctx.RequestAborted);

        return Results.Created(
            $"/api/applications/{applicationId}/notes/{note.Id}",
            ToDto(note));
    }

    private static async Task<IResult> UpdateNote(
        Guid applicationId,
        Guid noteId,
        NoteUpdateRequest request,
        HttpContext ctx,
        AppDbContext db,
        JobServiceClient jobClient,
        CompanyDirectoryClient directory)
    {
        var (denied, application, scope) = await ResolveApplicationAsync(ctx, applicationId, db, jobClient, write: true);
        if (denied is not null) return denied;

        var note = await db.ApplicationNotes
            .Include(candidate => candidate.Mentions)
            .FirstOrDefaultAsync(candidate => candidate.Id == noteId
                                              && candidate.ApplicationId == applicationId,
                ctx.RequestAborted);

        if (note is null || note.IsDeleted || !CanSeeNote(note, scope!.UserId))
            return NotFound("Note not found.");
        if (note.AuthorId != scope.UserId)
            return RecruiterAccess.Forbidden();

        var editedBody = RichTextHtmlSanitizer.Sanitize(request.Body);
        if (!RichTextHtmlSanitizer.HasText(editedBody))
            return BadRequest("Body is required.");

        try
        {
            note.Edit(editedBody);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(ex.Message);
        }

        var mentioned = Core.Collaboration.MentionExtractor.Extract(note.Body);
        var added = mentioned.Except(note.Mentions.Select(mention => mention.MentionedUserId)).ToArray();
        var invalid = await RecruiterAccess.EnsureCompanyRecruitersAsync(
            ctx, directory, scope.Job.CompanyId, scope.UserId, added);
        if (invalid is not null) return invalid;

        db.NoteMentions.RemoveRange(
            note.Mentions.Where(mention => !mentioned.Contains(mention.MentionedUserId)).ToArray());
        // Added through the set: a key generated by the entity would otherwise be tracked as an update.
        db.NoteMentions.AddRange(added.Select(userId => new NoteMention(note.Id, userId)));

        RecordNote(db, ctx, scope, application!, note, "note.updated");
        await db.SaveChangesAsync(ctx.RequestAborted);

        return Results.Ok(ToDto(note));
    }

    private static async Task<IResult> DeleteNote(
        Guid applicationId,
        Guid noteId,
        HttpContext ctx,
        AppDbContext db,
        JobServiceClient jobClient)
    {
        var (denied, application, scope) = await ResolveApplicationAsync(ctx, applicationId, db, jobClient, write: true);
        if (denied is not null) return denied;

        var note = await db.ApplicationNotes.FirstOrDefaultAsync(
            candidate => candidate.Id == noteId && candidate.ApplicationId == applicationId,
            ctx.RequestAborted);

        if (note is null || note.IsDeleted || !CanSeeNote(note, scope!.UserId))
            return NotFound("Note not found.");
        if (note.AuthorId != scope.UserId)
            return RecruiterAccess.Forbidden();

        note.SoftDelete();
        RecordNote(db, ctx, scope, application!, note, "note.deleted");
        await db.SaveChangesAsync(ctx.RequestAborted);

        return Results.NoContent();
    }

    private static async Task<IResult> ListAssignments(
        Guid applicationId,
        HttpContext ctx,
        AppDbContext db,
        JobServiceClient jobClient)
    {
        var (denied, _, _) = await ResolveApplicationAsync(ctx, applicationId, db, jobClient, write: false);
        if (denied is not null) return denied;

        var items = await db.ApplicationAssignments
            .Where(assignment => assignment.ApplicationId == applicationId)
            .OrderBy(assignment => assignment.CreatedAt)
            .ToListAsync(ctx.RequestAborted);

        return Results.Ok(items.Select(assignment => new AssignmentDto(
            assignment.UserId, assignment.AssignedBy, assignment.CreatedAt)));
    }

    private static async Task<IResult> Assign(
        Guid applicationId,
        AssignmentRequest request,
        HttpContext ctx,
        AppDbContext db,
        JobServiceClient jobClient,
        CompanyDirectoryClient directory)
    {
        var (denied, application, scope) = await ResolveApplicationAsync(ctx, applicationId, db, jobClient, write: true);
        if (denied is not null) return denied;
        if (request.UserId == Guid.Empty)
            return BadRequest("UserId is required.");

        var invalid = await RecruiterAccess.EnsureCompanyRecruitersAsync(
            ctx, directory, scope!.Job.CompanyId, scope.UserId, request.UserId);
        if (invalid is not null) return invalid;

        if (await RecruiterAccess.IsAssignedAsync(db, applicationId, request.UserId, ctx.RequestAborted))
            return Conflict("This recruiter is already assigned to the application.");

        var assignment = new ApplicationAssignment(applicationId, request.UserId, scope.UserId);
        db.ApplicationAssignments.Add(assignment);
        await ThreadAccess.SyncAsync(db, scope, ctx.RequestAborted, assigned: (applicationId, request.UserId));
        Record(db, ctx, scope, "assignment.added", assignment.Id,
            applicationId: application!.Id, subjectUserId: request.UserId);
        try
        {
            await db.SaveChangesAsync(ctx.RequestAborted);
        }
        catch (DbUpdateException)
        {
            return Conflict("This recruiter is already assigned to the application.");
        }

        return Results.Created(
            $"/api/applications/{applicationId}/assignments/{assignment.UserId}",
            new AssignmentDto(assignment.UserId, assignment.AssignedBy, assignment.CreatedAt));
    }

    private static async Task<IResult> Unassign(
        Guid applicationId,
        Guid userId,
        HttpContext ctx,
        AppDbContext db,
        JobServiceClient jobClient)
    {
        var (denied, application, scope) = await ResolveApplicationAsync(ctx, applicationId, db, jobClient, write: true);
        if (denied is not null) return denied;

        var assignment = await db.ApplicationAssignments.FirstOrDefaultAsync(
            candidate => candidate.ApplicationId == applicationId && candidate.UserId == userId,
            ctx.RequestAborted);
        if (assignment is null)
            return NotFound("Assignment not found.");

        db.ApplicationAssignments.Remove(assignment);
        await ThreadAccess.SyncAsync(db, scope!, ctx.RequestAborted, unassigned: (applicationId, userId));
        Record(db, ctx, scope!, "assignment.removed", assignment.Id,
            applicationId: application!.Id, subjectUserId: userId);
        await db.SaveChangesAsync(ctx.RequestAborted);

        return Results.NoContent();
    }

    private static bool CanSeeNote(ApplicationNote note, Guid userId) =>
        note.Visibility == NoteVisibility.Team || note.AuthorId == userId;

    private static void RecordNote(
        AppDbContext db,
        HttpContext ctx,
        JobScope scope,
        Application application,
        ApplicationNote note,
        string type)
    {
        if (note.Visibility == NoteVisibility.Team)
            Record(db, ctx, scope, type, note.Id, applicationId: application.Id);
    }

    private static string? ActorName(HttpContext ctx) =>
        ctx.User.FindFirst("full_name")?.Value
        ?? ctx.User.FindFirst(ClaimTypes.Name)?.Value;

    private static (int Page, int Size) Paging(int? page, int? size) =>
        (Math.Clamp(page ?? 0, 0, 1_000_000), Math.Clamp(size ?? 20, 1, 100));

    private static NoteDto ToDto(ApplicationNote note) => new(
        note.Id,
        note.ApplicationId,
        note.AuthorId,
        note.AuthorName,
        note.ParentNoteId,
        note.Body,
        note.Visibility.ToString(),
        note.Mentions.Select(mention => mention.MentionedUserId).ToArray(),
        note.CreatedAt,
        note.UpdatedAt,
        note.EditedAt);

    private static IResult BadRequest(string message) =>
        Results.BadRequest(new { message });

    private static IResult NotFound(string message) =>
        Results.NotFound(new { message });

    private static IResult Conflict(string message) =>
        Results.Conflict(new { message });
}
