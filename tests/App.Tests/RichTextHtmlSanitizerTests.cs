using App.Api.Services;
using Xunit;

namespace App.Tests;

/// <summary>Allowlist sanitizer used for docs, comments, notes, templates and email bodies.</summary>
public class RichTextHtmlSanitizerTests
{
    [Fact]
    public void Sanitize_KeepsEditorFormatting_AndAddsSafeLinkAttributes()
    {
        var html = RichTextHtmlSanitizer.Sanitize(
            "<h2>Title</h2><p>Hello <strong>bold</strong> <em>italic</em> <u>under</u> <s>strike</s></p>" +
            "<ul><li>one</li></ul><ol><li>two</li></ol><blockquote>quote</blockquote>" +
            "<pre><code>code</code></pre><hr>" +
            "<p><a href=\"https://vialo.vn/jobs\">good</a> <a href=\"mailto:hr@example.test\">mail</a></p>" +
            "<p>@[Nhà tuyển dụng Thu Hà](00000000-0000-4000-8000-000000000001)</p>");

        Assert.Contains("<h2>Title</h2>", html);
        Assert.Contains("<strong>bold</strong>", html);
        Assert.Contains("<em>italic</em>", html);
        Assert.Contains("<u>under</u>", html);
        Assert.Contains("<s>strike</s>", html);
        Assert.Contains("<ul><li>one</li></ul>", html);
        Assert.Contains("<ol><li>two</li></ol>", html);
        Assert.Contains("<blockquote>quote</blockquote>", html);
        Assert.Contains("<pre><code>code</code></pre>", html);
        Assert.Contains("<hr>", html);
        Assert.Contains("<a href=\"https://vialo.vn/jobs\" rel=\"noopener noreferrer\" target=\"_blank\">good</a>", html);
        Assert.Contains("<a href=\"mailto:hr@example.test\" rel=\"noopener noreferrer\" target=\"_blank\">mail</a>", html);
        Assert.Contains("@[Nhà tuyển dụng Thu Hà](00000000-0000-4000-8000-000000000001)", html);
    }

    [Theory]
    [InlineData("<script>alert(1)</script><p>ok</p>", "<p>ok</p>")]
    [InlineData("<p/onmouseover=\"window.__xss=7\">hover</p>", "<p>hover</p>")]
    [InlineData("<details open ontoggle=\"window.__xss=1\"><summary>s</summary>x</details>", "sx")]
    [InlineData("<a href=\"java&#x73;cript:window.__xss=4\">click</a>", "click")]
    [InlineData("<a href=\"  JaVaScRiPt:alert(1)\">click</a>", "click")]
    [InlineData("<img src=x onerror=\"alert(1)\"><p>after</p>", "<p>after</p>")]
    [InlineData("<svg><script>alert(1)</script><circle/></svg><p>after</p>", "<p>after</p>")]
    [InlineData("<p style=\"color:red\" class=\"x\" onclick=\"alert(1)\">styled</p>", "<p>styled</p>")]
    public void Sanitize_DropsActiveContent_AttributesAndUnknownTags(string input, string expected)
    {
        var html = RichTextHtmlSanitizer.Sanitize(input);
        Assert.Equal(expected, html);
    }

    [Fact]
    public void Sanitize_HandlesUnclosedDangerousBlocksAndStrayBrackets()
    {
        Assert.Equal("", RichTextHtmlSanitizer.Sanitize("<script>alert(1)"));
        Assert.Equal("", RichTextHtmlSanitizer.Sanitize("<style>body{color:red}</style>"));
        var html = RichTextHtmlSanitizer.Sanitize("<p>a < b and 3 > 2</p><!-- hidden --><p>x</p>");
        Assert.Equal("<p>a &lt; b and 3 > 2</p><p>x</p>", html);
    }

    [Fact]
    public void HasText_IgnoresMarkupAndWhitespace()
    {
        Assert.True(RichTextHtmlSanitizer.HasText("<p>Hello <strong>world</strong></p>"));
        Assert.False(RichTextHtmlSanitizer.HasText("<p> &nbsp; </p>"));
        Assert.False(RichTextHtmlSanitizer.HasText("<script>only script</script>"));
        Assert.False(RichTextHtmlSanitizer.HasText("   "));
    }

    [Fact]
    public void ToPlainText_DecodesEntitiesAndCollapsesWhitespace()
    {
        Assert.Equal("Hello world", RichTextHtmlSanitizer.ToPlainText("<p>Hello&nbsp;<strong>world</strong></p>"));
        Assert.Equal("a < b", RichTextHtmlSanitizer.ToPlainText("<p>a &lt; b</p>"));
    }
}
