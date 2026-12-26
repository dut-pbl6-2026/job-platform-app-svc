using System.Security.Cryptography;
using System.Text;

namespace App.Api.Endpoints;

/// <summary>The client's <c>Idempotency-Key</c> header, scoped so one user's key never matches another's.</summary>
internal static class IdempotencyKeys
{
    public const string HeaderName = "Idempotency-Key";
    private const int MaxLength = 200;

    /// <summary>Key is null when the header is absent.</summary>
    public static (IResult? Invalid, string? Key) FromHeader(HttpContext ctx, params object[] scope)
    {
        var header = ctx.Request.Headers[HeaderName].ToString().Trim();
        if (header.Length == 0)
            return (null, null);
        if (header.Length > MaxLength)
        {
            return (Results.BadRequest(new { message = $"{HeaderName} cannot exceed {MaxLength} characters." }), null);
        }

        var material = string.Join('\n', scope.Append(header));
        return (null, Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(material))));
    }
}
