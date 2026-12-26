using App.Api.Services;
using Microsoft.Extensions.Options;
using SharedKernel.Kafka;

namespace App.Api.Workers;

/// <summary>
/// Reads job-svc's <c>job-events</c> topic so applications of a deleted job are cancelled
/// (<see cref="JobRemovalService"/>). Runs in its own consumer group, KAFKA_GROUP_APP_JOBS (default
/// <c>app-svc-jobs</c>), so its offsets never mix with another service's. Idle when Kafka is not configured.
/// </summary>
public class JobEventsConsumer : KafkaConsumerService
{
    private readonly IConfiguration _config;
    private readonly IServiceScopeFactory _scopes;

    public JobEventsConsumer(
        IOptions<KafkaOptions> kafka,
        IConfiguration config,
        IServiceScopeFactory scopes,
        ILogger<JobEventsConsumer> logger)
        : base(kafka, logger)
    {
        _config = config;
        _scopes = scopes;
    }

    protected override string Topic => Resolve(_config["KAFKA_TOPIC_JOB_EVENTS"], "job-events");

    protected override string GroupId => Resolve(_config["KAFKA_GROUP_APP_JOBS"], "app-svc-jobs");

    protected override async Task<MessageOutcome> HandleMessageAsync(string? key, string value, CancellationToken ct)
    {
        using var scope = _scopes.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<JobRemovalService>().HandleJobEventAsync(value, ct);
    }

    private static string Resolve(string? value, string fallback) =>
        string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();
}
