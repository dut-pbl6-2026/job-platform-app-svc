using SharedKernel;

namespace App.Core.Entities;

public enum PipelineStageKind
{
    Active,
    Hired,
    Rejected,
}

public class PipelineStage : Entity
{
    public const int NameMaxLength = 100;

    public Guid JobId { get; private set; }
    public string Name { get; private set; } = "";
    public int SortOrder { get; private set; }
    public PipelineStageKind Kind { get; private set; }
    public Guid CreatedBy { get; private set; }

    private PipelineStage() { }

    public PipelineStage(Guid jobId, string name, int sortOrder, PipelineStageKind kind, Guid createdBy)
    {
        if (jobId == Guid.Empty)
            throw new ArgumentException("JobId is required.", nameof(jobId));
        if (createdBy == Guid.Empty)
            throw new ArgumentException("CreatedBy is required.", nameof(createdBy));
        if (sortOrder < 0)
            throw new ArgumentOutOfRangeException(nameof(sortOrder), "SortOrder must be >= 0.");

        JobId = jobId;
        Name = NormalizeName(name);
        SortOrder = sortOrder;
        Kind = kind;
        CreatedBy = createdBy;
    }

    public void Rename(string name)
    {
        Name = NormalizeName(name);
        Touch();
    }

    public void Reorder(int sortOrder)
    {
        if (sortOrder < 0)
            throw new ArgumentOutOfRangeException(nameof(sortOrder), "SortOrder must be >= 0.");

        SortOrder = sortOrder;
        Touch();
    }

    public void ChangeKind(PipelineStageKind kind)
    {
        Kind = kind;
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
