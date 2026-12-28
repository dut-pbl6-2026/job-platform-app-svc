using SharedKernel;

namespace App.Core.Entities;

/// <summary>
/// A comment on a wiki page. A top-level comment without an anchor is a page comment; one with
/// <see cref="AnchorText"/> is anchored to a quoted passage (inline comment). Replies carry
/// <see cref="ParentId"/> and never an anchor of their own (they share the root's anchor).
/// </summary>
public class DocComment : Entity
{
    public const int BodyMaxLength = 8000;
    public const int AnchorTextMaxLength = 500;
    public const int AuthorNameMaxLength = 200;

    public Guid CompanyId { get; private set; }
    public Guid PageId { get; private set; }
    public Guid? ParentId { get; private set; }
    public Guid AuthorId { get; private set; }
    public string? AuthorName { get; private set; }
    public string Body { get; private set; } = "";
    public string? AnchorText { get; private set; }
    public int? AnchorStart { get; private set; }
    public int? AnchorEnd { get; private set; }
    public DateTime? EditedAt { get; private set; }

    private DocComment() { }

    public DocComment(
        Guid companyId,
        Guid pageId,
        Guid? parentId,
        Guid authorId,
        string? authorName,
        string body,
        string? anchorText = null,
        int? anchorStart = null,
        int? anchorEnd = null)
    {
        if (companyId == Guid.Empty)
            throw new ArgumentException("CompanyId is required.", nameof(companyId));
        if (pageId == Guid.Empty)
            throw new ArgumentException("PageId is required.", nameof(pageId));
        if (parentId == Guid.Empty)
            throw new ArgumentException("ParentId cannot be empty.", nameof(parentId));
        if (authorId == Guid.Empty)
            throw new ArgumentException("AuthorId is required.", nameof(authorId));

        CompanyId = companyId;
        PageId = pageId;
        ParentId = parentId;
        AuthorId = authorId;
        AuthorName = NormalizeAuthor(authorName);
        Body = NormalizeBody(body);

        if (parentId is not null)
        {
            // Replies share the root comment's anchor; they never carry their own.
            return;
        }

        AnchorText = NormalizeAnchorText(anchorText);
        if (AnchorText is not null)
        {
            if (anchorStart is null || anchorEnd is null || anchorStart < 0 || anchorEnd <= anchorStart)
                throw new ArgumentException("An inline comment needs a valid anchor range.", nameof(anchorStart));
            AnchorStart = anchorStart;
            AnchorEnd = anchorEnd;
        }
    }

    public void Edit(string body)
    {
        Body = NormalizeBody(body);
        EditedAt = DateTime.UtcNow;
        Touch();
    }

    private static string NormalizeBody(string body)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(body);
        var trimmed = body.Trim();
        if (trimmed.Length > BodyMaxLength)
            throw new ArgumentException($"Body cannot exceed {BodyMaxLength} characters.", nameof(body));
        return trimmed;
    }

    private static string? NormalizeAnchorText(string? anchorText)
    {
        if (string.IsNullOrWhiteSpace(anchorText))
            return null;
        var trimmed = anchorText.Trim();
        if (trimmed.Length > AnchorTextMaxLength)
            throw new ArgumentException($"Anchor text cannot exceed {AnchorTextMaxLength} characters.", nameof(anchorText));
        return trimmed;
    }

    private static string? NormalizeAuthor(string? authorName)
    {
        if (string.IsNullOrWhiteSpace(authorName))
            return null;
        var trimmed = authorName.Trim();
        return trimmed.Length <= AuthorNameMaxLength ? trimmed : trimmed[..AuthorNameMaxLength];
    }
}
