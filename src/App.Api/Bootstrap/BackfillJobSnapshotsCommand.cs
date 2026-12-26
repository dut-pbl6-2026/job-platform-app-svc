using App.Api.Services;
using App.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace App.Api.Bootstrap;

/// <summary>
/// One-off <c>backfill-job-snapshots</c> command. Fills the job title, company name and location of
/// applications submitted before app-svc stored them, reading each distinct job once from job-svc's
/// internal endpoint (which also answers for taken-down jobs). Safe to re-run: only rows whose
/// <c>JobTitle</c> is still null are touched. Run it after <c>migrate</c>, with the same environment
/// as the web host (database, <c>JOB_SERVICE_URL</c>, <c>JOB_INTERNAL_TOKEN_FOR_APP</c>).
/// </summary>
public static class BackfillJobSnapshotsCommand
{
    public const string Name = "backfill-job-snapshots";

    public static bool IsInvoked(string[] args) => args.Length > 0 && args[0] == Name;

    /// <summary>
    /// Returns the process exit code: 0 when every job was resolved (found, or gone from job-svc),
    /// 1 when job-svc could not answer for some jobs (re-run later), 2 on unexpected extra arguments.
    /// </summary>
    public static async Task<int> RunAsync(
        string[] args,
        IServiceProvider services,
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken ct = default)
    {
        if (args.Length != 1)
        {
            stderr.WriteLine($"Usage: {Name}   (takes no further arguments)");
            return 2;
        }

        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var jobs = scope.ServiceProvider.GetRequiredService<JobServiceClient>();
        if (!jobs.Enabled)
        {
            stderr.WriteLine($"{Name} failed: JOB_SERVICE_URL is not configured.");
            return 1;
        }

        var result = await BackfillAsync(db, jobs, ct);
        stdout.WriteLine(
            $"{Name}: {result.Updated} application(s) updated; jobs found {result.JobsFound}, " +
            $"gone from job-svc {result.JobsNotFound}, unavailable {result.JobsUnavailable}.");
        return result.JobsUnavailable == 0 ? 0 : 1;
    }

    public sealed record Result(int Updated, int JobsFound, int JobsNotFound, int JobsUnavailable);

    public static async Task<Result> BackfillAsync(AppDbContext db, JobServiceClient jobs, CancellationToken ct = default)
    {
        var jobIds = await db.Applications
            .Where(a => a.JobTitle == null)
            .Select(a => a.JobId)
            .Distinct()
            .ToListAsync(ct);

        int updated = 0, found = 0, notFound = 0, unavailable = 0;
        foreach (var jobId in jobIds)
        {
            var (status, job) = await jobs.GetJobAsync(jobId, ct);
            if (status == JobLookupStatus.NotFound)
            {
                // Hard-deleted: nothing to copy. Clients show these rows as a job no longer listed.
                notFound++;
                continue;
            }

            if (status != JobLookupStatus.Found)
            {
                unavailable++;
                continue;
            }

            found++;
            var applications = await db.Applications
                .Where(a => a.JobId == jobId && a.JobTitle == null)
                .ToListAsync(ct);
            foreach (var application in applications)
                application.SetJobSnapshot(job!.Title, job.CompanyName, job.Location);

            // One save per job: a failure part-way keeps the jobs already done.
            await db.SaveChangesAsync(ct);
            updated += applications.Count;
        }

        return new Result(updated, found, notFound, unavailable);
    }
}
