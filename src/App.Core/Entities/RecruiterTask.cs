using SharedKernel;

namespace App.Core.Entities;

public enum TaskPriority
{
    Low,
    Normal,
    High,
    Urgent,
}

public enum RecruiterTaskStatus
{
    Todo,
    InProgress,
    Blocked,
    Done,
    Cancelled,
}

public enum TaskVisibility
{
    Personal,
    Team,
}

public class RecruiterTask : Entity
{
    public const int TitleMaxLength = 200;
    public const int DescriptionMaxLength = 2000;

    public Guid JobId { get; private set; }
    public Guid? ApplicationId { get; private set; }
    public Guid? TemplateId { get; private set; }
    public string Title { get; private set; } = "";
    public string? Description { get; private set; }
    public Guid CreatedBy { get; private set; }
    public Guid? AssigneeId { get; private set; }
    public DateTime? DueAtUtc { get; private set; }
    public TaskPriority Priority { get; private set; }
    public RecruiterTaskStatus Status { get; private set; }
    public TaskVisibility Visibility { get; private set; }
    public DateTime? CompletedAt { get; private set; }
    public DateTime? RemindedAtUtc { get; private set; }
    public ICollection<ChecklistItem> Checklist { get; private set; } = new List<ChecklistItem>();

    private RecruiterTask() { }

    public RecruiterTask(
        Guid jobId,
        Guid createdBy,
        string title,
        Guid? applicationId = null,
        Guid? templateId = null,
        string? description = null,
        Guid? assigneeId = null,
        DateTime? dueAtUtc = null,
        TaskPriority priority = TaskPriority.Normal,
        TaskVisibility visibility = TaskVisibility.Team)
    {
        if (jobId == Guid.Empty)
            throw new ArgumentException("JobId is required.", nameof(jobId));
        if (createdBy == Guid.Empty)
            throw new ArgumentException("CreatedBy is required.", nameof(createdBy));
        if (assigneeId == Guid.Empty)
            throw new ArgumentException("AssigneeId cannot be empty.", nameof(assigneeId));

        JobId = jobId;
        CreatedBy = createdBy;
        ApplicationId = applicationId;
        TemplateId = templateId;
        Title = NormalizeTitle(title);
        Description = NormalizeDescription(description);
        AssigneeId = assigneeId;
        DueAtUtc = UtcTime.Normalize(dueAtUtc);
        Priority = priority;
        Visibility = visibility;
        Status = RecruiterTaskStatus.Todo;
    }

    public bool IsOpen => Status is not (RecruiterTaskStatus.Done or RecruiterTaskStatus.Cancelled);

    public bool IsOverdue(DateTime nowUtc) => IsOpen && DueAtUtc is not null && DueAtUtc < nowUtc;

    public void Update(
        string title,
        string? description,
        DateTime? dueAtUtc,
        TaskPriority priority,
        TaskVisibility visibility)
    {
        if (!IsOpen)
            throw new InvalidOperationException("A closed task cannot be updated.");

        Title = NormalizeTitle(title);
        Description = NormalizeDescription(description);
        var due = UtcTime.Normalize(dueAtUtc);
        if (due != DueAtUtc)
        {
            DueAtUtc = due;
            RemindedAtUtc = null;
        }

        Priority = priority;
        Visibility = visibility;
        Touch();
    }

    public void Assign(Guid assigneeId)
    {
        if (assigneeId == Guid.Empty)
            throw new ArgumentException("AssigneeId is required.", nameof(assigneeId));

        AssigneeId = assigneeId;
        Touch();
    }

    public void Unassign()
    {
        AssigneeId = null;
        Touch();
    }

    public void Start()
    {
        if (!IsOpen)
            throw new InvalidOperationException("A closed task cannot be started.");

        Status = RecruiterTaskStatus.InProgress;
        Touch();
    }

    public void Block()
    {
        if (!IsOpen)
            throw new InvalidOperationException("A closed task cannot be blocked.");

        Status = RecruiterTaskStatus.Blocked;
        Touch();
    }

    public void Complete()
    {
        if (!IsOpen)
            throw new InvalidOperationException("A closed task cannot be completed.");

        Status = RecruiterTaskStatus.Done;
        CompletedAt = DateTime.UtcNow;
        Touch();
    }

    public void Reopen()
    {
        if (Status is not (RecruiterTaskStatus.Done or RecruiterTaskStatus.Cancelled))
            throw new InvalidOperationException("Only a closed task can be reopened.");

        Status = RecruiterTaskStatus.Todo;
        CompletedAt = null;
        Touch();
    }

    public void Cancel()
    {
        if (!IsOpen)
            throw new InvalidOperationException("A closed task cannot be cancelled.");

        Status = RecruiterTaskStatus.Cancelled;
        Touch();
    }

    public void MarkReminded()
    {
        RemindedAtUtc ??= DateTime.UtcNow;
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

    private static string? NormalizeDescription(string? description)
    {
        if (string.IsNullOrWhiteSpace(description))
            return null;

        var trimmed = description.Trim();
        if (trimmed.Length > DescriptionMaxLength)
            throw new ArgumentException($"Description cannot exceed {DescriptionMaxLength} characters.", nameof(description));
        return trimmed;
    }
}
