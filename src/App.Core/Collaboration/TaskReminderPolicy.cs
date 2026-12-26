using App.Core.Entities;

namespace App.Core.Collaboration;

public static class TaskReminderPolicy
{
    public static bool ShouldRemind(RecruiterTask task, DateTime nowUtc, TimeSpan leadTime) =>
        task.IsOpen
        && task.DueAtUtc is not null
        && task.RemindedAtUtc is null
        && task.DueAtUtc.Value - nowUtc <= leadTime;
}
