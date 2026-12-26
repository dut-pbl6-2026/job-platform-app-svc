using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using App.Api.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace App.Tests;

/// <summary>Fake auth-svc company directory behind the real <see cref="CompanyDirectoryClient"/>.</summary>
public sealed class FakeCompanyDirectory : HttpMessageHandler
{
    public const string Token = "test-directory-token";

    private readonly ConcurrentDictionary<Guid, byte> _members = new();

    public bool Down { get; set; }
    public string? LastPath { get; private set; }
    public string? LastAuthorization { get; private set; }

    public void Add(params Guid[] userIds)
    {
        foreach (var userId in userIds)
            _members[userId] = 0;
    }

    /// <summary>Matches the X-User-Email the tests send, as the two come from one account.</summary>
    public static string EmailOf(Guid userId) => $"{userId}@example.test";

    public CompanyDirectoryClient CreateClient() => new(
        new HttpClient(this),
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["AUTH_SERVICE_URL"] = "http://auth.test",
            ["AUTH_INTERNAL_TOKEN_FOR_APP"] = Token,
        }).Build(),
        NullLogger<CompanyDirectoryClient>.Instance);

    protected override Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request, CancellationToken cancellationToken)
    {
        LastPath = request.RequestUri!.AbsolutePath;
        LastAuthorization = request.Headers.Authorization?.ToString();
        if (Down)
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));

        var items = _members.Keys.Select(id => new { userId = id, fullName = "Member " + id, email = EmailOf(id) });
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(JsonSerializer.Serialize(new { items }), Encoding.UTF8, "application/json"),
        });
    }
}

/// <summary>Fake notif-svc: keeps every payload and answers 202 with <see cref="ThreadId"/>.</summary>
public sealed class FakeNotif : HttpMessageHandler
{
    public Guid ThreadId { get; } = Guid.NewGuid();
    public ConcurrentQueue<JsonElement> Sent { get; } = new();
    public ConcurrentQueue<JsonElement> Revoked { get; } = new();
    public bool RevocationFails { get; set; }

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = await request.Content!.ReadAsStringAsync(cancellationToken);
        var payload = JsonDocument.Parse(body).RootElement.Clone();
        if (request.RequestUri!.AbsolutePath.EndsWith("/participants/revoke", StringComparison.Ordinal))
        {
            if (RevocationFails)
                return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            Revoked.Enqueue(payload);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"removed\":1}", Encoding.UTF8, "application/json"),
            };
        }

        Sent.Enqueue(payload);
        return new HttpResponseMessage(HttpStatusCode.Accepted)
        {
            Content = new StringContent(
                $"{{\"threadId\":\"{ThreadId}\",\"queued\":true}}", Encoding.UTF8, "application/json"),
        };
    }
}
