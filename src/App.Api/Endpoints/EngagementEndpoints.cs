using System.Net;
using System.Security.Claims;
using App.Api.Services;
using App.Core;
using App.Core.DTOs;
using App.Core.Entities;
using App.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace App.Api.Endpoints;

/// <summary>
/// Recruiter engagement: saved email templates, sending an email to one applicant, and interview
/// scheduling with an iCalendar invite. Templates are private to their author; every application-bound
/// action is authorized against the job's hiring team.
/// </summary>
public static class EngagementEndpoints
{
    private const int SubjectMaxLength = 200;
    private const int DeliveredSubjectMaxLength = 256;
    private const int EmailBodyMaxLength = 8000;
    private const int EmailHtmlMaxLength = 200_000;
    private const int MaxCcRecipients = 10;
    private const int IcsMaxBytes = 256 * 1024;

    public static WebApplication MapEngagementEndpoints(this WebApplication app)
    {
        var templates = app.MapGroup("/api/email-templates").WithTags("Email templates");
        templates.MapGet("/", ListTemplates);
        templates.MapPost("/", CreateTemplate);
        templates.MapPut("/{id:guid}", UpdateTemplate);
        templates.MapDelete("/{id:guid}", DeleteTemplate);

        var interviews = app.MapGroup("/api/interviews").WithTags("Interviews");
        interviews.MapGet("/", ListInterviews);
        interviews.MapPost("/", CreateInterview);
        interviews.MapGet("/{id:guid}/ics", DownloadIcs);
        interviews.MapPost("/{id:guid}/cancel", CancelInterview);
        interviews.MapPut("/{id:guid}", RescheduleInterview);
        interviews.MapGet("/{id:guid}", GetInterview);

        app.MapPost("/api/applications/{id:guid}/email", SendApplicationEmail)
            .WithTags("Application email");

        return app;
    }

    // ── templates ─────────────────────────────────────────────────────────────────────────────────

    private static async Task<IResult> ListTemplates(AppDbContext db, HttpContext ctx)
    {
        var (userId, role) = ApplicationEndpoints.GetIdentity(ctx);
        if (userId is null)
            return Unauthorized();
        if (!IsRecruiter(role))
            return Forbidden("Only recruiters can manage email templates.");

        var items = await db.EmailTemplates
            .AsNoTracking()
            .Where(t => t.RecruiterId == userId.Value)
            .OrderByDescending(t => t.UpdatedAt)
            .Select(t => new EmailTemplateDto(t.Id, t.Name, t.Subject, t.Body, t.CreatedAt, t.UpdatedAt))
            .ToListAsync();

        return Results.Ok(items);
    }

    private static async Task<IResult> CreateTemplate(
        EmailTemplateRequest request,
        AppDbContext db,
        HttpContext ctx)
    {
        var (userId, role) = ApplicationEndpoints.GetIdentity(ctx);
        if (userId is null)
            return Unauthorized();
        if (!IsRecruiter(role))
            return Forbidden("Only recruiters can manage email templates.");

        var errors = ValidateTemplate(request, out var sanitizedBody);
        if (errors.Count > 0)
            return Results.ValidationProblem(errors);

        EmailTemplate template;
        try
        {
            template = new EmailTemplate(userId.Value, request.Name, request.Subject, sanitizedBody);
        }
        catch (ArgumentException ex)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["template"] = [ex.Message] });
        }

        db.EmailTemplates.Add(template);
        await db.SaveChangesAsync();

        return Results.Created(
            $"/api/email-templates/{template.Id}",
            new EmailTemplateDto(template.Id, template.Name, template.Subject, template.Body, template.CreatedAt, template.UpdatedAt));
    }

    private static async Task<IResult> UpdateTemplate(
        Guid id,
        EmailTemplateRequest request,
        AppDbContext db,
        HttpContext ctx)
    {
        var (userId, role) = ApplicationEndpoints.GetIdentity(ctx);
        if (userId is null)
            return Unauthorized();
        if (!IsRecruiter(role))
            return Forbidden("Only recruiters can manage email templates.");

        var errors = ValidateTemplate(request, out var sanitizedBody);
        if (errors.Count > 0)
            return Results.ValidationProblem(errors);

        var template = await db.EmailTemplates.FirstOrDefaultAsync(t => t.Id == id && t.RecruiterId == userId.Value);
        if (template is null)
            return Results.NotFound(new { message = "Email template not found." });

        try
        {
            template.Update(request.Name, request.Subject, sanitizedBody);
        }
        catch (ArgumentException ex)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["template"] = [ex.Message] });
        }

        await db.SaveChangesAsync();
        return Results.Ok(new EmailTemplateDto(
            template.Id, template.Name, template.Subject, template.Body, template.CreatedAt, template.UpdatedAt));
    }

    private static async Task<IResult> DeleteTemplate(Guid id, AppDbContext db, HttpContext ctx)
    {
        var (userId, role) = ApplicationEndpoints.GetIdentity(ctx);
        if (userId is null)
            return Unauthorized();
        if (!IsRecruiter(role))
            return Forbidden("Only recruiters can manage email templates.");

        var template = await db.EmailTemplates.FirstOrDefaultAsync(t => t.Id == id && t.RecruiterId == userId.Value);
        if (template is null)
            return Results.NotFound(new { message = "Email template not found." });

        db.EmailTemplates.Remove(template);
        await db.SaveChangesAsync();
        return Results.NoContent();
    }

    private static Dictionary<string, string[]> ValidateTemplate(EmailTemplateRequest request, out string body)
    {
        var errors = new Dictionary<string, string[]>();
        if (string.IsNullOrWhiteSpace(request.Name))
            errors["name"] = ["Name is required."];
        else if (request.Name.Trim().Length > EmailTemplate.NameMaxLength)
            errors["name"] = [$"Name cannot exceed {EmailTemplate.NameMaxLength} characters."];

        if (string.IsNullOrWhiteSpace(request.Subject))
            errors["subject"] = ["Subject is required."];
        else if (request.Subject.Trim().Length > EmailTemplate.SubjectMaxLength)
            errors["subject"] = [$"Subject cannot exceed {EmailTemplate.SubjectMaxLength} characters."];

        var rawBody = request.Body ?? "";
        body = RichTextHtmlSanitizer.Sanitize(rawBody);
        if (rawBody.Length > EmailHtmlMaxLength)
            errors["body"] = [$"Body cannot exceed {EmailTemplate.BodyMaxLength} characters."];
        else if (!RichTextHtmlSanitizer.HasText(body))
            errors["body"] = ["Body is required."];
        else if (body.Length > EmailTemplate.BodyMaxLength)
            errors["body"] = [$"Body cannot exceed {EmailTemplate.BodyMaxLength} characters."];

        return errors;
    }

    // ── applications: send an email ──────────────────────────────────────────────────────────────

    private static async Task<IResult> SendApplicationEmail(
        Guid id,
        SendApplicationEmailRequest request,
        AppDbContext db,
        HttpContext ctx,
        EmailQuota quota,
        NotifEmailClient? email,
        JobServiceClient? jobClient = null)
    {
        var (userId, role) = ApplicationEndpoints.GetIdentity(ctx);
        if (userId is null)
            return Unauthorized();
        if (!IsRecruiterOrAdmin(role))
            return Forbidden("Only recruiters can email an applicant.");

        var errors = new Dictionary<string, string[]>();
        if (string.IsNullOrWhiteSpace(request.Subject))
            errors["subject"] = ["Subject is required."];
        else if (request.Subject.Trim().Length > SubjectMaxLength)
            errors["subject"] = [$"Subject cannot exceed {SubjectMaxLength} characters."];

        if (string.IsNullOrWhiteSpace(request.Body))
            errors["body"] = ["Body is required."];
        else if (request.Body.Length > EmailBodyMaxLength)
            errors["body"] = [$"Body cannot exceed {EmailBodyMaxLength} characters."];

        if (request.BodyHtml?.Length > EmailHtmlMaxLength)
            errors["bodyHtml"] = [$"Html body cannot exceed {EmailHtmlMaxLength} characters."];

        var cc = new List<string>();
        if (request.Cc is { Count: > MaxCcRecipients })
        {
            errors["cc"] = [$"Cc cannot exceed {MaxCcRecipients} addresses."];
        }
        else if (request.Cc is not null)
        {
            foreach (var raw in request.Cc)
            {
                var trimmed = raw?.Trim() ?? "";
                if (!System.Net.Mail.MailAddress.TryCreate(trimmed, out var parsed)
                    || !parsed.Address.Equals(trimmed, StringComparison.OrdinalIgnoreCase))
                {
                    errors["cc"] = ["Every cc entry must be one valid email address."];
                    break;
                }
                if (!cc.Contains(parsed.Address, StringComparer.OrdinalIgnoreCase))
                    cc.Add(parsed.Address);
            }
        }

        if (errors.Count > 0)
            return Results.ValidationProblem(errors);

        var application = await db.Applications.AsNoTracking().FirstOrDefaultAsync(a => a.Id == id);
        if (application is null)
            return Results.NotFound(new { message = "Application not found." });

        var (denied, job) = await RecruiterAccess.AuthorizeApplicationAsync(
            ctx, role, db, jobClient, application.Id, application.JobId, write: true);
        if (denied is not null)
            return denied;

        var (invalidKey, clientKey) = IdempotencyKeys.FromHeader(ctx, application.Id, userId.Value);
        if (invalidKey is not null)
            return invalidKey;

        if (string.IsNullOrWhiteSpace(application.ApplicantEmail))
            return Results.Conflict(new { message = "The applicant has no email address on record." });

        if (email is null || !email.Enabled)
            return Results.Problem(
                detail: "Email delivery is not configured.",
                statusCode: StatusCodes.Status503ServiceUnavailable);

        var recruiterName = GetDisplayName(ctx);
        var jobs = new Dictionary<string, string>
        {
            ["candidate_name"] = application.ApplicantName ?? "bạn",
            ["job_title"] = job?.Title ?? string.Empty,
            ["recruiter_name"] = recruiterName ?? string.Empty,
        };
        var subject = ReplacePlaceholders(request.Subject.Trim(), jobs);
        var body = ReplacePlaceholders(request.Body.Trim(), jobs);
        var richHtml = string.IsNullOrWhiteSpace(request.BodyHtml)
            ? ""
            : RichTextHtmlSanitizer.Sanitize(ReplacePlaceholders(request.BodyHtml, jobs));
        var html = RichTextHtmlSanitizer.HasText(richHtml) ? richHtml : ToHtml(body);
        cc.RemoveAll(address => address.Equals(application.ApplicantEmail!.Trim(), StringComparison.OrdinalIgnoreCase));
        if (subject.Length > DeliveredSubjectMaxLength)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["subject"] = [$"Subject cannot exceed {DeliveredSubjectMaxLength} characters once filled in."],
            });
        }

        var quotaOwner = job?.CompanyId != null && job.CompanyId != Guid.Empty
            ? $"company:{job.CompanyId:N}"
            : $"user:{userId.Value:N}";
        var slot = quota.TryReserve(quotaOwner, clientKey);
        if (slot is null)
            return Results.Problem(
                detail: "Outbound email limit reached for this hour. Please try again later.",
                statusCode: StatusCodes.Status429TooManyRequests);

        string[] participants;
        try
        {
            participants = await ThreadAccess.ShareAsync(
                ctx, db, job, application.JobId, application.Id,
                IsRecruiter(role) ? (userId.Value, GetEmail(ctx)) : null);
        }
        catch
        {
            slot.Release();
            throw;
        }

        var dispatch = new EmailDispatch(
            application.ApplicantEmail!,
            subject,
            html,
            body,
            IdempotencyKey: $"application-email-{clientKey ?? Guid.NewGuid().ToString("N")}",
            ApplicationId: application.Id,
            CompanyId: job?.CompanyId,
            Participants: participants,
            Cc: cc.Count > 0 ? cc : null);

        // A cancelled or timed-out send throws and keeps the slot: notif-svc may already have the message.
        var result = await email.SendAsync(dispatch, ctx.RequestAborted);
        if (!result.Sent)
        {
            slot.Release();
            return Results.Problem(
                detail: result.Error ?? "The mail service could not send the message.",
                statusCode: StatusCodes.Status502BadGateway);
        }

        slot.Commit();
        return Results.Ok(new EmailSendResult(true, application.ApplicantEmail!, ThreadId: result.ThreadId));
    }

    // ── interviews ───────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Recruiters get every interview they may read in their company (<paramref name="mine"/> narrows it
    /// to the ones they scheduled), candidates their own.
    /// </summary>
    private static async Task<IResult> ListInterviews(
        DateTime? from,
        DateTime? to,
        Guid? jobId,
        bool? mine,
        AppDbContext db,
        HttpContext ctx,
        JobServiceClient? jobClient)
    {
        var (userId, role) = GetInterviewIdentity(ctx);
        if (userId is null)
            return Unauthorized();

        var query = db.Interviews.AsNoTracking();

        if (RecruiterAccess.IsRecruiter(role))
        {
            var (denied, _, companyId) = RecruiterAccess.RequireRecruiter(ctx);
            if (denied is not null)
                return denied;

            query = query.Where(i => i.CompanyId == companyId);
            if (mine == true)
                query = query.Where(i => i.RecruiterId == userId.Value);
        }
        else if (!RecruiterAccess.IsAdmin(role))
        {
            query = query.Where(i => i.ApplicantId == userId.Value);
        }

        if (from.HasValue)
        {
            var start = UtcTime.Normalize(from.Value);
            query = query.Where(i => i.StartsAtUtc >= start);
        }

        if (to.HasValue)
        {
            var end = UtcTime.Normalize(to.Value);
            query = query.Where(i => i.StartsAtUtc < end);
        }

        if (jobId.HasValue && jobId.Value != Guid.Empty)
            query = query.Where(i => i.JobId == jobId.Value);

        if (RecruiterAccess.IsRecruiter(role))
        {
            var jobIds = await query.Select(i => i.JobId).Distinct().ToListAsync();
            var (denied, visible) = await RecruiterAccess.VisibleJobsAsync(ctx, db, jobClient, jobIds);
            if (denied is not null)
                return denied;

            var (readable, company, assigned) = visible!;
            query = query.Where(i => readable.Contains(i.JobId)
                                     || (company.Contains(i.JobId) && assigned.Contains(i.ApplicationId)));
        }

        var rows = await query
            .OrderBy(i => i.StartsAtUtc)
            .Take(500)
            .ToListAsync();

        var isCandidate = !RecruiterAccess.IsRecruiter(role) && !RecruiterAccess.IsAdmin(role);
        return Results.Ok(rows.Select(i => ToViewerDto(i, isCandidate)).ToList());
    }

    private static async Task<IResult> GetInterview(
        Guid id, AppDbContext db, HttpContext ctx, JobServiceClient? jobClient)
    {
        var (userId, role) = GetInterviewIdentity(ctx);
        if (userId is null)
            return Unauthorized();

        var interview = await db.Interviews.AsNoTracking().FirstOrDefaultAsync(i => i.Id == id);
        if (interview is null)
            return Results.NotFound(new { message = "Interview not found." });

        var (denied, _) = await AuthorizeInterviewAsync(ctx, db, jobClient, interview, userId.Value, role, write: false);
        var isCandidate = !RecruiterAccess.IsRecruiter(role) && !RecruiterAccess.IsAdmin(role);
        return denied ?? Results.Ok(ToViewerDto(interview, isCandidate));
    }

    private static InterviewDto ToViewerDto(Interview interview, bool isCandidate)
    {
        var dto = interview.ToDto();
        return isCandidate
            ? dto with
            {
                RecruiterId = Guid.Empty,
                RecruiterEmail = string.Empty,
                InviteSentAt = null,
                InviteFailed = false,
            }
            : dto;
    }

    private static async Task<IResult> CreateInterview(
        CreateInterviewRequest request,
        AppDbContext db,
        HttpContext ctx,
        JobServiceClient? jobClient,
        NotifEmailClient? email)
    {
        var (userId, role) = GetInterviewIdentity(ctx);
        if (userId is null)
            return Unauthorized();
        if (!IsRecruiterOrAdmin(role))
            return Forbidden("Only recruiters can schedule interviews.");

        var errors = ValidateSchedule(request.StartsAtUtc, request.DurationMinutes, request.Mode);
        // Refused, not cut: a meeting link missing its end sends the candidate nowhere.
        if (request.Location?.Trim().Length > Interview.LocationMaxLength)
            errors["location"] = [$"Location cannot exceed {Interview.LocationMaxLength} characters."];
        if (request.Notes?.Trim().Length > Interview.NotesMaxLength)
            errors["notes"] = [$"Notes cannot exceed {Interview.NotesMaxLength} characters."];
        if (errors.Count > 0)
            return Results.ValidationProblem(errors);

        var application = await db.Applications.FirstOrDefaultAsync(a => a.Id == request.ApplicationId);
        if (application is null)
            return Results.NotFound(new { message = "Application not found." });

        var (denied, job) = await RecruiterAccess.AuthorizeApplicationAsync(
            ctx, role, db, jobClient, application.Id, application.JobId, write: true);
        if (denied is not null)
            return denied;

        var (invalidKey, clientKey) = IdempotencyKeys.FromHeader(ctx, userId.Value);
        if (invalidKey is not null)
            return invalidKey;

        if (clientKey is not null)
        {
            var previous = await db.Interviews.FirstOrDefaultAsync(i => i.IdempotencyKey == clientKey);
            if (previous is not null)
                return await ReplayCreateAsync(ctx, role, db, job, email, previous, request);
        }

        // Only an application still in the recruiter's hands can be invited: never a rejected,
        // hired or cancelled candidate.
        if (application.Status is not (ApplicationStatus.Pending or ApplicationStatus.Reviewed or ApplicationStatus.Shortlisted))
        {
            return Results.Conflict(new
            {
                errorCode = "APPLICATION_NOT_INTERVIEWABLE",
                message = $"An application in '{application.Status}' status cannot be invited to an interview.",
            });
        }

        // Several rounds may be booked ahead, but never two at the same time: a second click must
        // not send a second invite.
        if (await OverlapsAnotherAsync(db, application.Id, request.StartsAtUtc, request.DurationMinutes))
            return OverlapConflict();

        if (string.IsNullOrWhiteSpace(application.ApplicantEmail))
        {
            return Results.Conflict(new
            {
                message = "The applicant has no email address on record, so an invite cannot be sent.",
            });
        }

        var recruiterEmail = GetEmail(ctx);
        if (string.IsNullOrWhiteSpace(recruiterEmail))
            return Results.Conflict(new { message = "Your account has no email address on record." });

        Interview interview;
        try
        {
            interview = new Interview(
                application.Id,
                application.JobId,
                job?.Title ?? string.Empty,
                job?.CompanyId ?? Guid.Empty,
                application.ApplicantId,
                application.ApplicantName,
                application.ApplicantEmail!,
                userId.Value,
                GetDisplayName(ctx),
                recruiterEmail!,
                request.StartsAtUtc,
                request.DurationMinutes,
                ParseMode(request.Mode),
                request.Location,
                request.Notes,
                clientKey);
        }
        catch (ArgumentException ex)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["interview"] = [ex.Message] });
        }

        db.Interviews.Add(interview);
        try
        {
            await db.SaveChangesAsync();
        }
        catch (DbUpdateException) when (clientKey is not null)
        {
            // A concurrent retry with the same key saved first.
            db.ChangeTracker.Clear();
            var previous = await db.Interviews.FirstOrDefaultAsync(i => i.IdempotencyKey == clientKey);
            if (previous is null)
                throw;
            return await ReplayCreateAsync(ctx, role, db, job, email, previous, request);
        }

        return await CreatedInterviewAsync(ctx, role, db, job, email, interview, request.SendInvite);
    }

    private static async Task<IResult> ReplayCreateAsync(
        HttpContext ctx,
        string role,
        AppDbContext db,
        JobDetails? job,
        NotifEmailClient? email,
        Interview previous,
        CreateInterviewRequest request)
    {
        if (previous.ApplicationId != request.ApplicationId)
        {
            return Results.Conflict(new
            {
                message = $"This {IdempotencyKeys.HeaderName} was already used for another interview.",
            });
        }

        var send = request.SendInvite && previous.Status == InterviewStatus.Scheduled;
        return await CreatedInterviewAsync(ctx, role, db, job, email, previous, send);
    }

    private static async Task<IResult> CreatedInterviewAsync(
        HttpContext ctx,
        string role,
        AppDbContext db,
        JobDetails? job,
        NotifEmailClient? email,
        Interview interview,
        bool sendInvite)
    {
        var result = sendInvite
            ? await SendInterviewMailAsync(ctx, role, db, job, email, interview, invite: true)
            : null;
        await RecordInviteAsync(db, interview, result);

        return Results.Created(
            $"/api/interviews/{interview.Id}",
            new InterviewCreatedDto(interview.ToDto(), result?.Sent ?? false, result?.Error, result?.ThreadId));
    }

    private static async Task<IResult> RescheduleInterview(
        Guid id,
        RescheduleInterviewRequest request,
        AppDbContext db,
        HttpContext ctx,
        NotifEmailClient? email,
        JobServiceClient? jobClient)
    {
        var (userId, role) = GetInterviewIdentity(ctx);
        if (userId is null)
            return Unauthorized();

        var interview = await db.Interviews.FirstOrDefaultAsync(i => i.Id == id);
        if (interview is null)
            return Results.NotFound(new { message = "Interview not found." });
        var (denied, job) = await AuthorizeInterviewAsync(ctx, db, jobClient, interview, userId.Value, role, write: true);
        if (denied is not null)
            return denied;

        var errors = ValidateSchedule(request.StartsAtUtc, request.DurationMinutes, interview.Mode.ToString());
        if (errors.Count > 0)
            return Results.ValidationProblem(errors);

        var sequence = interview.Sequence;
        try
        {
            interview.Reschedule(request.StartsAtUtc, request.DurationMinutes);
        }
        catch (InvalidOperationException ex)
        {
            return Results.Conflict(new { message = ex.Message });
        }

        // Saving the same time again only re-sends the invite, so it is never an overlap.
        if (interview.Sequence != sequence
            && await OverlapsAnotherAsync(
                db, interview.ApplicationId, request.StartsAtUtc, request.DurationMinutes, interview.Id))
        {
            return OverlapConflict();
        }

        await db.SaveChangesAsync();

        var result = request.SendUpdate
            ? await SendInterviewMailAsync(ctx, role, db, job, email, interview, invite: true)
            : null;
        await RecordInviteAsync(db, interview, result);

        return Results.Ok(new InterviewCreatedDto(
            interview.ToDto(), result?.Sent ?? false, result?.Error, result?.ThreadId));
    }

    private static async Task<IResult> CancelInterview(
        Guid id,
        CancelInterviewRequest? request,
        AppDbContext db,
        HttpContext ctx,
        NotifEmailClient? email,
        JobServiceClient? jobClient)
    {
        var (userId, role) = GetInterviewIdentity(ctx);
        if (userId is null)
            return Unauthorized();

        var interview = await db.Interviews.FirstOrDefaultAsync(i => i.Id == id);
        if (interview is null)
            return Results.NotFound(new { message = "Interview not found." });
        var (denied, job) = await AuthorizeInterviewAsync(ctx, db, jobClient, interview, userId.Value, role, write: true);
        if (denied is not null)
            return denied;

        try
        {
            interview.Cancel();
        }
        catch (InvalidOperationException ex)
        {
            return Results.Conflict(new { message = ex.Message });
        }

        await db.SaveChangesAsync();

        var result = request?.SendUpdate ?? true
            ? await SendInterviewMailAsync(ctx, role, db, job, email, interview, invite: false)
            : null;

        return Results.Ok(new InterviewCreatedDto(
            interview.ToDto(), result?.Sent ?? false, result?.Error, result?.ThreadId));
    }

    /// <summary>GET /api/interviews/{id}/ics — participants download the event file directly.</summary>
    private static async Task<IResult> DownloadIcs(
        Guid id, AppDbContext db, HttpContext ctx, JobServiceClient? jobClient)
    {
        var (userId, role) = GetInterviewIdentity(ctx);
        if (userId is null)
            return Unauthorized();

        var interview = await db.Interviews.AsNoTracking().FirstOrDefaultAsync(i => i.Id == id);
        if (interview is null)
            return Results.NotFound(new { message = "Interview not found." });

        var (denied, _) = await AuthorizeInterviewAsync(ctx, db, jobClient, interview, userId.Value, role, write: false);
        if (denied is not null)
            return denied;

        var content = interview.Status == InterviewStatus.Cancelled
            ? IcsBuilder.BuildCancellation(interview)
            : IcsBuilder.BuildInvite(interview);

        var safeTitle = new string(interview.JobTitle
            .Where(c => char.IsLetterOrDigit(c) || c is '-' or '_')
            .Take(60)
            .ToArray());
        var fileName = $"interview-{(safeTitle.Length > 0 ? safeTitle : interview.Id.ToString())}.ics";

        return Results.File(
            System.Text.Encoding.UTF8.GetBytes(content),
            contentType: "text/calendar; charset=utf-8",
            fileDownloadName: fileName);
    }

    // ── helpers ──────────────────────────────────────────────────────────────────────────────────

    // A check, not a constraint: two parallel requests can still both pass.
    private static Task<bool> OverlapsAnotherAsync(
        AppDbContext db, Guid applicationId, DateTime startsAtUtc, int durationMinutes, Guid? except = null)
    {
        var start = UtcTime.Normalize(startsAtUtc);
        var end = start.AddMinutes(durationMinutes);
        return db.Interviews.AnyAsync(i => i.ApplicationId == applicationId
            && i.Id != except
            && i.Status == InterviewStatus.Scheduled
            && i.StartsAtUtc < end
            && i.StartsAtUtc.AddMinutes(i.DurationMinutes) > start);
    }

    private static IResult OverlapConflict() =>
        Results.Conflict(new
        {
            errorCode = "INTERVIEW_ALREADY_SCHEDULED",
            message = "This application already has an interview at that time. Reschedule or cancel it instead.",
        });

    /// <summary>Keeps the outcome of the invite or update just attempted, so the recruiter sees a failure later.</summary>
    private static async Task RecordInviteAsync(AppDbContext db, Interview interview, EmailDispatchResult? result)
    {
        if (result is null)
            return;

        interview.RecordInvite(result.Sent, DateTime.UtcNow);
        await db.SaveChangesAsync();
    }

    internal static async Task<EmailDispatchResult> SendInterviewMailAsync(
        HttpContext ctx,
        string role,
        AppDbContext db,
        JobDetails? job,
        NotifEmailClient? email,
        Interview interview,
        bool invite)
    {
        if (email is null || !email.Enabled)
            return EmailDispatchResult.Failed("Email delivery is not configured.");

        var when = InterviewTimeFormatter.ForEmail(interview.StartsAtUtc);
        // A later version of the same event (new time) is announced as a change, not as a first invite.
        var changed = invite && interview.Sequence > 0;
        var subject = !invite
            ? $"Huỷ lịch phỏng vấn: {interview.JobTitle}"
            : changed
                ? $"Thay đổi lịch phỏng vấn: {interview.JobTitle}"
                : $"Thư mời phỏng vấn: {interview.JobTitle}";
        if (subject.Length > DeliveredSubjectMaxLength)
            subject = subject[..DeliveredSubjectMaxLength];
        var greeting = string.IsNullOrWhiteSpace(interview.ApplicantName)
            ? "Xin chào,"
            : $"Xin chào {interview.ApplicantName},";

        var lines = new List<string>
        {
            greeting,
            !invite
                ? "Buổi phỏng vấn dưới đây đã được huỷ. Vui lòng liên hệ nhà tuyển dụng nếu bạn cần sắp xếp lại."
                : changed
                    ? "Lịch phỏng vấn cho vị trí dưới đây đã được đổi. Thời gian mới như sau."
                    : "Chúng tôi trân trọng mời bạn tham dự buổi phỏng vấn cho vị trí dưới đây.",
            $"Vị trí: {interview.JobTitle}",
            $"Thời gian: {when} (dự kiến {interview.DurationMinutes} phút)",
            $"Hình thức: {ModeLabel(interview.Mode)}",
        };
        if (!string.IsNullOrWhiteSpace(interview.Location))
            lines.Add($"Địa điểm / liên kết: {interview.Location}");
        if (!string.IsNullOrWhiteSpace(interview.Notes))
            lines.Add($"Ghi chú: {interview.Notes}");
        lines.Add("Tệp đính kèm .ics có thể thêm trực tiếp vào lịch của bạn.");
        lines.Add(string.IsNullOrWhiteSpace(interview.RecruiterName)
            ? interview.RecruiterEmail
            : $"{interview.RecruiterName} ({interview.RecruiterEmail})");

        var text = string.Join("\n", lines);
        var ics = invite
            ? IcsBuilder.BuildInvite(interview)
            : IcsBuilder.BuildCancellation(interview);

        if (System.Text.Encoding.UTF8.GetByteCount(ics) > IcsMaxBytes)
            return EmailDispatchResult.Failed("The calendar attachment is too large.");

        var (userId, _) = ApplicationEndpoints.GetIdentity(ctx);
        var participants = await ThreadAccess.ShareAsync(
            ctx, db, job, interview.JobId, interview.ApplicationId,
            IsRecruiter(role) && userId is { } senderId ? (senderId, GetEmail(ctx)) : null,
            interview.RecruiterId);

        var dispatch = new EmailDispatch(
            interview.ApplicantEmail,
            subject,
            ToHtml(text),
            text,
            $"invite-{interview.Id}.ics",
            ics,
            IdempotencyKey: $"interview-{(invite ? "invite" : "cancel")}-{interview.Id}-{interview.Sequence}",
            ApplicationId: interview.ApplicationId,
            CompanyId: interview.CompanyId == Guid.Empty ? null : interview.CompanyId,
            Participants: participants);

        return await email.SendAsync(dispatch, ctx.RequestAborted);
    }

    /// <summary>The candidate may read; changes and colleagues' reads follow the job's hiring team.</summary>
    private static async Task<(IResult? Denied, JobDetails? Job)> AuthorizeInterviewAsync(
        HttpContext ctx,
        AppDbContext db,
        JobServiceClient? jobClient,
        Interview interview,
        Guid userId,
        string role,
        bool write)
    {
        if (!write && interview.ApplicantId == userId)
            return (null, null);
        if (!IsRecruiterOrAdmin(role))
        {
            return (Forbidden(write
                ? "Only recruiters can change an interview."
                : "You are not a participant in this interview."), null);
        }

        return await RecruiterAccess.AuthorizeApplicationAsync(
            ctx, role, db, jobClient, interview.ApplicationId, interview.JobId, write, "Interview not found.");
    }

    private static (Guid? UserId, string Role) GetInterviewIdentity(HttpContext ctx) =>
        ApplicationEndpoints.GetIdentity(ctx);

    private static string? GetEmail(HttpContext ctx) =>
        ctx.User.FindFirst(ClaimTypes.Email)?.Value ?? ctx.User.FindFirst("email")?.Value;

    private static string? GetDisplayName(HttpContext ctx) =>
        ctx.User.FindFirst("full_name")?.Value
        ?? ctx.User.FindFirst(ClaimTypes.Name)?.Value
        ?? ctx.User.FindFirst("name")?.Value;

    private static bool IsRecruiter(string role) => role.Equals("Recruiter", StringComparison.OrdinalIgnoreCase);

    private static bool IsRecruiterOrAdmin(string role) =>
        IsRecruiter(role) || role.Equals("Admin", StringComparison.OrdinalIgnoreCase);

    private static InterviewMode ParseMode(string mode) =>
        Enum.TryParse<InterviewMode>(mode, ignoreCase: true, out var parsed) ? parsed : InterviewMode.Online;

    private static string ModeLabel(InterviewMode mode) => mode switch
    {
        InterviewMode.Online => "Trực tuyến",
        InterviewMode.Onsite => "Tại văn phòng",
        _ => "Điện thoại",
    };

    private static Dictionary<string, string[]> ValidateSchedule(DateTime startsAtUtc, int durationMinutes, string mode)
    {
        var errors = new Dictionary<string, string[]>();
        var start = UtcTime.Normalize(startsAtUtc);

        if (start <= DateTime.UtcNow.AddMinutes(-5))
            errors["startsAtUtc"] = ["The interview must be scheduled in the future."];
        if (start > DateTime.UtcNow.AddYears(2))
            errors["startsAtUtc"] = ["The interview is too far in the future."];

        if (durationMinutes is < Interview.MinDurationMinutes or > Interview.MaxDurationMinutes)
        {
            errors["durationMinutes"] =
                [$"Duration must be between {Interview.MinDurationMinutes} and {Interview.MaxDurationMinutes} minutes."];
        }

        if (!Enum.TryParse<InterviewMode>(mode, ignoreCase: true, out _))
            errors["mode"] = ["Mode must be online, onsite or phone."];

        return errors;
    }

    internal static string ReplacePlaceholders(string value, IReadOnlyDictionary<string, string> values)
    {
        foreach (var (key, replacement) in values)
            value = value.Replace("{{" + key + "}}", replacement, StringComparison.OrdinalIgnoreCase);

        return value;
    }

    /// <summary>Turns a plain-text body into a small HTML document; every line is encoded, never trusted.</summary>
    internal static string ToHtml(string text)
    {
        var paragraphs = text
            .Replace("\r\n", "\n")
            .Replace("\r", "\n")
            .Split("\n\n", StringSplitOptions.RemoveEmptyEntries)
            .Select(block => $"<p style=\"margin:0 0 12px\">{WebUtility.HtmlEncode(block).Replace("\n", "<br />")}</p>");

        return "<div style=\"font-family:Arial,Helvetica,sans-serif;font-size:15px;line-height:1.55;color:#1b2430\">"
               + string.Concat(paragraphs)
               + "</div>";
    }

    private static IResult Unauthorized() => Results.Json(new { message = "Unauthorized." }, statusCode: 401);

    private static IResult Forbidden(string message) => Results.Json(new { message }, statusCode: 403);
}
