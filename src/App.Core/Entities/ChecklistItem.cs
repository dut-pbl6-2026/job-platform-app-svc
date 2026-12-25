using SharedKernel;

namespace App.Core.Entities;

public class ChecklistItem : Entity
{
    public const int LabelMaxLength = 200;

    public Guid TaskId { get; private set; }
    public RecruiterTask? Task { get; private set; }
    public string Label { get; private set; } = "";
    public bool IsDone { get; private set; }
    public Guid? DoneBy { get; private set; }
    public DateTime? DoneAt { get; private set; }
    public int SortOrder { get; private set; }

    private ChecklistItem() { }

    public ChecklistItem(Guid taskId, string label, int sortOrder = 0)
    {
        if (taskId == Guid.Empty)
            throw new ArgumentException("TaskId is required.", nameof(taskId));
        if (sortOrder < 0)
            throw new ArgumentOutOfRangeException(nameof(sortOrder), "SortOrder must be >= 0.");

        TaskId = taskId;
        Label = NormalizeLabel(label);
        SortOrder = sortOrder;
    }

    public void Toggle(Guid userId)
    {
        if (userId == Guid.Empty)
            throw new ArgumentException("UserId is required.", nameof(userId));

        IsDone = !IsDone;
        DoneBy = IsDone ? userId : null;
        DoneAt = IsDone ? DateTime.UtcNow : null;
        Touch();
    }

    public void Rename(string label)
    {
        Label = NormalizeLabel(label);
        Touch();
    }

    public void Reorder(int sortOrder)
    {
        if (sortOrder < 0)
            throw new ArgumentOutOfRangeException(nameof(sortOrder), "SortOrder must be >= 0.");

        SortOrder = sortOrder;
        Touch();
    }

    private static string NormalizeLabel(string label)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(label);
        var trimmed = label.Trim();
        if (trimmed.Length > LabelMaxLength)
            throw new ArgumentException($"Label cannot exceed {LabelMaxLength} characters.", nameof(label));
        return trimmed;
    }
}
