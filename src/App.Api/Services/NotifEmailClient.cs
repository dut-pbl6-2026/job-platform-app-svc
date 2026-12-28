using System.Net.Http.Json;
using System.Text.Json;

namespace App.Api.Services;

/// <summary>
/// Sends a recruiter-composed email, optionally with an iCalendar attachment, through notif-svc's
/// internal endpoint. app-svc never talks SMTP directly: notif-svc owns the transport and the
/// credentials. A failure never rolls back a saved interview; callers report whether the mail went out.
/// </summary>
public class NotifEmailClient
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly HttpClient _http;
    private readonly string _baseUrl;
    private readonly string _internalToken;
    private readonly ILogger<NotifEmailClient> _logger;

    public NotifEmailClient(HttpClient http, IConfiguration configuration, ILogger<NotifEmailClient> logger)
    {
        _http = http;
        _baseUrl = (configuration["NOTIF_SERVICE_URL"] ?? "").Trim().TrimEnd('/');
        _internalToken = (configuration["NOTIF_INTERNAL_TOKEN"] ?? "").Trim();
        _logger = logger;
    }

    /// <summary>False when the URL or the shared token is missing; sending is skipped, not attempted.</summary>
    public bool Enabled => !string.IsNullOrWhiteSpace(_baseUrl) && !string.IsNullOrWhiteSpace(_internalToken);

    public async Task<EmailDispatchResult> SendAsync(EmailDispatch email, CancellationToken ct = default)
    {
        if (!Enabled)
        {
            _logger.LogWarning("notif-svc is not configured; email to {Recipient} was not sent.", email.To);
            return EmailDispatchResult.Failed("Email delivery is not configured.");
        }

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, $"{_baseUrl}/api/internal/email")
            {
                Content = JsonContent.Create(email, options: JsonOptions),
            };
            request.Headers.Authorization =
                new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", _internalToken);

            using var response = await _http.SendAsync(request, ct);
            if (response.IsSuccessStatusCode)
                return EmailDispatchResult.Queued(await ReadThreadIdAsync(response, ct));

            var detail = await response.Content.ReadAsStringAsync(ct);
            _logger.LogWarning(
                "notif-svc rejected an email to {Recipient}: HTTP {Status} {Detail}.",
                email.To,
                (int)response.StatusCode,
                detail.Length > 300 ? detail[..300] : detail);
            return EmailDispatchResult.Failed("The mail service rejected the message.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "notif-svc email call failed for {Recipient}.", email.To);
            return EmailDispatchResult.Failed("The mail service could not be reached.");
        }
    }

    /// <summary>Takes addresses off an application's thread. False means it did not happen.</summary>
    public async Task<bool> RevokeParticipantsAsync(
        Guid applicationId, IReadOnlyCollection<string> emails, CancellationToken ct = default)
    {
        if (!Enabled)
            return false;

        try
        {
            using var request = new HttpRequestMessage(
                HttpMethod.Post, $"{_baseUrl}/api/internal/email/participants/revoke")
            {
                Content = JsonContent.Create(new { applicationId, emails }, options: JsonOptions),
            };
            request.Headers.Authorization =
                new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", _internalToken);

            using var response = await _http.SendAsync(request, ct);
            if (response.IsSuccessStatusCode)
                return true;

            _logger.LogWarning(
                "notif-svc refused a participant revocation: HTTP {Status}.", (int)response.StatusCode);
            return false;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "notif-svc revocation call failed.");
            return false;
        }
    }

    private static async Task<Guid?> ReadThreadIdAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            var body = await response.Content.ReadFromJsonAsync<QueuedResponse>(JsonOptions, ct);
            return body?.ThreadId;
        }
        catch (JsonException)
        {
            // The message is accepted either way; only the thread link is unknown.
            return null;
        }
    }

    private sealed record QueuedResponse(Guid? ThreadId);
}

/// <summary>One outgoing message. <see cref="IcsContent"/> is attached as text/calendar when present.</summary>
public sealed record EmailDispatch(
    string To,
    string Subject,
    string Html,
    string Text,
    string? IcsFileName = null,
    string? IcsContent = null,
    string? IdempotencyKey = null,
    Guid? ApplicationId = null,
    Guid? CompanyId = null,
    IReadOnlyList<string>? Participants = null,
    IReadOnlyList<string>? Cc = null);

public sealed record EmailDispatchResult(bool Sent, string? Error, Guid? ThreadId = null)
{
    public static EmailDispatchResult Queued(Guid? threadId) => new(true, null, threadId);
    public static EmailDispatchResult Failed(string error) => new(false, error);
}
