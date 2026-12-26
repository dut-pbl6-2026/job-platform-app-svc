namespace App.Core;

public static class UtcTime
{
    /// <summary>
    /// PostgreSQL <c>timestamptz</c> accepts only UTC and keeps microseconds. A value without a zone is
    /// read as UTC; truncating here keeps an incoming value comparable with the stored one.
    /// </summary>
    public static DateTime Normalize(DateTime value)
    {
        var utc = value.Kind switch
        {
            DateTimeKind.Utc => value,
            DateTimeKind.Local => value.ToUniversalTime(),
            _ => DateTime.SpecifyKind(value, DateTimeKind.Utc),
        };
        return new DateTime(utc.Ticks - utc.Ticks % TimeSpan.TicksPerMicrosecond, DateTimeKind.Utc);
    }

    public static DateTime? Normalize(DateTime? value) => value is null ? null : Normalize(value.Value);
}
