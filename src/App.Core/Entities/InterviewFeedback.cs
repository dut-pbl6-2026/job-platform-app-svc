using SharedKernel;

namespace App.Core.Entities;

public enum HiringRecommendation
{
    StrongNo,
    No,
    Yes,
    StrongYes,
}

public sealed record CompetencyScore(string Name, int Score);

/// <summary>One interviewer's scorecard for an interview (SRS INTV-04). Never shown to the candidate.</summary>
public class InterviewFeedback : Entity
{
    public const int NotesMaxLength = 4000;
    public const int AuthorNameMaxLength = 200;
    public const int CompetencyNameMaxLength = 100;
    public const int MaxCompetencies = 20;
    public const int MinScore = 1;
    public const int MaxScore = 5;

    public Guid InterviewId { get; private set; }
    public Interview? Interview { get; private set; }
    public Guid AuthorId { get; private set; }
    public string? AuthorName { get; private set; }
    public IReadOnlyList<CompetencyScore> Competencies { get; private set; } = [];
    public string? Notes { get; private set; }
    public HiringRecommendation Recommendation { get; private set; }

    private InterviewFeedback() { }

    public InterviewFeedback(
        Guid interviewId,
        Guid authorId,
        string? authorName,
        IReadOnlyList<CompetencyScore> competencies,
        string? notes,
        HiringRecommendation recommendation)
    {
        if (interviewId == Guid.Empty)
            throw new ArgumentException("InterviewId is required.", nameof(interviewId));
        if (authorId == Guid.Empty)
            throw new ArgumentException("AuthorId is required.", nameof(authorId));

        InterviewId = interviewId;
        AuthorId = authorId;
        AuthorName = authorName is null || authorName.Length <= AuthorNameMaxLength
            ? authorName
            : authorName[..AuthorNameMaxLength];
        Set(competencies, notes, recommendation);
    }

    public void Revise(
        IReadOnlyList<CompetencyScore> competencies,
        string? notes,
        HiringRecommendation recommendation)
    {
        Set(competencies, notes, recommendation);
        Touch();
    }

    private void Set(
        IReadOnlyList<CompetencyScore> competencies,
        string? notes,
        HiringRecommendation recommendation)
    {
        if (competencies.Count is 0 or > MaxCompetencies)
            throw new ArgumentException($"Between 1 and {MaxCompetencies} competencies are required.");

        var normalized = new List<CompetencyScore>(competencies.Count);
        foreach (var competency in competencies)
        {
            var name = competency.Name?.Trim();
            if (string.IsNullOrEmpty(name) || name.Length > CompetencyNameMaxLength)
                throw new ArgumentException($"Each competency needs a name of at most {CompetencyNameMaxLength} characters.");
            if (competency.Score is < MinScore or > MaxScore)
                throw new ArgumentException($"Each score must be between {MinScore} and {MaxScore}.");
            if (normalized.Any(existing => existing.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
                throw new ArgumentException($"Competency '{name}' is listed twice.");

            normalized.Add(new CompetencyScore(name, competency.Score));
        }

        var trimmedNotes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim();
        if (trimmedNotes?.Length > NotesMaxLength)
            throw new ArgumentException($"Notes cannot exceed {NotesMaxLength} characters.");

        Competencies = normalized;
        Notes = trimmedNotes;
        Recommendation = recommendation;
    }
}
