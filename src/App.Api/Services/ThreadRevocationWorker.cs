using App.Infrastructure.Data;
using App.Infrastructure.Workers;
using Microsoft.EntityFrameworkCore;

namespace App.Api.Services;

/// <summary>
/// Takes recruiters who lost access off their mail threads in notif-svc. Retries with backoff until
/// notif-svc confirms; a pending revocation is never dropped.
/// </summary>
public sealed class ThreadRevocationWorker : BackgroundService
{
    private const int BatchSize = 500;
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(5);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<ThreadRevocationWorker> _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public ThreadRevocationWorker(IServiceScopeFactory scopeFactory, ILogger<ThreadRevocationWorker> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await RevokePendingAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Thread revocation cycle failed. Retrying next cycle.");
            }

            try
            {
                await Task.Delay(PollInterval, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    /// <summary>Delivers every due revocation, one call per application.</summary>
    public async Task RevokePendingAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var notif = scope.ServiceProvider.GetRequiredService<NotifEmailClient>();
            var now = DateTime.UtcNow;

            var due = await db.ThreadParticipantGrants
                .Where(grant => grant.RevokeRequestedAtUtc != null
                                && (grant.NextAttemptAtUtc == null || grant.NextAttemptAtUtc <= now))
                .OrderBy(grant => grant.RevokeRequestedAtUtc)
                .Take(BatchSize)
                .ToListAsync(ct);

            foreach (var application in due.GroupBy(grant => grant.ApplicationId).ToArray())
            {
                var emails = application.Select(grant => grant.Email).Distinct().ToArray();
                if (await notif.RevokeParticipantsAsync(application.Key, emails, ct))
                {
                    var ids = application.Select(grant => grant.Id).ToArray();
                    db.ChangeTracker.Clear();
                    // A grant renewed while the call was in flight stays on record.
                    db.ThreadParticipantGrants.RemoveRange(await db.ThreadParticipantGrants
                        .Where(grant => ids.Contains(grant.Id) && grant.RevokeRequestedAtUtc != null)
                        .ToListAsync(ct));
                }
                else
                {
                    var failed = application.Select(grant => grant.Id).ToArray();
                    db.ChangeTracker.Clear();
                    var rows = await db.ThreadParticipantGrants.Where(grant => failed.Contains(grant.Id)).ToListAsync(ct);
                    foreach (var grant in rows)
                        grant.RecordFailure(now + OutboxRetryPolicy.DelayAfterFailure(grant.Attempts + 1));

                    var attempts = rows.Count == 0 ? 0 : rows.Max(grant => grant.Attempts);
                    _logger.Log(
                        attempts >= OutboxRetryPolicy.ErrorLogThreshold ? LogLevel.Error : LogLevel.Warning,
                        "Could not remove recruiters from the mail thread of application {ApplicationId} (attempt {Attempts}).",
                        application.Key, attempts);
                }

                await db.SaveChangesAsync(ct);
            }
        }
        finally
        {
            _gate.Release();
        }
    }
}
