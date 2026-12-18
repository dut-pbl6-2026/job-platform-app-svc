using System.Globalization;

namespace App.Api.Services;

/// <summary>
/// Formats interview times for the invite and cancellation emails. Candidates read the email in
/// Vietnam, so the time is shown at UTC+7. Vietnam has no daylight saving time, so a fixed offset is
/// exact and does not depend on the tz database in the container image. The .ics stays in UTC.
/// </summary>
public static class InterviewTimeFormatter
{
    private static readonly TimeSpan VietnamOffset = TimeSpan.FromHours(7);

    /// <summary>Returns e.g. "10/12/2026 09:00 (giờ Việt Nam, GMT+7)". An unspecified kind is read as UTC.</summary>
    public static string ForEmail(DateTime startsAtUtc)
    {
        var utc = startsAtUtc.Kind switch
        {
            DateTimeKind.Local => startsAtUtc.ToUniversalTime(),
            DateTimeKind.Unspecified => DateTime.SpecifyKind(startsAtUtc, DateTimeKind.Utc),
            _ => startsAtUtc,
        };

        var vietnam = utc + VietnamOffset;
        return vietnam.ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture) + " (giờ Việt Nam, GMT+7)";
    }
}
