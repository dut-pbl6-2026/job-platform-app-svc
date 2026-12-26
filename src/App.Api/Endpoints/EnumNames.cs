namespace App.Api.Endpoints;

internal static class EnumNames
{
    /// <summary>Names only: <see cref="Enum.TryParse{T}(string, bool, out T)"/> also accepts numbers.</summary>
    public static bool TryParse<T>(string? value, out T parsed) where T : struct, Enum
    {
        parsed = default;
        return Enum.GetNames<T>().Contains(value, StringComparer.OrdinalIgnoreCase)
               && Enum.TryParse(value, ignoreCase: true, out parsed);
    }
}
