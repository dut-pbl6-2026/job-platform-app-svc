using SharedKernel;

namespace App.Core.Entities;

public enum NoteVisibility
{
    Team,
    Private,
}

public class ApplicationNote : Entity
{
    public const int BodyMaxLength = 4000;
    public const int AuthorNameMaxLength = 200;

    public Guid ApplicationId { get; private set; }
    public Application? Application { get; private set; }
    public Guid AuthorId { get; private set; }
    public string? AuthorName { get; private set; }
    public Guid? ParentNoteId { get; private set; }
    public string Body { get; private set; } = "";
    public NoteVisibility Visibility { get; private set; }
    public DateTime? EditedAt { get; private set; }
    public DateTime? DeletedAt { get; private set; }
    public ICollection<NoteMention> Mentions { get; private set; } = new List<NoteMention>();

    private ApplicationNote() { }

    public ApplicationNote(
        Guid applicationId,
        Guid authorId,
        string body,
        NoteVisibility visibility = NoteVisibility.Team,
        Guid? parentNoteId = null,
        string? authorName = null)
    {
        if (applicationId == Guid.Empty)
            throw new ArgumentException("ApplicationId is required.", nameof(applicationId));
        if (authorId == Guid.Empty)
            throw new ArgumentException("AuthorId is required.", nameof(authorId));
        if (parentNoteId == Guid.Empty)
            throw new ArgumentException("ParentNoteId cannot be empty.", nameof(parentNoteId));

        ApplicationId = applicationId;
        AuthorId = authorId;
        Body = NormalizeBody(body);
        Visibility = visibility;
        ParentNoteId = parentNoteId;
        AuthorName = NormalizeAuthorName(authorName);
    }

    public bool IsDeleted => DeletedAt is not null;

    public void Edit(string body)
    {
        if (IsDeleted)
            throw new InvalidOperationException("A deleted note cannot be edited.");

        Body = NormalizeBody(body);
        EditedAt = DateTime.UtcNow;
        Touch();
    }

    public void SoftDelete()
    {
        if (IsDeleted)
            return;

        DeletedAt = DateTime.UtcNow;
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

    private static string? NormalizeAuthorName(string? authorName)
    {
        if (string.IsNullOrWhiteSpace(authorName))
            return null;

        var trimmed = authorName.Trim();
        return trimmed.Length <= AuthorNameMaxLength ? trimmed : trimmed[..AuthorNameMaxLength];
    }
}
