using System.Text.Json.Serialization;

namespace App.Core.DTOs;

public sealed record TaskCreateRequest(
    Guid? AssigneeId,
    string? Title,
    string? Description,
    DateTime? DueAtUtc,
    string? Priority,
    string? Visibility);

/// <summary>
/// Partial update: an absent property keeps its value. <see cref="Description"/> and
/// <see cref="DueAtUtc"/> are cleared by an explicit null, which is why they track presence.
/// </summary>
public sealed class TaskUpdateRequest
{
    private string? _description;
    private DateTime? _dueAtUtc;

    public string? Title { get; init; }
    public string? Priority { get; init; }
    public string? Visibility { get; init; }

    public string? Description
    {
        get => _description;
        set
        {
            _description = value;
            HasDescription = true;
        }
    }

    public DateTime? DueAtUtc
    {
        get => _dueAtUtc;
        set
        {
            _dueAtUtc = value;
            HasDueAtUtc = true;
        }
    }

    [JsonIgnore]
    public bool HasDescription { get; private set; }

    [JsonIgnore]
    public bool HasDueAtUtc { get; private set; }
}

public sealed record TaskAssignRequest(Guid UserId);

public sealed record ChecklistItemCreateRequest(string? Label);

public sealed record ChecklistItemDto(
    Guid Id,
    string Label,
    bool IsDone,
    Guid? DoneBy,
    DateTime? DoneAt,
    int SortOrder);

public sealed record TaskDto(
    Guid Id,
    Guid JobId,
    Guid? ApplicationId,
    Guid? TemplateId,
    string Title,
    string? Description,
    Guid CreatedBy,
    Guid? AssigneeId,
    DateTime? DueAtUtc,
    string Priority,
    string Status,
    string Visibility,
    DateTime? CompletedAt,
    bool IsOverdue,
    IReadOnlyList<ChecklistItemDto> Checklist);

public sealed record ChecklistTemplateItemRequest(string? Label, bool CreatesTask, int? DueOffsetDays);

public sealed record ChecklistTemplateCreateRequest(
    Guid? StageId,
    string? Name,
    IReadOnlyList<ChecklistTemplateItemRequest>? Items);

public sealed record ApplyChecklistRequest(Guid TemplateId);

/// <summary>Full replacement: the items given become the template's items.</summary>
public sealed record ChecklistTemplateUpdateRequest(
    Guid? StageId,
    string? Name,
    IReadOnlyList<ChecklistTemplateItemRequest>? Items);
