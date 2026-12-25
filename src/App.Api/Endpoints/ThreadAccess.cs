using System.Net.Mail;
using App.Api.Services;
using App.Core.Entities;
using App.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace App.Api.Endpoints;

/// <summary>
/// Keeps the recruiters on an application's mail thread in step with who may read the application.
/// notif-svc protects the first recipient of a thread as the candidate and re-adds any address a later
/// send names, so mail carrying an application id goes to the candidate and names current readers only.
/// </summary>
internal static class ThreadAccess
{
    private const int MaxParticipants = 50;

    /// <summary>
    /// Makes the sender and every company recruiter attached to the application (hiring team, assignees,
    /// poster, company owner, <paramref name="alsoInvolved"/>) participants of its thread, records them
    /// for later revocation and returns their addresses. They are not emailed. Without the directory only
    /// the sender is returned, so the candidate's mail is never held back by it.
    /// </summary>
    public static async Task<string[]> ShareAsync(
        HttpContext ctx,
        AppDbContext db,
        JobDetails? job,
        Guid jobId,
        Guid applicationId,
        (Guid UserId, string? Email)? sender,
        Guid? alsoInvolved = null)
    {
        var ct = ctx.RequestAborted;
        var recipients = new List<(Guid UserId, string Email)>();
        if (sender is { Email: { } senderEmail } && !string.IsNullOrWhiteSpace(senderEmail))
            recipients.Add((sender.Value.UserId, senderEmail));

        if (job is not null)
            recipients.AddRange(await ColleaguesAsync(ctx, db, job, jobId, applicationId, sender?.UserId, alsoInvolved));

        // One malformed address would make notif-svc refuse the whole send, and later the whole revocation.
        recipients = recipients
            .Where(recipient => recipient.Email.Length <= ThreadParticipantGrant.EmailMaxLength
                                && MailAddress.TryCreate(recipient.Email, out var parsed)
                                && parsed.Address == recipient.Email)
            .DistinctBy(recipient => recipient.Email, StringComparer.OrdinalIgnoreCase)
            .Take(MaxParticipants)
            .ToList();

        // Recorded before sending: revoking an address that never joined is harmless, the reverse is not.
        var grants = await db.ThreadParticipantGrants
            .Where(grant => grant.ApplicationId == applicationId)
            .ToListAsync(ct);
        foreach (var (userId, email) in recipients)
        {
            var grant = grants.FirstOrDefault(candidate =>
                candidate.UserId == userId
                && candidate.Email.Equals(email, StringComparison.OrdinalIgnoreCase));
            if (grant is null)
                db.ThreadParticipantGrants.Add(new ThreadParticipantGrant(applicationId, jobId, userId, email));
            else
                grant.Keep();
        }

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // A concurrent send recorded the same participants.
            db.ChangeTracker.Clear();
        }

        return recipients.Select(recipient => recipient.Email).ToArray();
    }

    /// <summary>
    /// Call before saving a membership or assignment change. <paramref name="after"/> describes the job's
    /// teams once saved; the assignment arguments describe an assignment being added or removed. Grants of
    /// recruiters who lose access are marked for revocation, regained ones are unmarked.
    /// </summary>
    public static async Task SyncAsync(
        AppDbContext db,
        JobScope after,
        CancellationToken ct,
        (Guid ApplicationId, Guid UserId)? assigned = null,
        (Guid ApplicationId, Guid UserId)? unassigned = null)
    {
        var grants = await db.ThreadParticipantGrants
            .Where(grant => grant.JobId == after.JobId)
            .ToListAsync(ct);
        if (grants.Count == 0)
            return;

        var applicationIds = grants.Select(grant => grant.ApplicationId).Distinct().ToList();
        var assignments = (await db.ApplicationAssignments
                .AsNoTracking()
                .Where(assignment => applicationIds.Contains(assignment.ApplicationId))
                .Select(assignment => new { assignment.ApplicationId, assignment.UserId })
                .ToListAsync(ct))
            .Select(assignment => (assignment.ApplicationId, assignment.UserId))
            .ToHashSet();
        if (assigned is { } added)
            assignments.Add(added);
        if (unassigned is { } removed)
            assignments.Remove(removed);

        foreach (var grant in grants)
        {
            if (after.AccessFor(grant.UserId).CanRead(assignments.Contains((grant.ApplicationId, grant.UserId))))
                grant.Keep();
            else
                grant.RequestRevocation();
        }
    }

    private static async Task<IEnumerable<(Guid UserId, string Email)>> ColleaguesAsync(
        HttpContext ctx,
        AppDbContext db,
        JobDetails job,
        Guid jobId,
        Guid applicationId,
        Guid? senderId,
        Guid? alsoInvolved)
    {
        var ct = ctx.RequestAborted;
        var members = await db.HiringTeams
            .AsNoTracking()
            .Where(team => team.JobId == jobId)
            .SelectMany(team => team.Members)
            .Select(member => new { member.UserId, member.HiringTeamId, member.Role })
            .ToListAsync(ct);
        var assignees = await db.ApplicationAssignments
            .Where(assignment => assignment.ApplicationId == applicationId)
            .Select(assignment => assignment.UserId)
            .ToListAsync(ct);

        var scope = new JobScope(
            jobId,
            senderId ?? Guid.Empty,
            job,
            members.Count > 0,
            members.Select(member => new TeamMembership(member.HiringTeamId, member.UserId, member.Role)).ToArray());

        var ids = members.Select(member => member.UserId)
            .Concat(assignees)
            .Append(job.RecruiterId)
            .Append(job.CompanyOwnerId)
            .Append(alsoInvolved ?? Guid.Empty)
            .Where(userId => userId != Guid.Empty && userId != senderId)
            .Distinct()
            .Where(userId => scope.AccessFor(userId).CanRead(assignees.Contains(userId)))
            .ToArray();
        if (ids.Length == 0)
            return [];

        var directory = ctx.RequestServices?.GetService<CompanyDirectoryClient>();
        var company = directory is null ? null : await directory.GetMembersAsync(job.CompanyId, ct);
        if (company is null)
        {
            ctx.RequestServices?.GetService<ILoggerFactory>()?.CreateLogger(typeof(ThreadAccess))
                .LogWarning(
                    "Member directory unavailable: only the sender joins the mail thread of application {ApplicationId}.",
                    applicationId);
            return [];
        }

        var emails = company.ToDictionary(member => member.UserId, member => member.Email);
        return ids
            .Where(userId => emails.TryGetValue(userId, out var email) && !string.IsNullOrWhiteSpace(email))
            .Select(userId => (userId, emails[userId]));
    }
}
