using System.Text.Json;
using System.Text.Json.Serialization;
using App.Core.Entities;

namespace App.Core.DTOs;

public record ApplyJobRequest(Guid JobId, string? CoverLetter);

/// <summary>
/// Detail view for the applicant who submitted the application. Never includes recruiter notes, the match
/// score or its status: scoring is visible to recruiters only.
/// </summary>
public record ApplicantApplicationDetailDto(
    Guid Id,
    Guid JobId,
    Guid ApplicantId,
    string? CoverLetter,
    string CvUrl,
    string Status,
    DateTime CreatedAt,
    DateTime UpdatedAt,
    IReadOnlyList<StatusHistoryDto> StatusHistory,
    IReadOnlyList<string>? NextAllowedStatuses = null,
    string? JobTitle = null,
    string? CompanyName = null,
    string? Location = null
);

/// <summary>
/// Detail view for recruiters and admins: the applicant view plus internal recruiter notes and, when the
/// background worker has finished, the whole ai-svc report that produced the score.
/// </summary>
public record RecruiterApplicationDetailDto(
    Guid Id,
    Guid JobId,
    Guid ApplicantId,
    string? CoverLetter,
    string CvUrl,
    string Status,
    string? RecruiterNotes,
    double? Score,
    string? ScoreStatus,
    DateTime CreatedAt,
    DateTime UpdatedAt,
    IReadOnlyList<StatusHistoryDto> StatusHistory,
    IReadOnlyList<string>? NextAllowedStatuses = null,
    JsonElement? ScoreDetail = null,
    string? ApplicantName = null,
    string? ApplicantEmail = null,
    Guid? PipelineStageId = null,
    string? JobTitle = null,
    string? CompanyName = null,
    string? Location = null
);

/// <summary>
/// Candidate's row in "my applications". <c>JobTitle</c>, <c>CompanyName</c> and <c>Location</c> are the
/// job as it was when the application was submitted; null for older applications not yet backfilled
/// (or whose job was hard-deleted before the backfill).
/// </summary>
public record ApplicationSummaryDto(
    Guid Id,
    Guid JobId,
    Guid ApplicantId,
    string Status,
    string CvUrl,
    string? CoverLetter,
    DateTime CreatedAt,
    DateTime UpdatedAt,
    string? JobTitle = null,
    string? CompanyName = null,
    string? Location = null
);

/// <summary>Recruiter row for the applications of one job: the summary plus the automatic match score.</summary>
public record RecruiterApplicationSummaryDto(
    Guid Id,
    Guid JobId,
    Guid ApplicantId,
    string Status,
    string CvUrl,
    string? CoverLetter,
    double? Score,
    string? ScoreStatus,
    DateTime CreatedAt,
    DateTime UpdatedAt,
    string? ApplicantName = null,
    string? ApplicantEmail = null,
    Guid? PipelineStageId = null
);

public record StatusHistoryDto(
    Guid Id,
    string Status,
    string? Note,
    Guid ChangedBy,
    DateTime ChangedAt
);

public record UpdateStatusRequest(
    string Status,
    string? Note = null,
    string? RecruiterNotes = null
);

public record StatusFlowDto(
    [property: JsonPropertyName("all_statuses")] IReadOnlyList<string> AllStatuses,
    [property: JsonPropertyName("terminal_statuses")] IReadOnlyList<string> TerminalStatuses,
    [property: JsonPropertyName("transitions")] IReadOnlyDictionary<string, IReadOnlyList<string>> Transitions
);

public record PaginatedResponse<T>(
    IReadOnlyList<T> Items,
    int Total,
    int Page,
    int Size
);
