using SharedKernel;

namespace App.Core.Entities;

/// <summary>
/// One page of a recruiter wiki space. Pages form a tree through <see cref="ParentId"/> and are ordered
/// among their siblings by <see cref="SortOrder"/>. The HTML body is sanitized before it is stored.
/// </summary>
public class DocPage : Entity
{
    public const int TitleMaxLength = 200;
    public const int BodyMaxLength = 200_000;

    public Guid CompanyId { get; private set; }
    public Guid SpaceId { get; private set; }
    public Guid? ParentId { get; private set; }
    public string Title { get; private set; } = "";
    public string BodyHtml { get; private set; } = "";
    public int SortOrder { get; private set; }
    public Guid CreatedBy { get; private set; }
    public string? CreatedByName { get; private set; }
    public Guid UpdatedBy { get; private set; }
    public string? UpdatedByName { get; private set; }

    private DocPage() { }

    public DocPage(
        Guid companyId,
        Guid spaceId,
        Guid? parentId,
        string title,
        string? bodyHtml,
        int sortOrder,
        Guid createdBy,
        string? createdByName)
    {
        if (companyId == Guid.Empty)
            throw new ArgumentException("CompanyId is required.", nameof(companyId));
        if (spaceId == Guid.Empty)
            throw new ArgumentException("SpaceId is required.", nameof(spaceId));
        if (parentId == Guid.Empty)
            throw new ArgumentException("ParentId cannot be empty.", nameof(parentId));
        if (createdBy == Guid.Empty)
            throw new ArgumentException("CreatedBy is required.", nameof(createdBy));
        if (sortOrder < 0)
            throw new ArgumentOutOfRangeException(nameof(sortOrder), "SortOrder must be >= 0.");

        CompanyId = companyId;
        SpaceId = spaceId;
        ParentId = parentId;
        Title = NormalizeTitle(title);
        BodyHtml = NormalizeBody(bodyHtml);
        SortOrder = sortOrder;
        CreatedBy = createdBy;
        CreatedByName = NormalizeAuthor(createdByName);
        UpdatedBy = createdBy;
        UpdatedByName = CreatedByName;
    }

    public void Update(string title, string? bodyHtml, Guid updatedBy, string? updatedByName)
    {
        if (updatedBy == Guid.Empty)
            throw new ArgumentException("UpdatedBy is required.", nameof(updatedBy));

        Title = NormalizeTitle(title);
        BodyHtml = NormalizeBody(bodyHtml);
        UpdatedBy = updatedBy;
        UpdatedByName = NormalizeAuthor(updatedByName);
        Touch();
    }

    public void Move(Guid spaceId, Guid? parentId, int sortOrder, Guid updatedBy, string? updatedByName)
    {
        if (spaceId == Guid.Empty)
            throw new ArgumentException("SpaceId is required.", nameof(spaceId));
        if (parentId == Guid.Empty)
            throw new ArgumentException("ParentId cannot be empty.", nameof(parentId));
        if (sortOrder < 0)
            throw new ArgumentOutOfRangeException(nameof(sortOrder), "SortOrder must be >= 0.");
        if (updatedBy == Guid.Empty)
            throw new ArgumentException("UpdatedBy is required.", nameof(updatedBy));

        SpaceId = spaceId;
        ParentId = parentId;
        SortOrder = sortOrder;
        UpdatedBy = updatedBy;
        UpdatedByName = NormalizeAuthor(updatedByName);
        Touch();
    }

    public void Reorder(int sortOrder)
    {
        if (sortOrder < 0)
            throw new ArgumentOutOfRangeException(nameof(sortOrder), "SortOrder must be >= 0.");
        if (SortOrder == sortOrder)
            return;

        SortOrder = sortOrder;
        Touch();
    }

    private static string NormalizeTitle(string title)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        var trimmed = title.Trim();
        if (trimmed.Length > TitleMaxLength)
            throw new ArgumentException($"Title cannot exceed {TitleMaxLength} characters.", nameof(title));
        return trimmed;
    }

    private static string NormalizeBody(string? bodyHtml)
    {
        var trimmed = bodyHtml?.Trim() ?? "";
        if (trimmed.Length > BodyMaxLength)
            throw new ArgumentException($"Body cannot exceed {BodyMaxLength} characters.", nameof(bodyHtml));
        return trimmed;
    }

    private static string? NormalizeAuthor(string? authorName)
    {
        if (string.IsNullOrWhiteSpace(authorName))
            return null;
        var trimmed = authorName.Trim();
        return trimmed.Length <= 200 ? trimmed : trimmed[..200];
    }
}
