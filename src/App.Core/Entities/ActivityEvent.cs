using SharedKernel;

namespace App.Core.Entities;

/// <summary>
/// One entry of a job's activity feed (SRS COLLAB-05). Never holds note bodies; private notes and
/// personal tasks are not recorded at all.
/// </summary>
public class ActivityEvent : Entity
{
    public const int TypeMaxLength = 64;
    public const int TextMaxLength = 200;

    public Guid JobId { get; private set; }
    public Guid? ApplicationId { get; private set; }
    public Guid ActorId { get; private set; }
    public string? ActorName { get; private set; }
    public string Type { get; private set; } = "";
    public Guid SubjectId { get; private set; }
    public Guid? SubjectUserId { get; private set; }
    public string? Label { get; private set; }
    public string? FromValue { get; private set; }
    public string? ToValue { get; private set; }

    private ActivityEvent() { }

    public ActivityEvent(
        Guid jobId,
        Guid actorId,
        string? actorName,
        string type,
        Guid subjectId,
        Guid? applicationId = null,
        Guid? subjectUserId = null,
        string? label = null,
        string? fromValue = null,
        string? toValue = null)
    {
        JobId = jobId;
        ActorId = actorId;
        ActorName = Trim(actorName);
        Type = type;
        SubjectId = subjectId;
        ApplicationId = applicationId;
        SubjectUserId = subjectUserId;
        Label = Trim(label);
        FromValue = Trim(fromValue);
        ToValue = Trim(toValue);
    }

    private static string? Trim(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        var trimmed = value.Trim();
        return trimmed.Length <= TextMaxLength ? trimmed : trimmed[..TextMaxLength];
    }
}
