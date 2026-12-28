using System.Text;
using App.Api.Bootstrap;
using App.Api.Auth;
using App.Api.Endpoints;
using App.Api.Middleware;
using App.Api.Observability;
using App.Api.Services;
using App.Api.Workers;
using App.Core.Interfaces;
using App.Infrastructure.Data;
using App.Infrastructure.Services;
using App.Infrastructure.Workers;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using SharedKernel;
using SharedKernel.Kafka;
using OpenTelemetry.Metrics;

var builder = WebApplication.CreateBuilder(args);

// PBL6-49: Serilog (compact JSON in non-Development) + correlation id
builder.AddServiceLogging("application");

// Monitoring: expose OpenTelemetry metrics on /metrics (Prometheus scrape target).
builder.Services.AddOpenTelemetry()
    .WithMetrics(metrics =>
    {
        metrics
            .AddAspNetCoreInstrumentation()
            .AddHttpClientInstrumentation()
            .AddRuntimeInstrumentation()
            .AddPrometheusExporter();
    });

// Database connection string from environment (PORT-05 / SEC-08)
var conn = builder.Configuration["DATABASE_URL_APP"]
           ?? builder.Configuration.GetConnectionString("AppDb");

if (string.IsNullOrWhiteSpace(conn))
{
    if (builder.Environment.IsDevelopment())
    {
        conn = "Host=localhost;Port=5432;Database=job_platform_app;Username=postgres;Password=postgres";
    }
    else
    {
        throw new InvalidOperationException(
            "Database connection string is not configured. Set DATABASE_URL_APP environment variable or ConnectionStrings:AppDb.");
    }
}

// Schema migration is a separate deploy step: `migrate` applies pending migrations and exits.
// The web host never migrates on startup.
if (MigrateCommand.IsInvoked(args))
    return await MigrateCommand.RunAsync(args, conn, Console.Out, Console.Error);

builder.Services.AddDbContext<AppDbContext>(o => o.UseNpgsql(conn));
builder.Services.AddServiceHealthChecks<AppDbContext>(builder.Configuration, kafka: true);

builder.Services.AddSingleton<IFileStorageService, LocalCvStorageService>();

// PBL6-34: Kafka application-events producer (SRS KAFKA-01-02), used by OutboxPublisherService.
// Without KAFKA_BOOTSTRAP_SERVERS every publish fails and the rows wait in the outbox.
builder.Services.Configure<KafkaOptions>(o =>
{
    o.BootstrapServers = builder.Configuration["KAFKA_BOOTSTRAP_SERVERS"]
        ?? builder.Configuration["Kafka:BootstrapServers"] ?? "";
});
builder.Services.AddSingleton<IKafkaProducer>(sp =>
{
    var options = sp.GetRequiredService<IOptions<KafkaOptions>>();
    if (string.IsNullOrWhiteSpace(options.Value.BootstrapServers))
    {
        return new UnconfiguredKafkaProducer();
    }

    return new KafkaProducerService(options, sp.GetRequiredService<ILogger<KafkaProducerService>>());
});
// Transactional outbox: application events are written in the same SaveChanges as the change and sent here.
builder.Services.AddHostedService<OutboxPublisherService>();

// Automatic CV scoring: ai-svc scores each new application against its job (no third-party AI API).
// The timeout bounds one call; the worker lease (ResumeScoringWorkerService.LeaseDuration) covers a full batch.
// Registered as a singleton too, so tests can run a scoring cycle directly.
// Per-caller internal tokens: app-svc accepts job-svc and auth-svc only with their own tokens.
// Outside Development a missing accept-side value fails startup.
if (!builder.Environment.IsDevelopment() &&
    (string.IsNullOrWhiteSpace(builder.Configuration[InternalServiceAuth.JobCallerTokenKey])
     || string.IsNullOrWhiteSpace(builder.Configuration[InternalServiceAuth.AuthCallerTokenKey])))
{
    throw new InvalidOperationException(
        "APP_INTERNAL_TOKEN_FOR_JOB and APP_INTERNAL_TOKEN_FOR_AUTH are required outside Development");
}

// Production refuses a short token instead of silently sending a weak one. An unset token leaves scoring disabled.
var scoringToken = (builder.Configuration["AI_SCORING_SERVICE_TOKEN"] ?? "").Trim();
if (builder.Environment.IsProduction()
    && scoringToken.Length > 0
    && scoringToken.Length < AiServiceResumeScoringClient.MinTokenLength)
{
    throw new InvalidOperationException(
        $"AI_SCORING_SERVICE_TOKEN is too short. Use at least {AiServiceResumeScoringClient.MinTokenLength} characters.");
}

builder.Services.AddHttpClient<IResumeScoringClient, AiServiceResumeScoringClient>(client =>
{
    client.Timeout = TimeSpan.FromSeconds(60);
});
builder.Services.AddSingleton<ResumeScoringWorkerService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<ResumeScoringWorkerService>());

// PBL6-34 / B-10: job-svc HTTP client resolves JobTitle for application events.
// App-svc has no job read model, so the title is fetched over HTTP before publishing.
// Best-effort: disabled when JOB_SERVICE_URL is unset; failures publish an empty title.
builder.Services.AddHttpClient<JobServiceClient>(client =>
{
    client.Timeout = TimeSpan.FromSeconds(5);
});

// A deleted job cancels the applications still waiting on it (job-events, own consumer group).
builder.Services.AddScoped<JobRemovalService>();
builder.Services.AddHostedService<JobEventsConsumer>();

// Recruiter email and interview invites leave through notif-svc, which owns SMTP. A missing URL or
// shared token disables sending (interviews are still saved and the API reports inviteSent=false).
builder.Services.AddHttpClient<NotifEmailClient>(client =>
{
    client.Timeout = TimeSpan.FromSeconds(10);
});

// Hourly cap on recruiter-composed email.
builder.Services.AddSingleton<EmailQuota>();

// Removes recruiters who lost access from their mail threads. Also a singleton so tests can run a cycle.
builder.Services.AddSingleton<ThreadRevocationWorker>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<ThreadRevocationWorker>());

// Recruiters of a company, from auth-svc. Collaboration writes that name another user fail closed without it.
builder.Services.AddHttpClient<CompanyDirectoryClient>(client =>
{
    client.Timeout = TimeSpan.FromSeconds(5);
});

// Auth config: RS256 access tokens from auth-svc, keys from its JWKS (Jwt__MetadataAddress). No shared secret.
if (!builder.Environment.IsDevelopment())
{
    builder.Services.AddRs256JwtBearer(builder.Configuration);
    builder.Services.AddAuthorization();
}

builder.Services.AddProblemDetails();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(o =>
{
    o.SwaggerDoc("v1", new() { Title = "Application Service", Version = "v0.1.0" });
    o.AddSecurityDefinition("X-User-Id", new()
    {
        In = Microsoft.OpenApi.Models.ParameterLocation.Header,
        Name = "X-User-Id",
        Type = Microsoft.OpenApi.Models.SecuritySchemeType.ApiKey,
        Description = "Dev-only: Candidate or Recruiter UUID"
    });
    o.AddSecurityDefinition("X-User-Role", new()
    {
        In = Microsoft.OpenApi.Models.ParameterLocation.Header,
        Name = "X-User-Role",
        Type = Microsoft.OpenApi.Models.SecuritySchemeType.ApiKey,
        Description = "Dev-only: User | Recruiter | Admin"
    });
});

var app = builder.Build();

// One-off data fix: copy job title, company and location onto applications submitted before they were stored.
if (BackfillJobSnapshotsCommand.IsInvoked(args))
    return await BackfillJobSnapshotsCommand.RunAsync(args, app.Services, Console.Out, Console.Error);

app.UseServiceLogging();
app.UseExceptionHandler();

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();

    var enableDevAuth = app.Configuration.GetValue<bool>("ENABLE_DEV_AUTH") ||
                        string.Equals(Environment.GetEnvironmentVariable("ENABLE_DEV_AUTH"), "true", StringComparison.OrdinalIgnoreCase);
    if (enableDevAuth)
    {
        app.UseMiddleware<DevAuthMiddleware>();
    }
}
else
{
    app.UseAuthentication();
    app.UseAuthorization();
}

// Monitoring: /metrics is meant for the internal scrape network; keep it off in
// Production unless METRICS_ENABLED=true (all services are publicly reachable).
if (app.Configuration.GetValue("METRICS_ENABLED", !app.Environment.IsProduction()))
{
    app.MapPrometheusScrapingEndpoint();
}

// Health check endpoint (6-nfr.md:REL-06, 8-system-architecture.md)
// /health = static liveness, /health/ready = dependency checks (PBL6-49)
app.MapServiceHealth("application");

app.MapGet("/", () => Results.Ok(new { service = "application", version = "0.1.0" }))
   .ExcludeFromDescription();

app.MapApplicationEndpoints();
app.MapEngagementEndpoints();
app.MapCandidateInviteEndpoints();
app.MapDocEndpoints();
app.MapCollaborationEndpoints();
app.MapInterviewFeedbackEndpoints();
app.MapInternalStatsEndpoints();
app.MapInternalApplicationsEndpoints();

app.Run();

return 0;

// For WebApplicationFactory in tests
public partial class Program { }
