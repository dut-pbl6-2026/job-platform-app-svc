using SharedKernel;

namespace App.Core.Entities;

public enum HiringTeamRole
{
    Owner,
    Reviewer,
    Observer,
}

public class HiringTeam : Entity
{
    public const int NameMaxLength = 100;

    public Guid JobId { get; private set; }
    public Guid CompanyId { get; private set; }
    public string Name { get; private set; } = "";
    public Guid CreatedBy { get; private set; }
    public ICollection<HiringTeamMember> Members { get; private set; } = new List<HiringTeamMember>();

    private HiringTeam() { }

    public HiringTeam(Guid jobId, Guid companyId, string name, Guid createdBy)
    {
        if (jobId == Guid.Empty)
            throw new ArgumentException("JobId is required.", nameof(jobId));
        if (companyId == Guid.Empty)
            throw new ArgumentException("CompanyId is required.", nameof(companyId));
        if (createdBy == Guid.Empty)
            throw new ArgumentException("CreatedBy is required.", nameof(createdBy));

        JobId = jobId;
        CompanyId = companyId;
        Name = NormalizeName(name);
        CreatedBy = createdBy;
    }

    public void Rename(string name)
    {
        Name = NormalizeName(name);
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
