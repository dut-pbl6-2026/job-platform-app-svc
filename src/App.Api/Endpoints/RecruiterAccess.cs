using System.Collections.Concurrent;
using App.Api.Services;
using App.Core.Collaboration;
using App.Core.Entities;
using App.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace App.Api.Endpoints;

internal sealed record TeamMembership(Guid TeamId, Guid UserId, HiringTeamRole Role);

internal sealed record VisibleJobs(List<Guid> Readable, List<Guid> Company, List<Guid> Assigned);

/// <summary>A job of the caller's company together with who is on its hiring teams.</summary>
internal sealed record JobScope(
    Guid JobId,
    Guid UserId,
    JobDetails Job,
    bool HasTeam,
    IReadOnlyList<TeamMembership> Members)
{
    public JobAccess Access => AccessFor(UserId);

    public JobAccess AccessFor(Guid userId)
    {
        var roles = Members.Where(member => member.UserId == userId).Select(member => member.Role).ToArray();
        return new JobAccess(
            HasTeam,
            // Owner < Reviewer < Observer in the enum, so the minimum is the strongest role.
            roles.Length == 0 ? null : roles.Min(),
            IsCompanyOwner: Job.CompanyOwnerId == userId,
            IsPoster: Job.RecruiterId == userId);
    }
}

/// <summary>
/// Recruiter authorization (SRS COLLAB-06). A job of another company is reported as not found; a
/// colleague who is outside the job's hiring team is forbidden.
/// </summary>
internal static class RecruiterAccess
{
    public static bool IsRecruiter(string role) => role.Equals("Recruiter", StringComparison.OrdinalIgnoreCase);

    public static bool IsAdmin(string role) => role.Equals("Admin", StringComparison.OrdinalIgnoreCase);

    /// <summary>For endpoints only recruiters have: no administrator access.</summary>
    public static (IResult? Denied, Guid UserId, Guid CompanyId) RequireRecruiter(HttpContext ctx)
    {
        var (userId, role) = ApplicationEndpoints.GetIdentity(ctx);
        if (userId is null)
            return (Error(401, "Unauthorized. Missing or invalid user identity."), Guid.Empty, Guid.Empty);
        if (!IsRecruiter(role))
            return (Forbidden(), userId.Value, Guid.Empty);

        return Guid.TryParse(ctx.User.FindFirst("company_id")?.Value, out var companyId) && companyId != Guid.Empty
            ? (null, userId.Value, companyId)
            : (Forbidden("Your account is not linked to a company."), userId.Value, Guid.Empty);
    }

    public static async Task<(IResult? Denied, JobScope? Scope)> ResolveJobAsync(
        HttpContext ctx,
        AppDbContext db,
        JobServiceClient? jobClient,
        Guid jobId,
        string notFoundMessage = "Job not found.")
    {
        var (denied, userId, companyId) = RequireRecruiter(ctx);
        if (denied is not null)
            return (denied, null);
        if (jobClient is null)
            return (JobUnavailable(), null);

        var (status, job) = await jobClient.GetJobAsync(jobId, ctx.RequestAborted);
        if (status == JobLookupStatus.Unavailable)
            return (JobUnavailable(), null);
        if (status == JobLookupStatus.NotFound || job!.CompanyId != companyId)
            return (Error(404, notFoundMessage), null);

        var teams = await db.HiringTeams
            .AsNoTracking()
            .Where(team => team.JobId == jobId)
            .Include(team => team.Members)
            .ToListAsync(ctx.RequestAborted);
        var members = teams
            .SelectMany(team => team.Members.Select(member => new TeamMembership(team.Id, member.UserId, member.Role)))
            .ToArray();

        return (null, new JobScope(jobId, userId, job, teams.Count > 0, members));
    }

    /// <summary>Access to one application: assignees are admitted to it even outside the hiring team.</summary>
    public static async Task<(IResult? Denied, JobScope? Scope)> ResolveApplicationAsync(
        HttpContext ctx,
        AppDbContext db,
        JobServiceClient? jobClient,
        Guid applicationId,
        Guid jobId,
        bool write,
        string notFoundMessage = "Application not found.")
    {
        var (denied, scope) = await ResolveJobAsync(ctx, db, jobClient, jobId, notFoundMessage);
        if (denied is not null)
            return (denied, null);

        var assigned = await IsAssignedAsync(db, applicationId, scope!.UserId, ctx.RequestAborted);
        var allowed = write ? scope.Access.CanWork(assigned) : scope.Access.CanRead(assigned);
        return allowed ? (null, scope) : (NotOnTeam(), null);
    }

    /// <summary>
    /// For endpoints that predate collaboration and also serve administrators: an administrator is not
    /// restricted, everyone else must be a recruiter admitted to the application.
    /// </summary>
    public static async Task<(IResult? Denied, JobDetails? Job)> AuthorizeApplicationAsync(
        HttpContext ctx,
        string role,
        AppDbContext db,
        JobServiceClient? jobClient,
        Guid applicationId,
        Guid jobId,
        bool write,
        string notFoundMessage = "Application not found.")
    {
        if (IsAdmin(role))
        {
            // Best-effort job read: an admin action is not blocked by job-svc.
            if (jobClient is null)
                return (null, null);

            var (status, job) = await jobClient.GetJobAsync(jobId, ctx.RequestAborted);
            return (null, status == JobLookupStatus.Found ? job : null);
        }

        var (denied, scope) = await ResolveApplicationAsync(
            ctx, db, jobClient, applicationId, jobId, write, notFoundMessage);
        return (denied, scope?.Job);
    }

    /// <summary>
    /// Of the given jobs: those of the caller's company, those whose every application the caller may
    /// read, and the applications assigned to the caller. Unknown and foreign jobs are dropped.
    /// </summary>
    public static async Task<(IResult? Denied, VisibleJobs? Visible)> VisibleJobsAsync(
        HttpContext ctx, AppDbContext db, JobServiceClient? jobClient, IReadOnlyCollection<Guid> jobIds)
    {
        var (denied, userId, companyId) = RequireRecruiter(ctx);
        if (denied is not null)
            return (denied, null);
        if (jobClient is null)
            return (JobUnavailable(), null);

        var lookups = new ConcurrentDictionary<Guid, (JobLookupStatus Status, JobDetails? Job)>();
        await Parallel.ForEachAsync(
            jobIds,
            new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = ctx.RequestAborted },
            async (jobId, ct) => lookups[jobId] = await jobClient.GetJobAsync(jobId, ct));
        if (lookups.Values.Any(lookup => lookup.Status == JobLookupStatus.Unavailable))
            return (JobUnavailable(), null);

        var company = lookups
            .Where(lookup => lookup.Value.Job?.CompanyId == companyId)
            .ToDictionary(lookup => lookup.Key, lookup => lookup.Value.Job!);
        var companyJobIds = company.Keys.ToList();

        var teams = await db.HiringTeams
            .AsNoTracking()
            .Where(team => companyJobIds.Contains(team.JobId))
            .Include(team => team.Members)
            .ToListAsync(ctx.RequestAborted);

        var readable = company
            .Where(entry =>
            {
                var jobTeams = teams.Where(team => team.JobId == entry.Key).ToArray();
                var members = jobTeams
                    .SelectMany(team => team.Members.Select(m => new TeamMembership(team.Id, m.UserId, m.Role)))
                    .ToArray();
                return new JobScope(entry.Key, userId, entry.Value, jobTeams.Length > 0, members).Access.CanReadAll;
            })
            .Select(entry => entry.Key)
            .ToList();

        var assigned = await db.ApplicationAssignments
            .Where(assignment => assignment.UserId == userId)
            .Select(assignment => assignment.ApplicationId)
            .ToListAsync(ctx.RequestAborted);

        return (null, new VisibleJobs(readable, companyJobIds, assigned));
    }

    public static Task<bool> IsAssignedAsync(
        AppDbContext db, Guid applicationId, Guid userId, CancellationToken ct) =>
        db.ApplicationAssignments.AnyAsync(
            assignment => assignment.ApplicationId == applicationId && assignment.UserId == userId, ct);

    /// <summary>The caller's assigned applications of one job.</summary>
    public static Task<List<Guid>> AssignedApplicationsAsync(AppDbContext db, JobScope scope, CancellationToken ct) =>
        db.ApplicationAssignments
            .Where(assignment => assignment.UserId == scope.UserId
                                 && db.Applications.Any(application =>
                                     application.Id == assignment.ApplicationId && application.JobId == scope.JobId))
            .Select(assignment => assignment.ApplicationId)
            .ToListAsync(ct);

    /// <summary>Refuses unless every id is the caller or a recruiter of the company. Fails closed (503).</summary>
    public static async Task<IResult?> EnsureCompanyRecruitersAsync(
        HttpContext ctx,
        CompanyDirectoryClient directory,
        Guid companyId,
        Guid callerId,
        params IEnumerable<Guid> userIds)
    {
        var others = userIds.Where(userId => userId != callerId).Distinct().ToArray();
        if (others.Length == 0)
            return null;

        var members = await directory.GetMembersAsync(companyId, ctx.RequestAborted);
        if (members is null)
            return DirectoryUnavailable();

        var known = members.Select(member => member.UserId).ToHashSet();
        var unknown = others.Where(userId => !known.Contains(userId)).ToArray();
        return unknown.Length == 0
            ? null
            : Results.BadRequest(new { message = "Not a recruiter of your company.", userIds = unknown });
    }

    public static IResult DirectoryUnavailable() =>
        Results.Problem(
            detail: "The company member directory is unavailable.",
            statusCode: StatusCodes.Status503ServiceUnavailable);

    public static IResult JobUnavailable() =>
        Results.Problem(
            detail: "Job ownership cannot be verified right now.",
            statusCode: StatusCodes.Status503ServiceUnavailable);

    public static IResult NotOnTeam() =>
        Forbidden("You are not on this job's hiring team, or your role does not allow this.");

    public static IResult Forbidden(
        string message = "Forbidden. You do not have permission to perform this action.") =>
        Error(403, message);

    private static IResult Error(int status, string message) =>
        Results.Json(new { message }, statusCode: status);
}
