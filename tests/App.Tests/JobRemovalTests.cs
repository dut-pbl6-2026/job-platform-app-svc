using System.Net;
using System.Text;
using System.Text.Json;
using App.Api.Services;
using App.Core.Entities;
using App.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using SharedKernel.Events;
using SharedKernel.Kafka;
using Xunit;

namespace App.Tests;

/// <summary>
/// When job-svc deletes a job for good, the applications still waiting on it are cancelled, the
/// candidate is told once, and upcoming interviews are called off. A takedown by an admin can be
/// restored, so it leaves applications alone.
/// </summary>
public class JobRemovalTests : IDisposable
{
    private readonly AppDbContext _db = new(new DbContextOptionsBuilder<AppDbContext>()
        .UseInMemoryDatabase("JobRemoval_" + Guid.NewGuid())
        .Options);
    private readonly Guid _jobId = Guid.NewGuid();

    public void Dispose() => _db.Dispose();

    private static JobServiceClient JobSvc(string status, bool takenDown = false) =>
        TestJobCompany.WithResponder(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(
                $"{{\"companyId\":\"{TestJobCompany.CompanyId}\",\"status\":\"{status}\",\"title\":\"{TestJobCompany.Title}\","
                + $"\"takenDown\":{(takenDown ? "true" : "false")}}}",
                Encoding.UTF8, "application/json"),
        });

    private JobRemovalService Service(JobServiceClient jobs) =>
        new(_db, jobs, NullLogger<JobRemovalService>.Instance);

    private Application Seed(ApplicationStatus status, Guid? jobId = null)
    {
        var app = new Application(jobId ?? _jobId, Guid.NewGuid(), "https://cv.test/cv.pdf");
        var recruiter = Guid.NewGuid();
        if (status is ApplicationStatus.Reviewed or ApplicationStatus.Shortlisted or ApplicationStatus.Accepted)
            app.UpdateStatus(ApplicationStatus.Reviewed, recruiter);
        if (status is ApplicationStatus.Shortlisted or ApplicationStatus.Accepted)
            app.UpdateStatus(ApplicationStatus.Shortlisted, recruiter);
        if (status is ApplicationStatus.Accepted)
            app.UpdateStatus(ApplicationStatus.Accepted, recruiter);
        if (status is ApplicationStatus.Rejected)
            app.UpdateStatus(ApplicationStatus.Rejected, recruiter);
        _db.Applications.Add(app);
        _db.SaveChanges();
        return app;
    }

    private string Deleted(DateTime? occurredAt = null, Guid? jobId = null) =>
        JsonSerializer.Serialize(
            EventEnvelope<JobDeletedEvent>.Create(
                JobEventTypes.Deleted, new JobDeletedEvent(jobId ?? _jobId, occurredAt ?? DateTime.UtcNow)),
            KafkaJson.Options);

    private ApplicationStatus StatusOf(Application app) =>
        _db.Applications.AsNoTracking().Single(a => a.Id == app.Id).Status;

    [Fact]
    public async Task Deleting_a_job_cancels_its_open_applications_and_keeps_decided_ones()
    {
        var pending = Seed(ApplicationStatus.Pending);
        var reviewed = Seed(ApplicationStatus.Reviewed);
        var shortlisted = Seed(ApplicationStatus.Shortlisted);
        var accepted = Seed(ApplicationStatus.Accepted);
        var rejected = Seed(ApplicationStatus.Rejected);
        var otherJob = Seed(ApplicationStatus.Pending, Guid.NewGuid());

        var outcome = await Service(JobSvc("Deleted")).HandleJobEventAsync(Deleted(), CancellationToken.None);

        Assert.Equal(MessageOutcome.Handled, outcome);
        Assert.Equal(ApplicationStatus.Cancelled, StatusOf(pending));
        Assert.Equal(ApplicationStatus.Cancelled, StatusOf(reviewed));
        Assert.Equal(ApplicationStatus.Cancelled, StatusOf(shortlisted));
        Assert.Equal(ApplicationStatus.Accepted, StatusOf(accepted));
        Assert.Equal(ApplicationStatus.Rejected, StatusOf(rejected));
        Assert.Equal(ApplicationStatus.Pending, StatusOf(otherJob));
        Assert.Contains(_db.StatusHistories.AsNoTracking(),
            h => h.ApplicationId == pending.Id && h.Status == ApplicationStatus.Cancelled);
    }

    [Fact]
    public async Task Each_cancelled_application_writes_one_status_changed_event_with_the_job_title()
    {
        var pending = Seed(ApplicationStatus.Pending);

        await Service(JobSvc("Deleted")).HandleJobEventAsync(Deleted(), CancellationToken.None);

        var row = Assert.Single(_db.OutboxEvents.AsNoTracking());
        Assert.Equal(ApplicationEventTypes.StatusChanged, row.EventType);
        var payload = JsonSerializer.Deserialize<EventEnvelope<ApplicationStatusChangedEvent>>(row.Payload, KafkaJson.Options)!.Payload;
        Assert.Equal(pending.Id, payload.ApplicationId);
        Assert.Equal("Pending", payload.PreviousStatus);
        Assert.Equal("Cancelled", payload.NewStatus);
        Assert.Equal(TestJobCompany.Title, payload.JobTitle);
    }

    [Fact]
    public async Task A_replayed_event_changes_nothing_and_sends_nothing_again()
    {
        Seed(ApplicationStatus.Pending);
        var service = Service(JobSvc("Deleted"));

        await service.HandleJobEventAsync(Deleted(), CancellationToken.None);
        var outcome = await service.HandleJobEventAsync(Deleted(), CancellationToken.None);

        Assert.Equal(MessageOutcome.Handled, outcome);
        Assert.Single(_db.OutboxEvents.AsNoTracking());
    }

    [Fact]
    public async Task An_old_deletion_cancels_without_emailing()
    {
        // A new consumer group reads job-events from the start; deletions from before it ran
        // must not mail candidates about jobs removed long ago.
        var pending = Seed(ApplicationStatus.Pending);

        await Service(JobSvc("Deleted")).HandleJobEventAsync(Deleted(DateTime.UtcNow.AddDays(-3)), CancellationToken.None);

        Assert.Equal(ApplicationStatus.Cancelled, StatusOf(pending));
        Assert.Empty(_db.OutboxEvents.AsNoTracking());
    }

    [Fact]
    public async Task A_takedown_that_can_be_restored_leaves_applications_alone()
    {
        var pending = Seed(ApplicationStatus.Pending);

        var outcome = await Service(JobSvc("Deleted", takenDown: true)).HandleJobEventAsync(Deleted(), CancellationToken.None);

        Assert.Equal(MessageOutcome.Handled, outcome);
        Assert.Equal(ApplicationStatus.Pending, StatusOf(pending));
        Assert.Empty(_db.OutboxEvents.AsNoTracking());
    }

    [Fact]
    public async Task A_job_service_that_does_not_say_whether_it_was_a_takedown_leaves_applications_alone()
    {
        // An older job-svc has no takenDown field; cancelling could not be undone, so nothing is cancelled.
        var pending = Seed(ApplicationStatus.Pending);

        await Service(TestJobCompany.WithJobStatus("Deleted")).HandleJobEventAsync(Deleted(), CancellationToken.None);

        Assert.Equal(ApplicationStatus.Pending, StatusOf(pending));
    }

    [Fact]
    public async Task A_job_that_is_live_again_leaves_applications_alone()
    {
        // The delete event arrives late, after an admin restored the job.
        var pending = Seed(ApplicationStatus.Pending);

        await Service(JobSvc("Active")).HandleJobEventAsync(Deleted(), CancellationToken.None);

        Assert.Equal(ApplicationStatus.Pending, StatusOf(pending));
    }

    [Fact]
    public async Task A_hard_deleted_job_still_cancels_its_applications()
    {
        var pending = Seed(ApplicationStatus.Pending);

        await Service(TestJobCompany.Missing()).HandleJobEventAsync(Deleted(), CancellationToken.None);

        Assert.Equal(ApplicationStatus.Cancelled, StatusOf(pending));
    }

    [Fact]
    public async Task Job_service_down_retries_without_changing_anything()
    {
        var pending = Seed(ApplicationStatus.Pending);

        var outcome = await Service(TestJobCompany.Down()).HandleJobEventAsync(Deleted(), CancellationToken.None);

        Assert.Equal(MessageOutcome.Retry, outcome);
        Assert.Equal(ApplicationStatus.Pending, StatusOf(pending));
    }

    [Fact]
    public async Task Upcoming_interviews_of_cancelled_applications_are_called_off()
    {
        var pending = Seed(ApplicationStatus.Shortlisted);
        var interview = new Interview(
            pending.Id, _jobId, TestJobCompany.Title, TestJobCompany.CompanyId, pending.ApplicantId, "Ứng viên",
            "candidate@example.test", Guid.NewGuid(), "Nhà tuyển dụng", "recruiter@example.test",
            DateTime.UtcNow.AddDays(2), 45, InterviewMode.Online, "https://meet.example.test/room", null);
        _db.Interviews.Add(interview);
        _db.SaveChanges();

        await Service(JobSvc("Deleted")).HandleJobEventAsync(Deleted(), CancellationToken.None);

        Assert.Equal(InterviewStatus.Cancelled, _db.Interviews.AsNoTracking().Single().Status);
    }

    [Theory]
    [InlineData("{\"eventType\":\"job.created\",\"payload\":{}}")]
    [InlineData("{\"eventType\":\"job.updated\",\"payload\":{}}")]
    public async Task Other_job_events_are_skipped(string message)
    {
        var pending = Seed(ApplicationStatus.Pending);

        var outcome = await Service(JobSvc("Deleted")).HandleJobEventAsync(message, CancellationToken.None);

        Assert.Equal(MessageOutcome.Skip, outcome);
        Assert.Equal(ApplicationStatus.Pending, StatusOf(pending));
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{\"eventType\":\"job.deleted\",\"payload\":{\"jobId\":\"00000000-0000-0000-0000-000000000000\"}}")]
    public async Task Poison_messages_are_skipped(string message)
    {
        var outcome = await Service(JobSvc("Deleted")).HandleJobEventAsync(message, CancellationToken.None);

        Assert.Equal(MessageOutcome.Skip, outcome);
    }

    [Fact]
    public void Cancelled_is_final_and_no_recruiter_can_set_it()
    {
        Assert.Empty(Application.AllowedTransitions[ApplicationStatus.Cancelled]);
        Assert.DoesNotContain(Application.AllowedTransitions.Values, next => next.Contains(ApplicationStatus.Cancelled));
    }
}
