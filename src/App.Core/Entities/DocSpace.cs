using SharedKernel;

namespace App.Core.Entities;

/// <summary>A recruiter wiki space of one company (Confluence-style: a space groups a page tree).</summary>
public class DocSpace : Entity
{
    public const int NameMaxLength = 120;
    public const int DescriptionMaxLength = 500;

    public Guid CompanyId { get; private set; }
    public string Name { get; private set; } = "";
    public string? Description { get; private set; }
    public Guid CreatedBy { get; private set; }
    public string? CreatedByName { get; private set; }

    private DocSpace() { }

    public DocSpace(Guid companyId, string name, string? description, Guid createdBy, string? createdByName)
    {
        if (companyId == Guid.Empty)
            throw new ArgumentException("CompanyId is required.", nameof(companyId));
        if (createdBy == Guid.Empty)
            throw new ArgumentException("CreatedBy is required.", nameof(createdBy));

        CompanyId = companyId;
        Name = NormalizeName(name);
        Description = NormalizeDescription(description);
        CreatedBy = createdBy;
        CreatedByName = NormalizeAuthor(createdByName);
    }

    public void Update(string name, string? description)
    {
        Name = NormalizeName(name);
        Description = NormalizeDescription(description);
        Touch();
    }

    private static string NormalizeName(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var trimmed = name.Trim();
        if (trimmed.Length > NameMaxLength)
            throw new ArgumentException($"Name cannot exceed {NameMaxLength} characters.", nameof(name));
        return trimmed;
    }

    private static string? NormalizeDescription(string? description)
    {
        if (string.IsNullOrWhiteSpace(description))
            return null;
        var trimmed = description.Trim();
        if (trimmed.Length > DescriptionMaxLength)
            throw new ArgumentException($"Description cannot exceed {DescriptionMaxLength} characters.", nameof(description));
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
