using System.Net;
using System.Net.Mail;
using System.Security.Claims;
using App.Api.Services;
using App.Core.DTOs;
using App.Infrastructure.Data;

namespace App.Api.Endpoints;

/// <summary>
/// Invites a candidate who has not applied yet to apply for a job of the caller's company. The
/// message is composed by the recruiter and delivered through notif-svc without creating an
/// application or a thread (there is none yet); the candidate answers by applying.
/// </summary>
public static class CandidateInviteEndpoints
{
    private const int SubjectMaxLength = 200;
    private const int DeliveredSubjectMaxLength = 256;
    private const int NameMaxLength = 200;
    private const int MessageMaxLength = 8000;
    private const int MessageHtmlMaxLength = 200_000;

    public static WebApplication MapCandidateInviteEndpoints(this WebApplication app)
    {
        app.MapPost("/api/jobs/{jobId:guid}/candidate-invites", Invite)
            .WithTags("Candidate invites");
        return app;
    }

    private static async Task<IResult> Invite(
        Guid jobId,
        CandidateInviteRequest request,
        HttpContext ctx,
        AppDbContext db,
        EmailQuota quota,
        NotifEmailClient? email,
        JobServiceClient? jobClient,
        IConfiguration config)
    {
        var (denied, scope) = await RecruiterAccess.ResolveJobAsync(ctx, db, jobClient, jobId);
        if (denied is not null)
            return denied;

        var errors = new Dictionary<string, string[]>();
        var to = request.Email?.Trim() ?? "";
        if (!MailAddress.TryCreate(to, out var parsed) || !parsed.Address.Equals(to, StringComparison.OrdinalIgnoreCase))
            errors["email"] = ["Email must be one valid address."];
        if (request.Name?.Trim().Length > NameMaxLength)
            errors["name"] = [$"Name cannot exceed {NameMaxLength} characters."];
        if (string.IsNullOrWhiteSpace(request.Subject))
            errors["subject"] = ["Subject is required."];
        else if (request.Subject.Trim().Length > SubjectMaxLength)
            errors["subject"] = [$"Subject cannot exceed {SubjectMaxLength} characters."];
        if (string.IsNullOrWhiteSpace(request.Message))
            errors["message"] = ["Message is required."];
        else if (request.Message.Length > MessageMaxLength)
            errors["message"] = [$"Message cannot exceed {MessageMaxLength} characters."];
        if (request.MessageHtml?.Length > MessageHtmlMaxLength)
            errors["messageHtml"] = [$"Html message cannot exceed {MessageHtmlMaxLength} characters."];
        if (errors.Count > 0)
            return Results.ValidationProblem(errors);

        var (invalidKey, clientKey) = IdempotencyKeys.FromHeader(ctx, jobId, scope!.UserId);
        if (invalidKey is not null)
            return invalidKey;

        if (email is null || !email.Enabled)
            return Results.Problem(
                detail: "Email delivery is not configured.",
                statusCode: StatusCodes.Status503ServiceUnavailable);

        var job = scope.Job;
        var webUrl = (config["WEB_URL"] ?? "").Trim().TrimEnd('/');
        var jobUrl = string.IsNullOrEmpty(webUrl) ? $"/jobs/{jobId}" : $"{webUrl}/jobs/{jobId}";
        var recruiterName = ctx.User.FindFirst("full_name")?.Value
                            ?? ctx.User.FindFirst(ClaimTypes.Name)?.Value
                            ?? string.Empty;
        var values = new Dictionary<string, string>
        {
            ["candidate_name"] = string.IsNullOrWhiteSpace(request.Name) ? "bạn" : request.Name.Trim(),
            ["job_title"] = job.Title,
            ["company_name"] = job.CompanyName ?? string.Empty,
            ["recruiter_name"] = recruiterName,
        };

        var subject = EngagementEndpoints.ReplacePlaceholders(request.Subject.Trim(), values);
        if (subject.Length > DeliveredSubjectMaxLength)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["subject"] = [$"Subject cannot exceed {DeliveredSubjectMaxLength} characters once filled in."],
            });
        }

        var message = EngagementEndpoints.ReplacePlaceholders(request.Message.Trim(), values);
        var rich = string.IsNullOrWhiteSpace(request.MessageHtml)
            ? ""
            : RichTextHtmlSanitizer.Sanitize(EngagementEndpoints.ReplacePlaceholders(request.MessageHtml, values));
        var messageHtml = RichTextHtmlSanitizer.HasText(rich) ? rich : EngagementEndpoints.ToHtml(message);
        var link = WebUtility.HtmlEncode(jobUrl);
        var html = $"<div>{messageHtml}<p><a href=\"{link}\">{link}</a></p></div>";
        var text = $"{message}\n\n{jobUrl}";

        var slot = quota.TryReserve($"company:{job.CompanyId:N}", clientKey);
        if (slot is null)
        {
            return Results.Problem(
                detail: "Outbound email limit reached for this hour. Please try again later.",
                statusCode: StatusCodes.Status429TooManyRequests);
        }

        var dispatch = new EmailDispatch(
            to,
            subject,
            html,
            text,
            IdempotencyKey: $"candidate-invite-{clientKey ?? Guid.NewGuid().ToString("N")}",
            CompanyId: job.CompanyId);
        var result = await email.SendAsync(dispatch, ctx.RequestAborted);
        if (!result.Sent)
        {
            slot.Release();
            return Results.Problem(
                detail: result.Error ?? "The mail service could not send the message.",
                statusCode: StatusCodes.Status502BadGateway);
        }

        slot.Commit();
        return Results.Ok(new CandidateInviteResult(true, to));
    }
}
