using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace App.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddPipelineActivityAndFeedback : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "IdempotencyKey",
                table: "interviews",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "Sequence",
                table: "interviews",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            // Cancellations already sent used SEQUENCE 1.
            migrationBuilder.Sql("""UPDATE interviews SET "Sequence" = 1 WHERE "Status" = 'Cancelled';""");

            migrationBuilder.AddColumn<Guid>(
                name: "PipelineStageId",
                table: "applications",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "activity_events",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JobId = table.Column<Guid>(type: "uuid", nullable: false),
                    ApplicationId = table.Column<Guid>(type: "uuid", nullable: true),
                    ActorId = table.Column<Guid>(type: "uuid", nullable: false),
                    ActorName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    Type = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    SubjectId = table.Column<Guid>(type: "uuid", nullable: false),
                    SubjectUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    Label = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    FromValue = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    ToValue = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_activity_events", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "interview_feedback",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    InterviewId = table.Column<Guid>(type: "uuid", nullable: false),
                    AuthorId = table.Column<Guid>(type: "uuid", nullable: false),
                    AuthorName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    Competencies = table.Column<string>(type: "jsonb", nullable: false),
                    Notes = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                    Recommendation = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_interview_feedback", x => x.Id);
                    table.ForeignKey(
                        name: "FK_interview_feedback_interviews_InterviewId",
                        column: x => x.InterviewId,
                        principalTable: "interviews",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "stage_task_runs",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ApplicationId = table.Column<Guid>(type: "uuid", nullable: false),
                    TemplateId = table.Column<Guid>(type: "uuid", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_stage_task_runs", x => x.Id);
                    table.ForeignKey(
                        name: "FK_stage_task_runs_applications_ApplicationId",
                        column: x => x.ApplicationId,
                        principalTable: "applications",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_interviews_company_id",
                table: "interviews",
                column: "CompanyId");

            migrationBuilder.CreateIndex(
                name: "IX_interviews_idempotency_key_unique",
                table: "interviews",
                column: "IdempotencyKey",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_applications_pipeline_stage_id",
                table: "applications",
                column: "PipelineStageId");

            migrationBuilder.CreateIndex(
                name: "IX_activity_events_application_created",
                table: "activity_events",
                columns: new[] { "ApplicationId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_activity_events_job_created",
                table: "activity_events",
                columns: new[] { "JobId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_activity_events_subject_id",
                table: "activity_events",
                column: "SubjectId");

            migrationBuilder.CreateIndex(
                name: "IX_interview_feedback_interview_author_unique",
                table: "interview_feedback",
                columns: new[] { "InterviewId", "AuthorId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_stage_task_runs_application_template_unique",
                table: "stage_task_runs",
                columns: new[] { "ApplicationId", "TemplateId" },
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_applications_pipeline_stages_PipelineStageId",
                table: "applications",
                column: "PipelineStageId",
                principalTable: "pipeline_stages",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_applications_pipeline_stages_PipelineStageId",
                table: "applications");

            migrationBuilder.DropTable(
                name: "activity_events");

            migrationBuilder.DropTable(
                name: "interview_feedback");

            migrationBuilder.DropTable(
                name: "stage_task_runs");

            migrationBuilder.DropIndex(
                name: "IX_interviews_company_id",
                table: "interviews");

            migrationBuilder.DropIndex(
                name: "IX_interviews_idempotency_key_unique",
                table: "interviews");

            migrationBuilder.DropIndex(
                name: "IX_applications_pipeline_stage_id",
                table: "applications");

            migrationBuilder.DropColumn(
                name: "IdempotencyKey",
                table: "interviews");

            migrationBuilder.DropColumn(
                name: "Sequence",
                table: "interviews");

            migrationBuilder.DropColumn(
                name: "PipelineStageId",
                table: "applications");
        }
    }
}
