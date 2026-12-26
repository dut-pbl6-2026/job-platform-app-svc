using System.Text.Json;
using App.Core.Entities;
using App.Infrastructure.Data;
using App.Infrastructure.Outbox;
using Microsoft.EntityFrameworkCore;
using SharedKernel.Events;
using SharedKernel.Kafka;

namespace App.Api.Services;

/// <summary>
/// Reacts to job-events from job-svc. On <c>job.deleted</c>, every application still waiting on the job
/// (Pending, Reviewed, Shortlisted) becomes Cancelled, its upcoming interviews are called off, and the
/// candidate is told through an <c>application.status_changed</c> outbox event.
///
/// job-svc sends <c>job.deleted</c> for an admin takedown too, and a takedown can be restored, so the job is
/// looked up first: only a job deleted for good (Deleted and not taken down, or gone) cancels anything.
/// Handling is idempotent: a replayed event finds no open application and writes nothing.
/// </summary>
public class JobRemovalService
{
    /// <summary>
    /// Deletions older than this cancel silently. A new consumer group reads the topic from its start,
    /// and candidates should not be mailed about jobs removed long before this service listened.
    /// </summary>
    public static readonly TimeSpan NotifyWindow = TimeSpan.FromHours(24);

    private readonly AppDbContext _db;
    private readonly JobServiceClient _jobs;
    private readonly ILogger<JobRemovalService> _logger;

    public JobRemovalService(AppDbContext db, JobServiceClient jobs, ILogger<JobRemovalService> logger)
    {
        _db = db;
        _jobs = jobs;
        _logger = logger;
    }

    public async Task<MessageOutcome> HandleJobEventAsync(string value, CancellationToken ct)
    {
        string? eventType;
        try
        {
            using var doc = JsonDocument.Parse(value);
            eventType = doc.RootElement.TryGetProperty("eventType", out var type) ? type.GetString() : null;
        }
        catch (JsonException)
        {
            _logger.LogWarning("Kafka poison message on job-events: not JSON. Skipping.");
            return MessageOutcome.Skip;
        }

        if (eventType != JobEventTypes.Deleted)
            return MessageOutcome.Skip;

        EventEnvelope<JobDeletedEvent>? envelope;
        try
        {
            envelope = JsonSerializer.Deserialize<EventEnvelope<JobDeletedEvent>>(value, KafkaJson.Options);
        }
        catch (JsonException)
        {
            envelope = null;
        }

        if (envelope?.Payload is null || envelope.Payload.JobId == Guid.Empty)
        {
            _logger.LogWarning("Kafka poison message on job-events: job.deleted without a job id. Skipping.");
            return MessageOutcome.Skip;
        }

        return await CancelOpenApplicationsAsync(envelope.Payload.JobId, envelope.Payload.OccurredAt, ct);
    }

    private async Task<MessageOutcome> CancelOpenApplicationsAsync(Guid jobId, DateTime occurredAt, CancellationToken ct)
    {
        var open = await _db.Applications
            .Where(a => a.JobId == jobId
                && (a.Status == ApplicationStatus.Pending
                    || a.Status == ApplicationStatus.Reviewed
                    || a.Status == ApplicationStatus.Shortlisted))
            .ToListAsync(ct);
        if (open.Count == 0)
            return MessageOutcome.Handled;

        var (lookup, job) = await _jobs.GetJobAsync(jobId, ct);
        if (lookup == JobLookupStatus.Unavailable)
            return MessageOutcome.Retry;

        // Found and not deleted for good: an admin restored it, or it is a takedown, or job-svc is too old to say.
        if (lookup == JobLookupStatus.Found && (job!.Status != JobStatus.Deleted || job.TakenDown != false))
        {
            _logger.LogInformation(
                "job.deleted for {JobId} left {Count} application(s) open: job status {Status}, takenDown {TakenDown}.",
                jobId, open.Count, job.Status, job.TakenDown);
            return MessageOutcome.Handled;
        }

        var title = job?.Title ?? string.Empty;
        var notify = DateTime.UtcNow - occurredAt <= NotifyWindow;
        var ids = open.Select(a => a.Id).ToList();
        var interviews = await _db.Interviews
            .Where(i => ids.Contains(i.ApplicationId) && i.Status == InterviewStatus.Scheduled && i.StartsAtUtc > DateTime.UtcNow)
            .ToListAsync(ct);

        foreach (var application in open)
        {
            var previous = application.Status;
            var history = application.CancelBecauseJobRemoved()!;
            _db.StatusHistories.Add(history);
            if (notify)
            {
                if (string.IsNullOrEmpty(title))
                    title = interviews.FirstOrDefault(i => i.ApplicationId == application.Id)?.JobTitle ?? string.Empty;
                _db.OutboxEvents.Add(ApplicationOutboxEvents.StatusChanged(
                    application, previous.ToString(), Application.SystemActorId, title));
            }
        }

        foreach (var interview in interviews)
            interview.Cancel();

        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            // A recruiter changed one of them at the same moment; read again and retry.
            return MessageOutcome.Retry;
        }

        _logger.LogInformation(
            "Cancelled {Count} open application(s) and {Interviews} interview(s) of deleted job {JobId}; candidates notified: {Notified}.",
            open.Count, interviews.Count, jobId, notify);
        return MessageOutcome.Handled;
    }
}
