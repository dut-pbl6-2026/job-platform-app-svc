using System.Text.Json;
using App.Core.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;

namespace App.Infrastructure.Data;

public class AppDbContext : DbContext
{
    public AppDbContext(DbContextOptions<AppDbContext> options) : base(options) { }

    public DbSet<Application> Applications => Set<Application>();
    public DbSet<StatusHistory> StatusHistories => Set<StatusHistory>();
    public DbSet<OutboxEvent> OutboxEvents => Set<OutboxEvent>();
    public DbSet<ThreadParticipantGrant> ThreadParticipantGrants => Set<ThreadParticipantGrant>();
    public DbSet<ScoringJob> ScoringJobs => Set<ScoringJob>();
    public DbSet<EmailTemplate> EmailTemplates => Set<EmailTemplate>();
    public DbSet<Interview> Interviews => Set<Interview>();
    public DbSet<HiringTeam> HiringTeams => Set<HiringTeam>();
    public DbSet<HiringTeamMember> HiringTeamMembers => Set<HiringTeamMember>();
    public DbSet<ApplicationAssignment> ApplicationAssignments => Set<ApplicationAssignment>();
    public DbSet<ApplicationNote> ApplicationNotes => Set<ApplicationNote>();
    public DbSet<NoteMention> NoteMentions => Set<NoteMention>();
    public DbSet<PipelineStage> PipelineStages => Set<PipelineStage>();
    public DbSet<RecruiterTask> RecruiterTasks => Set<RecruiterTask>();
    public DbSet<ChecklistItem> ChecklistItems => Set<ChecklistItem>();
    public DbSet<StageChecklistTemplate> StageChecklistTemplates => Set<StageChecklistTemplate>();
    public DbSet<StageChecklistTemplateItem> StageChecklistTemplateItems => Set<StageChecklistTemplateItem>();
    public DbSet<StageTaskRun> StageTaskRuns => Set<StageTaskRun>();
    public DbSet<ActivityEvent> ActivityEvents => Set<ActivityEvent>();
    public DbSet<InterviewFeedback> InterviewFeedback => Set<InterviewFeedback>();
    public DbSet<DocSpace> DocSpaces => Set<DocSpace>();
    public DbSet<DocPage> DocPages => Set<DocPage>();
    public DbSet<DocComment> DocComments => Set<DocComment>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        base.OnModelCreating(b);

        b.Entity<Application>(e =>
        {
            e.ToTable("applications");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedOnAdd();

            e.Property(x => x.JobId).IsRequired();
            e.Property(x => x.ApplicantId).IsRequired();
            e.Property(x => x.CvUrl).HasMaxLength(Application.CvUrlMaxLength).IsRequired();
            e.Property(x => x.CoverLetter).HasMaxLength(Application.CoverLetterMaxLength);
            e.Property(x => x.RecruiterNotes).HasMaxLength(Application.RecruiterNotesMaxLength);
            e.Property(x => x.ApplicantName).HasMaxLength(Application.ApplicantNameMaxLength);
            e.Property(x => x.ApplicantEmail).HasMaxLength(Application.ApplicantEmailMaxLength);
            e.Property(x => x.JobTitle).HasMaxLength(Application.JobTitleMaxLength);
            e.Property(x => x.CompanyName).HasMaxLength(Application.CompanyNameMaxLength);
            e.Property(x => x.JobLocation).HasMaxLength(Application.JobLocationMaxLength);
            e.Property(x => x.CreatedAt).IsRequired();
            e.Property(x => x.UpdatedAt).IsRequired();

            // Optimistic concurrency: an UPDATE is conditioned on the RowVersion that was loaded, so a
            // concurrent status change fails with DbUpdateConcurrencyException instead of overwriting it.
            e.Property(x => x.RowVersion).IsRequired().IsConcurrencyToken();

            e.Property(x => x.Status)
                .HasConversion<string>()
                .HasMaxLength(32)
                .HasDefaultValue(ApplicationStatus.Pending);

            // APP-01-02: Prevent duplicate applications per user per job
            e.HasIndex(x => new { x.JobId, x.ApplicantId })
                .IsUnique()
                .HasDatabaseName("IX_applications_job_applicant_unique");

            e.HasIndex(x => x.JobId).HasDatabaseName("IX_applications_job_id");
            e.HasIndex(x => x.ApplicantId).HasDatabaseName("IX_applications_applicant_id");
            e.HasIndex(x => x.Status).HasDatabaseName("IX_applications_status");
            e.HasIndex(x => x.PipelineStageId).HasDatabaseName("IX_applications_pipeline_stage_id");

            // Restrict: a stage that still holds applications cannot be deleted.
            e.HasOne<PipelineStage>()
                .WithMany()
                .HasForeignKey(x => x.PipelineStageId)
                .OnDelete(DeleteBehavior.Restrict);

            e.HasMany(x => x.StatusHistories)
                .WithOne(x => x.Application)
                .HasForeignKey(x => x.ApplicationId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<StatusHistory>(e =>
        {
            e.ToTable("status_history");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedOnAdd();

            e.Property(x => x.ApplicationId).IsRequired();
            e.Property(x => x.ChangedBy).IsRequired();
            e.Property(x => x.ChangedAt).IsRequired();
            e.Property(x => x.Note).HasMaxLength(StatusHistory.NoteMaxLength);

            e.Property(x => x.Status)
                .HasConversion<string>()
                .HasMaxLength(32);

            e.HasIndex(x => x.ApplicationId).HasDatabaseName("IX_status_history_application_id");
        });

        b.Entity<ScoringJob>(e =>
        {
            e.ToTable("scoring_jobs");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedOnAdd();

            e.Property(x => x.ApplicationId).IsRequired();
            e.Property(x => x.Status)
                .HasConversion<string>()
                .HasMaxLength(16)
                .IsRequired();
            e.Property(x => x.Score);
            e.Property(x => x.ScoredAt);
            e.Property(x => x.FailureReason).HasMaxLength(ScoringJob.FailureReasonMaxLength);
            e.Property(x => x.AttemptCount).HasDefaultValue(0).IsRequired();
            e.Property(x => x.CreatedAt).IsRequired();
            e.Property(x => x.UpdatedAt).IsRequired();
            e.Property(x => x.NextAttemptAt).IsRequired();

            // One scoring job per application.
            e.HasIndex(x => x.ApplicationId)
                .IsUnique()
                .HasDatabaseName("IX_scoring_jobs_application_id");

            // Worker claim: pending rows in due order.
            e.HasIndex(x => new { x.Status, x.NextAttemptAt })
                .HasDatabaseName("IX_scoring_jobs_status_next_attempt_at");

            e.HasOne(x => x.Application)
                .WithOne(x => x.ScoringJob)
                .HasForeignKey<ScoringJob>(x => x.ApplicationId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<EmailTemplate>(e =>
        {
            e.ToTable("email_templates");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedOnAdd();

            e.Property(x => x.RecruiterId).IsRequired();
            e.Property(x => x.Name).HasMaxLength(EmailTemplate.NameMaxLength).IsRequired();
            e.Property(x => x.Subject).HasMaxLength(EmailTemplate.SubjectMaxLength).IsRequired();
            e.Property(x => x.Body).HasMaxLength(EmailTemplate.BodyMaxLength).IsRequired();
            e.Property(x => x.CreatedAt).IsRequired();
            e.Property(x => x.UpdatedAt).IsRequired();

            // The template manager lists one recruiter's templates, newest first.
            e.HasIndex(x => new { x.RecruiterId, x.UpdatedAt })
                .HasDatabaseName("IX_email_templates_recruiter_updated");
        });

        b.Entity<Interview>(e =>
        {
            e.ToTable("interviews");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedOnAdd();

            e.Property(x => x.ApplicationId).IsRequired();
            e.Property(x => x.JobId).IsRequired();
            e.Property(x => x.JobTitle).HasMaxLength(Interview.JobTitleMaxLength).IsRequired();
            e.Property(x => x.CompanyId).IsRequired();

            e.Property(x => x.ApplicantId).IsRequired();
            e.Property(x => x.ApplicantName).HasMaxLength(Interview.NameMaxLength);
            e.Property(x => x.ApplicantEmail).HasMaxLength(Interview.EmailMaxLength).IsRequired();

            e.Property(x => x.RecruiterId).IsRequired();
            e.Property(x => x.RecruiterName).HasMaxLength(Interview.NameMaxLength);
            e.Property(x => x.RecruiterEmail).HasMaxLength(Interview.EmailMaxLength).IsRequired();

            e.Property(x => x.StartsAtUtc).IsRequired();
            e.Property(x => x.DurationMinutes).IsRequired();
            e.Property(x => x.Mode)
                .HasConversion<string>()
                .HasMaxLength(16)
                .IsRequired();
            e.Property(x => x.Location).HasMaxLength(Interview.LocationMaxLength);
            e.Property(x => x.Notes).HasMaxLength(Interview.NotesMaxLength);
            e.Property(x => x.Status)
                .HasConversion<string>()
                .HasMaxLength(16)
                .IsRequired();
            e.Property(x => x.CalendarUid).HasMaxLength(Interview.UidMaxLength).IsRequired();
            e.Property(x => x.InviteSentAtUtc);
            e.Property(x => x.InviteFailedAtUtc);
            e.Property(x => x.CreatedAt).IsRequired();
            e.Property(x => x.UpdatedAt).IsRequired();

            e.HasIndex(x => x.ApplicantId).HasDatabaseName("IX_interviews_applicant_id");
            e.HasIndex(x => x.RecruiterId).HasDatabaseName("IX_interviews_recruiter_id");
            e.HasIndex(x => x.StartsAtUtc).HasDatabaseName("IX_interviews_starts_at");
            e.HasIndex(x => x.ApplicationId).HasDatabaseName("IX_interviews_application_id");
            e.Property(x => x.Sequence).HasDefaultValue(0);
            e.Property(x => x.IdempotencyKey).HasMaxLength(64);
            e.HasIndex(x => x.IdempotencyKey)
                .IsUnique()
                .HasDatabaseName("IX_interviews_idempotency_key_unique");
            e.HasIndex(x => x.CompanyId).HasDatabaseName("IX_interviews_company_id");
        });

        b.Entity<ThreadParticipantGrant>(e =>
        {
            e.ToTable("thread_participant_grants");
            e.HasKey(x => x.Id);
            e.Property(x => x.Email).HasMaxLength(ThreadParticipantGrant.EmailMaxLength).IsRequired();
            e.HasIndex(x => new { x.ApplicationId, x.UserId, x.Email })
                .IsUnique()
                .HasDatabaseName("IX_thread_participant_grants_unique");
            e.HasIndex(x => x.JobId).HasDatabaseName("IX_thread_participant_grants_job_id");
            e.HasIndex(x => x.RevokeRequestedAtUtc)
                .HasFilter("\"RevokeRequestedAtUtc\" IS NOT NULL")
                .HasDatabaseName("IX_thread_participant_grants_pending");
        });

        b.Entity<OutboxEvent>(e =>
        {
            e.ToTable("outbox_events");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedOnAdd();

            e.Property(x => x.EventType).HasMaxLength(OutboxEvent.EventTypeMaxLength).IsRequired();
            e.Property(x => x.Payload).IsRequired();
            e.Property(x => x.AggregateId).IsRequired();
            e.Property(x => x.IsPublished).HasDefaultValue(false);
            e.Property(x => x.CreatedAt).IsRequired();
            e.Property(x => x.UpdatedAt).IsRequired();
            e.Property(x => x.NextAttemptAt).IsRequired();

            // Publisher poll: unpublished rows in publish order.
            e.HasIndex(x => new { x.IsPublished, x.CreatedAt })
                .HasDatabaseName("IX_outbox_events_is_published_created_at");

            // Per-application ordering check: earlier unpublished rows of the same application.
            e.HasIndex(x => new { x.AggregateId, x.CreatedAt })
                .HasFilter("NOT \"IsPublished\"")
                .HasDatabaseName("IX_outbox_events_unpublished_aggregate");
        });

        b.Entity<HiringTeam>(e =>
        {
            e.ToTable("hiring_teams");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedOnAdd();
            e.Property(x => x.Name).HasMaxLength(HiringTeam.NameMaxLength).IsRequired();
            e.HasIndex(x => x.JobId).HasDatabaseName("IX_hiring_teams_job_id");
            e.HasIndex(x => x.CompanyId).HasDatabaseName("IX_hiring_teams_company_id");
            e.HasMany(x => x.Members)
                .WithOne(x => x.HiringTeam)
                .HasForeignKey(x => x.HiringTeamId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<HiringTeamMember>(e =>
        {
            e.ToTable("hiring_team_members");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedOnAdd();
            e.Property(x => x.Role).HasConversion<string>().HasMaxLength(16).IsRequired();
            e.HasIndex(x => new { x.HiringTeamId, x.UserId })
                .IsUnique()
                .HasDatabaseName("IX_hiring_team_members_team_user_unique");
            e.HasIndex(x => x.UserId).HasDatabaseName("IX_hiring_team_members_user_id");
        });

        b.Entity<ApplicationAssignment>(e =>
        {
            e.ToTable("application_assignments");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedOnAdd();
            e.HasIndex(x => new { x.ApplicationId, x.UserId })
                .IsUnique()
                .HasDatabaseName("IX_application_assignments_application_user_unique");
            e.HasIndex(x => x.UserId).HasDatabaseName("IX_application_assignments_user_id");
            e.HasOne(x => x.Application)
                .WithMany()
                .HasForeignKey(x => x.ApplicationId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<ApplicationNote>(e =>
        {
            e.ToTable("application_notes");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedOnAdd();
            e.Property(x => x.Body).HasMaxLength(ApplicationNote.BodyMaxLength).IsRequired();
            e.Property(x => x.AuthorName).HasMaxLength(ApplicationNote.AuthorNameMaxLength);
            e.Property(x => x.Visibility).HasConversion<string>().HasMaxLength(16).IsRequired();
            e.HasIndex(x => new { x.ApplicationId, x.CreatedAt })
                .HasDatabaseName("IX_application_notes_application_created");
            e.HasIndex(x => x.AuthorId).HasDatabaseName("IX_application_notes_author_id");
            e.HasIndex(x => x.ParentNoteId).HasDatabaseName("IX_application_notes_parent_note_id");
            e.HasOne(x => x.Application)
                .WithMany()
                .HasForeignKey(x => x.ApplicationId)
                .OnDelete(DeleteBehavior.Cascade);
            e.HasMany(x => x.Mentions)
                .WithOne(x => x.Note)
                .HasForeignKey(x => x.NoteId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<NoteMention>(e =>
        {
            e.ToTable("note_mentions");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedOnAdd();
            e.HasIndex(x => new { x.NoteId, x.MentionedUserId })
                .IsUnique()
                .HasDatabaseName("IX_note_mentions_note_user_unique");
            e.HasIndex(x => x.MentionedUserId).HasDatabaseName("IX_note_mentions_mentioned_user_id");
        });

        b.Entity<PipelineStage>(e =>
        {
            e.ToTable("pipeline_stages");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedOnAdd();
            e.Property(x => x.Name).HasMaxLength(PipelineStage.NameMaxLength).IsRequired();
            e.Property(x => x.Kind).HasConversion<string>().HasMaxLength(16).IsRequired();
            e.HasIndex(x => new { x.JobId, x.SortOrder }).HasDatabaseName("IX_pipeline_stages_job_sort");
            e.HasIndex(x => new { x.JobId, x.Name }).IsUnique().HasDatabaseName("IX_pipeline_stages_job_name_unique");
        });

        b.Entity<RecruiterTask>(e =>
        {
            e.ToTable("recruiter_tasks");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedOnAdd();
            e.Property(x => x.Title).HasMaxLength(RecruiterTask.TitleMaxLength).IsRequired();
            e.Property(x => x.Description).HasMaxLength(RecruiterTask.DescriptionMaxLength);
            e.Property(x => x.Priority).HasConversion<string>().HasMaxLength(16).IsRequired();
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(16).IsRequired();
            e.Property(x => x.Visibility).HasConversion<string>().HasMaxLength(16).IsRequired();
            e.HasIndex(x => x.JobId).HasDatabaseName("IX_recruiter_tasks_job_id");
            e.HasIndex(x => x.ApplicationId).HasDatabaseName("IX_recruiter_tasks_application_id");
            e.HasIndex(x => x.AssigneeId).HasDatabaseName("IX_recruiter_tasks_assignee_id");
            e.HasIndex(x => new { x.Status, x.DueAtUtc }).HasDatabaseName("IX_recruiter_tasks_status_due");
            e.HasMany(x => x.Checklist)
                .WithOne(x => x.Task)
                .HasForeignKey(x => x.TaskId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<ChecklistItem>(e =>
        {
            e.ToTable("checklist_items");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedOnAdd();
            e.Property(x => x.Label).HasMaxLength(ChecklistItem.LabelMaxLength).IsRequired();
            e.HasIndex(x => x.TaskId).HasDatabaseName("IX_checklist_items_task_id");
        });

        b.Entity<StageChecklistTemplate>(e =>
        {
            e.ToTable("stage_checklist_templates");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedOnAdd();
            e.Property(x => x.Name).HasMaxLength(StageChecklistTemplate.NameMaxLength).IsRequired();
            e.HasIndex(x => x.JobId).HasDatabaseName("IX_stage_checklist_templates_job_id");
            e.HasMany(x => x.Items)
                .WithOne(x => x.Template)
                .HasForeignKey(x => x.TemplateId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<StageChecklistTemplateItem>(e =>
        {
            e.ToTable("stage_checklist_template_items");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedOnAdd();
            e.Property(x => x.Label).HasMaxLength(StageChecklistTemplateItem.LabelMaxLength).IsRequired();
            e.HasIndex(x => x.TemplateId).HasDatabaseName("IX_stage_checklist_template_items_template_id");
        });

        b.Entity<StageTaskRun>(e =>
        {
            e.ToTable("stage_task_runs");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedOnAdd();
            e.HasIndex(x => new { x.ApplicationId, x.TemplateId })
                .IsUnique()
                .HasDatabaseName("IX_stage_task_runs_application_template_unique");
            e.HasOne<Application>()
                .WithMany()
                .HasForeignKey(x => x.ApplicationId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<ActivityEvent>(e =>
        {
            e.ToTable("activity_events");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedOnAdd();
            e.Property(x => x.Type).HasMaxLength(ActivityEvent.TypeMaxLength).IsRequired();
            e.Property(x => x.ActorName).HasMaxLength(ActivityEvent.TextMaxLength);
            e.Property(x => x.Label).HasMaxLength(ActivityEvent.TextMaxLength);
            e.Property(x => x.FromValue).HasMaxLength(ActivityEvent.TextMaxLength);
            e.Property(x => x.ToValue).HasMaxLength(ActivityEvent.TextMaxLength);
            e.HasIndex(x => new { x.JobId, x.CreatedAt }).HasDatabaseName("IX_activity_events_job_created");
            e.HasIndex(x => new { x.ApplicationId, x.CreatedAt })
                .HasDatabaseName("IX_activity_events_application_created");
            e.HasIndex(x => x.SubjectId).HasDatabaseName("IX_activity_events_subject_id");
        });

        b.Entity<InterviewFeedback>(e =>
        {
            e.ToTable("interview_feedback");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedOnAdd();
            e.Property(x => x.AuthorName).HasMaxLength(Core.Entities.InterviewFeedback.AuthorNameMaxLength);
            e.Property(x => x.Notes).HasMaxLength(Core.Entities.InterviewFeedback.NotesMaxLength);
            e.Property(x => x.Recommendation).HasConversion<string>().HasMaxLength(16).IsRequired();
            e.Property(x => x.Competencies)
                .HasColumnType("jsonb")
                .HasConversion(
                    value => JsonSerializer.Serialize(value, JsonSerializerOptions.Web),
                    json => JsonSerializer.Deserialize<List<CompetencyScore>>(json, JsonSerializerOptions.Web)!,
                    new ValueComparer<IReadOnlyList<CompetencyScore>>(
                        (left, right) => left!.SequenceEqual(right!),
                        value => value.Aggregate(0, (hash, item) => HashCode.Combine(hash, item)),
                        value => value.ToList()));
            e.HasIndex(x => new { x.InterviewId, x.AuthorId })
                .IsUnique()
                .HasDatabaseName("IX_interview_feedback_interview_author_unique");
            e.HasOne(x => x.Interview)
                .WithMany()
                .HasForeignKey(x => x.InterviewId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<DocSpace>(e =>
        {
            e.ToTable("doc_spaces");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedOnAdd();
            e.Property(x => x.Name).HasMaxLength(DocSpace.NameMaxLength).IsRequired();
            e.Property(x => x.Description).HasMaxLength(DocSpace.DescriptionMaxLength);
            e.HasIndex(x => new { x.CompanyId, x.CreatedAt }).HasDatabaseName("IX_doc_spaces_company_created");
            e.HasIndex(x => new { x.CompanyId, x.Name })
                .IsUnique()
                .HasDatabaseName("IX_doc_spaces_company_name_unique");
        });

        b.Entity<DocPage>(e =>
        {
            e.ToTable("doc_pages");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedOnAdd();
            e.Property(x => x.Title).HasMaxLength(DocPage.TitleMaxLength).IsRequired();
            e.Property(x => x.BodyHtml).IsRequired();
            e.HasIndex(x => new { x.CompanyId, x.SpaceId }).HasDatabaseName("IX_doc_pages_company_space");
            e.HasIndex(x => new { x.SpaceId, x.ParentId, x.SortOrder }).HasDatabaseName("IX_doc_pages_space_parent_sort");
            e.HasOne<DocSpace>()
                .WithMany()
                .HasForeignKey(x => x.SpaceId)
                .OnDelete(DeleteBehavior.Cascade);
            e.HasOne<DocPage>()
                .WithMany()
                .HasForeignKey(x => x.ParentId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<DocComment>(e =>
        {
            e.ToTable("doc_comments");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedOnAdd();
            e.Property(x => x.Body).HasMaxLength(DocComment.BodyMaxLength).IsRequired();
            e.Property(x => x.AnchorText).HasMaxLength(DocComment.AnchorTextMaxLength);
            e.Property(x => x.AuthorName).HasMaxLength(DocComment.AuthorNameMaxLength);
            e.HasIndex(x => new { x.PageId, x.CreatedAt }).HasDatabaseName("IX_doc_comments_page_created");
            e.HasIndex(x => new { x.CompanyId, x.AuthorId }).HasDatabaseName("IX_doc_comments_company_author");
            e.HasOne<DocPage>()
                .WithMany()
                .HasForeignKey(x => x.PageId)
                .OnDelete(DeleteBehavior.Cascade);
            e.HasOne<DocComment>()
                .WithMany()
                .HasForeignKey(x => x.ParentId)
                .OnDelete(DeleteBehavior.Cascade);
        });
    }
}
