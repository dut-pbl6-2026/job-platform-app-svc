using SharedKernel;

namespace App.Core.Entities;

public class NoteMention : Entity
{
    public Guid NoteId { get; private set; }
    public ApplicationNote? Note { get; private set; }
    public Guid MentionedUserId { get; private set; }
    public DateTime? NotifiedAt { get; private set; }

    private NoteMention() { }

    public NoteMention(Guid noteId, Guid mentionedUserId)
    {
        if (noteId == Guid.Empty)
            throw new ArgumentException("NoteId is required.", nameof(noteId));
        if (mentionedUserId == Guid.Empty)
            throw new ArgumentException("MentionedUserId is required.", nameof(mentionedUserId));

        NoteId = noteId;
        MentionedUserId = mentionedUserId;
    }

    public void MarkNotified()
    {
        NotifiedAt ??= DateTime.UtcNow;
        Touch();
    }
}
