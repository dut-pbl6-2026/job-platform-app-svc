using System.Net;
using System.Text.RegularExpressions;

namespace App.Api.Services;

/// <summary>
/// Minimal HTML policy for recruiter-authored rich text (email bodies, docs): strips active content
/// (scripts, frames, forms, media, event handlers, javascript:/data: URLs, inline styles) before the
/// HTML is stored or handed to notif-svc. The web editor only produces a small tag set and sanitizes
/// again on render; this is defence in depth, not a full sanitizer.
/// </summary>
public static class RichTextHtmlSanitizer
{
    private static readonly Regex CommentRegex = new(@"<!--.*?-->", RegexOptions.Singleline | RegexOptions.Compiled);

    private static readonly Regex DangerousBlockRegex =
        new(@"<\s*(script|style|iframe|object|embed|form|meta|link|base|template|noscript)\b[^>]*>.*?<\s*/\s*\1\s*>",
            RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);

    private static readonly Regex DangerousTagRegex =
        new(@"<\s*/?\s*(script|style|iframe|object|embed|form|meta|link|base|template|noscript|input|button|textarea|select|svg|math|img|picture|source|video|audio)\b[^>]*>",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex EventHandlerRegex =
        new(@"\s+on[a-z]+\s*=\s*(?:""[^""]*""|'[^']*'|[^\s>]+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex DangerousUrlRegex =
        new(@"(href|src)\s*=\s*(?:""\s*|'\s*)?(?:javascript|data|vbscript|file)\s*:[^""'\s>]*",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex StyleAttributeRegex =
        new(@"\s+style\s*=\s*(?:""[^""]*""|'[^']*'|[^\s>]+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex TagRegex = new(@"<[^>]+>", RegexOptions.Compiled);
    private static readonly Regex WhitespaceRegex = new(@"\s+", RegexOptions.Compiled);

    public static string Sanitize(string? html)
    {
        if (string.IsNullOrWhiteSpace(html))
            return "";

        var value = CommentRegex.Replace(html, "");
        value = DangerousBlockRegex.Replace(value, "");
        value = DangerousTagRegex.Replace(value, "");
        value = EventHandlerRegex.Replace(value, "");
        value = DangerousUrlRegex.Replace(value, "$1=\"#\"");
        value = StyleAttributeRegex.Replace(value, "");
        return value.Trim();
    }

    public static bool HasText(string? html)
    {
        if (string.IsNullOrWhiteSpace(html))
            return false;
        var text = WebUtility.HtmlDecode(TagRegex.Replace(html, " ")).Replace('\u00a0', ' ');
        return !string.IsNullOrWhiteSpace(WhitespaceRegex.Replace(text, " "));
    }
}
