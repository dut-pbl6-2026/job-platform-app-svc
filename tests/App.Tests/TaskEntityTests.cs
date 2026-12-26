using App.Core.Collaboration;
using App.Core.Entities;
using Xunit;

namespace App.Tests;

public class TaskEntityTests
{
    private static RecruiterTask NewTask(
        string title = "Kiểm tra CV",
        string? description = null,
        DateTime? dueAtUtc = null) =>
        new(Guid.NewGuid(), Guid.NewGuid(), title, description: description, dueAtUtc: dueAtUtc);

    [Fact]
    public void Task_starts_open_and_todo()
    {
        var task = NewTask();

        Assert.Equal(RecruiterTaskStatus.Todo, task.Status);
        Assert.True(task.IsOpen);
        Assert.False(task.IsOverdue(DateTime.UtcNow));
    }

    [Fact]
    public void Task_is_overdue_only_while_open_and_past_due()
    {
        var due = DateTime.UtcNow.AddMinutes(-5);
        var task = NewTask(dueAtUtc: due);

        Assert.True(task.IsOverdue(DateTime.UtcNow));

        task.Complete();

        Assert.False(task.IsOverdue(DateTime.UtcNow));
    }

    [Fact]
    public void Task_complete_sets_done_and_is_terminal()
    {
        var task = NewTask();

        task.Complete();

        Assert.Equal(RecruiterTaskStatus.Done, task.Status);
        Assert.NotNull(task.CompletedAt);
        Assert.False(task.IsOpen);
        Assert.Throws<InvalidOperationException>(() => task.Complete());
        Assert.Throws<InvalidOperationException>(() => task.Cancel());
        Assert.Throws<InvalidOperationException>(() => task.Update("x", null, null, TaskPriority.Low, TaskVisibility.Team));
    }

    [Fact]
    public void Task_cancel_and_reopen()
    {
        var task = NewTask();

        task.Cancel();
        Assert.Equal(RecruiterTaskStatus.Cancelled, task.Status);

        task.Reopen();
        Assert.Equal(RecruiterTaskStatus.Todo, task.Status);
        Assert.Null(task.CompletedAt);
    }

    [Fact]
    public void Task_reopen_requires_a_closed_task()
    {
        Assert.Throws<InvalidOperationException>(() => NewTask().Reopen());
    }

    [Fact]
    public void Task_assignment_round_trips()
    {
        var task = NewTask();
        var assignee = Guid.NewGuid();

        task.Assign(assignee);
        Assert.Equal(assignee, task.AssigneeId);

        task.Unassign();
        Assert.Null(task.AssigneeId);
        Assert.Throws<ArgumentException>(() => task.Assign(Guid.Empty));
    }

    [Fact]
    public void Task_trims_and_validates_text()
    {
        var task = NewTask(title: "  Kiểm tra CV  ", description: "  Mô tả  ");

        Assert.Equal("Kiểm tra CV", task.Title);
        Assert.Equal("Mô tả", task.Description);
        Assert.Throws<ArgumentException>(() => NewTask(title: " "));
        Assert.Throws<ArgumentException>(
            () => NewTask(title: new string('x', RecruiterTask.TitleMaxLength + 1)));
        Assert.Throws<ArgumentException>(
            () => NewTask(description: new string('x', RecruiterTask.DescriptionMaxLength + 1)));
    }

    [Fact]
    public void Task_reminder_is_recorded_once()
    {
        var task = NewTask(dueAtUtc: DateTime.UtcNow.AddHours(1));

        task.MarkReminded();
        var remindedAt = task.RemindedAtUtc;
        task.MarkReminded();

        Assert.NotNull(remindedAt);
        Assert.Equal(remindedAt, task.RemindedAtUtc);
    }

    [Fact]
    public void Checklist_item_toggles_with_audit_fields()
    {
        var item = new ChecklistItem(Guid.NewGuid(), "  Gọi ứng viên  ");
        var user = Guid.NewGuid();

        Assert.Equal("Gọi ứng viên", item.Label);
        Assert.False(item.IsDone);

        item.Toggle(user);
        Assert.True(item.IsDone);
        Assert.Equal(user, item.DoneBy);
        Assert.NotNull(item.DoneAt);

        item.Toggle(user);
        Assert.False(item.IsDone);
        Assert.Null(item.DoneBy);
        Assert.Null(item.DoneAt);
    }

    [Fact]
    public void Checklist_item_validates_its_input()
    {
        Assert.Throws<ArgumentException>(() => new ChecklistItem(Guid.Empty, "x"));
        Assert.Throws<ArgumentException>(() => new ChecklistItem(Guid.NewGuid(), " "));
        Assert.Throws<ArgumentException>(() => new ChecklistItem(Guid.NewGuid(), new string('x', ChecklistItem.LabelMaxLength + 1)));
        Assert.Throws<ArgumentException>(() => new ChecklistItem(Guid.NewGuid(), "x").Toggle(Guid.Empty));
    }

    [Fact]
    public void Template_item_validates_the_due_offset()
    {
        var templateId = Guid.NewGuid();

        Assert.Throws<ArgumentOutOfRangeException>(
            () => new StageChecklistTemplateItem(templateId, "Gửi email", false, -1, 0));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => new StageChecklistTemplateItem(templateId, "Gửi email", false, StageChecklistTemplateItem.MaxDueOffsetDays + 1, 0));
        Assert.Throws<ArgumentException>(
            () => new StageChecklistTemplateItem(templateId, " ", false, null, 0));

        var item = new StageChecklistTemplateItem(templateId, "Gửi email", true, 3, 1);
        Assert.Equal(3, item.DueOffsetDays);
        Assert.True(item.CreatesTask);
    }

    [Fact]
    public void Template_trims_its_name()
    {
        var template = new StageChecklistTemplate(Guid.NewGuid(), null, "  Quy trình phỏng vấn  ", Guid.NewGuid());

        Assert.Equal("Quy trình phỏng vấn", template.Name);
    }

    [Fact]
    public void Reminder_policy_reminds_once_within_lead_time()
    {
        var now = new DateTime(2026, 12, 21, 9, 0, 0, DateTimeKind.Utc);
        var lead = TimeSpan.FromHours(24);

        Assert.True(TaskReminderPolicy.ShouldRemind(NewTask(dueAtUtc: now.AddHours(2)), now, lead));
        Assert.True(TaskReminderPolicy.ShouldRemind(NewTask(dueAtUtc: now.AddHours(-2)), now, lead));
        Assert.False(TaskReminderPolicy.ShouldRemind(NewTask(dueAtUtc: now.AddDays(3)), now, lead));
        Assert.False(TaskReminderPolicy.ShouldRemind(NewTask(), now, lead));

        var done = NewTask(dueAtUtc: now.AddHours(1));
        done.Complete();
        Assert.False(TaskReminderPolicy.ShouldRemind(done, now, lead));

        var reminded = NewTask(dueAtUtc: now.AddHours(1));
        reminded.MarkReminded();
        Assert.False(TaskReminderPolicy.ShouldRemind(reminded, now, lead));
    }
}
