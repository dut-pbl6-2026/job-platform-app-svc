using App.Api.Services;
using App.Core.DTOs;
using App.Core.Entities;
using App.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace App.Api.Endpoints;

/// <summary>Scorecards (SRS INTV-04): read by the recruiters admitted to the application, never by the candidate.</summary>
public static class InterviewFeedbackEndpoints
{
    public static WebApplication MapInterviewFeedbackEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/interviews/{id:guid}/feedback").WithTags("Interview feedback");
        group.MapGet("", ListFeedback);
        group.MapPut("", SaveFeedback);
        return app;
    }

    private static async Task<IResult> ListFeedback(
        Guid id, AppDbContext db, HttpContext ctx, JobServiceClient? jobClient)
    {
        var (denied, _, _) = await AuthorizeAsync(id, db, ctx, jobClient, write: false);
        if (denied is not null)
            return denied;

        var items = await db.InterviewFeedback
            .AsNoTracking()
            .Where(feedback => feedback.InterviewId == id)
            .OrderBy(feedback => feedback.CreatedAt)
            .ToListAsync(ctx.RequestAborted);

        return Results.Ok(items.Select(ToDto));
    }

    /// <summary>Creates or replaces the caller's own scorecard.</summary>
    private static async Task<IResult> SaveFeedback(
        Guid id,
        InterviewFeedbackRequest request,
        AppDbContext db,
        HttpContext ctx,
        JobServiceClient? jobClient)
    {
        var (denied, userId, interview) = await AuthorizeAsync(id, db, ctx, jobClient, write: true);
        if (denied is not null)
            return denied;
        if (interview!.Status == InterviewStatus.Cancelled)
            return Results.Conflict(new { message = "A cancelled interview takes no feedback." });

        if (!EnumNames.TryParse(request.Recommendation, out HiringRecommendation recommendation))
        {
            return Results.BadRequest(new { message = "Recommendation must be 'StrongNo', 'No', 'Yes' or 'StrongYes'." });
        }

        var feedback = await db.InterviewFeedback.FirstOrDefaultAsync(
            candidate => candidate.InterviewId == id && candidate.AuthorId == userId, ctx.RequestAborted);
        var created = feedback is null;
        try
        {
            if (feedback is null)
            {
                feedback = new InterviewFeedback(
                    id,
                    userId,
                    ctx.User.FindFirst("full_name")?.Value,
                    request.Competencies ?? [],
                    request.Notes,
                    recommendation);
                db.InterviewFeedback.Add(feedback);
            }
            else
            {
                feedback.Revise(request.Competencies ?? [], request.Notes, recommendation);
            }
        }
        catch (ArgumentException ex)
        {
            return Results.BadRequest(new { message = ex.Message });
        }

        try
        {
            await db.SaveChangesAsync(ctx.RequestAborted);
        }
        catch (DbUpdateException)
        {
            return Results.Conflict(new { message = "Your feedback was saved concurrently. Reload and try again." });
        }

        return created
            ? Results.Created($"/api/interviews/{id}/feedback", ToDto(feedback))
            : Results.Ok(ToDto(feedback));
    }

    private static async Task<(IResult? Denied, Guid UserId, Interview? Interview)> AuthorizeAsync(
        Guid id, AppDbContext db, HttpContext ctx, JobServiceClient? jobClient, bool write)
    {
        var (denied, userId, _) = RecruiterAccess.RequireRecruiter(ctx);
        if (denied is not null)
            return (denied, userId, null);

        var interview = await db.Interviews.AsNoTracking()
            .FirstOrDefaultAsync(candidate => candidate.Id == id, ctx.RequestAborted);
        if (interview is null)
            return (Results.NotFound(new { message = "Interview not found." }), userId, null);
        // A candidate who also holds a recruiter account still never reads their own scorecard.
        if (interview.ApplicantId == userId)
            return (RecruiterAccess.Forbidden(), userId, null);

        var (refused, _) = await RecruiterAccess.ResolveApplicationAsync(
            ctx, db, jobClient, interview.ApplicationId, interview.JobId, write, "Interview not found.");
        return (refused, userId, interview);
    }

    private static InterviewFeedbackDto ToDto(InterviewFeedback feedback) => new(
        feedback.Id,
        feedback.InterviewId,
        feedback.AuthorId,
        feedback.AuthorName,
        feedback.Competencies,
        feedback.Notes,
        feedback.Recommendation.ToString(),
        feedback.CreatedAt,
        feedback.UpdatedAt);
}
