namespace App.Core.DTOs;

public sealed record NoteCreateRequest(string? Body, string? Visibility, Guid? ParentNoteId);

public sealed record NoteUpdateRequest(string? Body);

public sealed record NoteDto(
    Guid Id,
    Guid ApplicationId,
    Guid AuthorId,
    string? AuthorName,
    Guid? ParentNoteId,
    string Body,
    string Visibility,
    IReadOnlyList<Guid> MentionedUserIds,
    DateTime CreatedAt,
    DateTime UpdatedAt,
    DateTime? EditedAt);

public sealed record AssignmentRequest(Guid UserId);

public sealed record AssignmentDto(Guid UserId, Guid AssignedBy, DateTime AssignedAt);

public sealed record HiringTeamCreateRequest(string? Name);

public sealed record HiringTeamRenameRequest(string? Name);

public sealed record HiringTeamRoleRequest(string? Role);

public sealed record CompanyMemberDto(Guid UserId, string FullName, string Email);

public sealed record HiringTeamMemberRequest(Guid UserId, string? Role);

public sealed record HiringTeamMemberDto(Guid UserId, string Role, Guid AddedBy);

public sealed record HiringTeamDto(
    Guid Id,
    Guid JobId,
    Guid CompanyId,
    string Name,
    Guid CreatedBy,
    IReadOnlyList<HiringTeamMemberDto> Members);

public sealed record PipelineStageRequest(string? Name, string? Kind, int? SortOrder);

public sealed record PipelineStageDto(Guid Id, Guid JobId, string Name, int SortOrder, string Kind);

/// <summary><see cref="ExpectedStageId"/> is the stage the caller last saw, null when it saw none.</summary>
public sealed record StageMoveRequest(Guid StageId, Guid? ExpectedStageId);

public sealed record StageMoveDto(
    Guid ApplicationId,
    Guid StageId,
    Guid? PreviousStageId,
    IReadOnlyList<Guid> CreatedTaskIds);

public sealed record ActivityDto(
    Guid Id,
    Guid JobId,
    Guid? ApplicationId,
    string Type,
    Guid ActorId,
    string? ActorName,
    Guid SubjectId,
    Guid? SubjectUserId,
    string? Label,
    string? From,
    string? To,
    DateTime CreatedAt);
