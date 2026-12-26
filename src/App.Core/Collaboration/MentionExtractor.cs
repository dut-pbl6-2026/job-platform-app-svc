using System.Text.RegularExpressions;

namespace App.Core.Collaboration;

public static partial class MentionExtractor
{
    [GeneratedRegex(
        @"@\[[^\]\r\n]{1,100}\]\((?<id>[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12})\)",
        RegexOptions.CultureInvariant)]
    private static partial Regex MentionToken();

    public static IReadOnlyList<Guid> Extract(string? body)
    {
        if (string.IsNullOrWhiteSpace(body))
            return [];

        return MentionToken()
            .Matches(body)
            .Select(match => Guid.Parse(match.Groups["id"].Value))
            .Distinct()
            .ToArray();
    }
}
