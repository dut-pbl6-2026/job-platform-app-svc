using System.Net;
using System.Net.Http.Json;
using App.Api.Bootstrap;
using App.Core.Entities;
using App.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace App.Tests;

public class BackfillJobSnapshotsCommandTests
{
    private static readonly Guid FoundJob = Guid.NewGuid();
    private static readonly Guid GoneJob = Guid.NewGuid();
    private static readonly Guid FlakyJob = Guid.NewGuid();

    private static AppDbContext NewDb(string name) =>
        new(new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(name).Options);

    private static Application NewApplication(Guid jobId) =>
        new(jobId, Guid.NewGuid(), "/api/applications/cv/x.pdf");

    private static HttpResponseMessage Respond(HttpRequestMessage request, List<string> paths)
    {
        var path = request.RequestUri!.AbsolutePath;
        paths.Add(path);
        if (path.EndsWith(GoneJob.ToString()))
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        if (path.EndsWith(FlakyJob.ToString()))
            return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = JsonContent.Create(new
            {
                companyId = TestJobCompany.CompanyId,
                status = "Deleted",
                title = "Backend Developer",
                companyName = "Snapshot Corp",
                location = "Đà Nẵng",
            }),
        };
    }

    [Fact]
    public async Task Backfill_FillsRowsOfFoundJobs_LeavesTheRest()
    {
        var name = Guid.NewGuid().ToString();
        var paths = new List<string>();
        var jobs = TestJobCompany.WithResponder(r => Respond(r, paths));
        Guid alreadySet;
        await using (var seed = NewDb(name))
        {
            seed.Applications.AddRange(
                NewApplication(FoundJob), NewApplication(FoundJob), NewApplication(GoneJob), NewApplication(FlakyJob));
            var snapshotted = NewApplication(Guid.NewGuid());
            snapshotted.SetJobSnapshot("Kept title", "Kept Corp", "Hà Nội");
            seed.Applications.Add(snapshotted);
            alreadySet = snapshotted.Id;
            await seed.SaveChangesAsync();
        }

        BackfillJobSnapshotsCommand.Result result;
        await using (var db = NewDb(name))
            result = await BackfillJobSnapshotsCommand.BackfillAsync(db, jobs);

        Assert.Equal(new BackfillJobSnapshotsCommand.Result(Updated: 2, JobsFound: 1, JobsNotFound: 1, JobsUnavailable: 1), result);
        // One lookup per distinct job still missing a snapshot.
        Assert.Equal(3, paths.Count);

        await using var check = NewDb(name);
        var found = await check.Applications.Where(a => a.JobId == FoundJob).ToListAsync();
        Assert.All(found, a =>
        {
            Assert.Equal("Backend Developer", a.JobTitle);
            Assert.Equal("Snapshot Corp", a.CompanyName);
            Assert.Equal("Đà Nẵng", a.JobLocation);
        });
        Assert.Null((await check.Applications.SingleAsync(a => a.JobId == GoneJob)).JobTitle);
        Assert.Null((await check.Applications.SingleAsync(a => a.JobId == FlakyJob)).JobTitle);
        Assert.Equal("Kept title", (await check.Applications.SingleAsync(a => a.Id == alreadySet)).JobTitle);
    }

    [Fact]
    public async Task Backfill_RerunAfterSuccess_DoesNothing()
    {
        var name = Guid.NewGuid().ToString();
        var paths = new List<string>();
        var jobs = TestJobCompany.WithResponder(r => Respond(r, paths));
        await using (var seed = NewDb(name))
        {
            seed.Applications.Add(NewApplication(FoundJob));
            await seed.SaveChangesAsync();
        }

        await using (var first = NewDb(name))
            await BackfillJobSnapshotsCommand.BackfillAsync(first, jobs);
        paths.Clear();
        BackfillJobSnapshotsCommand.Result second;
        await using (var db = NewDb(name))
            second = await BackfillJobSnapshotsCommand.BackfillAsync(db, jobs);

        Assert.Equal(new BackfillJobSnapshotsCommand.Result(0, 0, 0, 0), second);
        Assert.Empty(paths);
    }

    [Fact]
    public void IsInvoked_OnlyForItsOwnName()
    {
        Assert.True(BackfillJobSnapshotsCommand.IsInvoked(["backfill-job-snapshots"]));
        Assert.False(BackfillJobSnapshotsCommand.IsInvoked(["migrate"]));
        Assert.False(BackfillJobSnapshotsCommand.IsInvoked([]));
    }
}
