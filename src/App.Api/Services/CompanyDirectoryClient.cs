using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using App.Core.DTOs;

namespace App.Api.Services;

/// <summary>
/// The recruiters of a company, from auth-svc:
/// GET {AUTH_SERVICE_URL}/api/internal/companies/{id}/members with the AUTH_INTERNAL_TOKEN_FOR_APP token.
/// </summary>
public class CompanyDirectoryClient
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly HttpClient _http;
    private readonly string _baseUrl;
    private readonly string _internalToken;
    private readonly ILogger<CompanyDirectoryClient> _logger;

    public CompanyDirectoryClient(HttpClient http, IConfiguration configuration, ILogger<CompanyDirectoryClient> logger)
    {
        _http = http;
        _baseUrl = (configuration["AUTH_SERVICE_URL"] ?? "").Trim().TrimEnd('/');
        _internalToken = (configuration["AUTH_INTERNAL_TOKEN_FOR_APP"] ?? "").Trim();
        _logger = logger;
    }

    /// <summary>Null when the directory cannot be read: callers must then refuse the request.</summary>
    public async Task<IReadOnlyList<CompanyMemberDto>?> GetMembersAsync(Guid companyId, CancellationToken ct = default)
    {
        if (_baseUrl.Length == 0 || _internalToken.Length == 0)
        {
            _logger.LogError("AUTH_SERVICE_URL or AUTH_INTERNAL_TOKEN_FOR_APP is not configured.");
            return null;
        }

        try
        {
            using var request = new HttpRequestMessage(
                HttpMethod.Get, $"{_baseUrl}/api/internal/companies/{companyId}/members");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _internalToken);

            using var response = await _http.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning(
                    "Company directory HTTP {Status} for CompanyId={CompanyId}.", (int)response.StatusCode, companyId);
                return null;
            }

            var payload = await response.Content.ReadFromJsonAsync<DirectoryResponse>(JsonOptions, ct);
            return payload?.Items;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "Company directory lookup failed for CompanyId={CompanyId}.", companyId);
            return null;
        }
    }

    private sealed record DirectoryResponse(IReadOnlyList<CompanyMemberDto>? Items);
}
