using SharedKernel;

namespace App.Core.Entities;

public class StageChecklistTemplate : Entity
{
    public const int NameMaxLength = 100;

    public Guid JobId { get; private set; }
    public Guid? StageId { get; private set; }
    public string Name { get; private set; } = "";
    public Guid CreatedBy { get; private set; }
    public ICollection<StageChecklistTemplateItem> Items { get; private set; } = new List<StageChecklistTemplateItem>();

    private StageChecklistTemplate() { }

    public StageChecklistTemplate(Guid jobId, Guid? stageId, string name, Guid createdBy)
    {
        if (jobId == Guid.Empty)
            throw new ArgumentException("JobId is required.", nameof(jobId));
        if (createdBy == Guid.Empty)
            throw new ArgumentException("CreatedBy is required.", nameof(createdBy));

        JobId = jobId;
        StageId = stageId;
        Name = NormalizeName(name);
        CreatedBy = createdBy;
    }

    public void Rename(string name)
    {
        Name = NormalizeName(name);
        Touch();
    }

    /// <summary>A template without a stage is applied by hand only.</summary>
    public void AssignStage(Guid? stageId)
    {
        StageId = stageId;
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
}

public class StageChecklistTemplateItem : Entity
{
    public const int LabelMaxLength = 200;
    public const int MaxDueOffsetDays = 365;

    public Guid TemplateId { get; private set; }
    public StageChecklistTemplate? Template { get; private set; }
    public string Label { get; private set; } = "";
    public bool CreatesTask { get; private set; }
    public int? DueOffsetDays { get; private set; }
    public int SortOrder { get; private set; }

    private StageChecklistTemplateItem() { }

    public StageChecklistTemplateItem(
        Guid templateId,
        string label,
        bool createsTask,
        int? dueOffsetDays,
        int sortOrder)
    {
        if (templateId == Guid.Empty)
            throw new ArgumentException("TemplateId is required.", nameof(templateId));

        TemplateId = templateId;
        Label = NormalizeLabel(label);
        CreatesTask = createsTask;
        DueOffsetDays = NormalizeOffset(dueOffsetDays);
        SortOrder = sortOrder >= 0 ? sortOrder : throw new ArgumentOutOfRangeException(nameof(sortOrder));
    }

    public void Update(string label, bool createsTask, int? dueOffsetDays)
    {
        Label = NormalizeLabel(label);
        CreatesTask = createsTask;
        DueOffsetDays = NormalizeOffset(dueOffsetDays);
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

    private static int? NormalizeOffset(int? dueOffsetDays)
    {
        if (dueOffsetDays is null)
            return null;

        return dueOffsetDays.Value is >= 0 and <= MaxDueOffsetDays
            ? dueOffsetDays
            : throw new ArgumentOutOfRangeException(
                nameof(dueOffsetDays), $"Due offset must be between 0 and {MaxDueOffsetDays} days.");
    }
}
