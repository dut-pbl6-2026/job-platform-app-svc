using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace App.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddThreadParticipantGrants : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "thread_participant_grants",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ApplicationId = table.Column<Guid>(type: "uuid", nullable: false),
                    JobId = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    Email = table.Column<string>(type: "character varying(320)", maxLength: 320, nullable: false),
                    RevokeRequestedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    Attempts = table.Column<int>(type: "integer", nullable: false),
                    NextAttemptAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_thread_participant_grants", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_thread_participant_grants_job_id",
                table: "thread_participant_grants",
                column: "JobId");

            migrationBuilder.CreateIndex(
                name: "IX_thread_participant_grants_pending",
                table: "thread_participant_grants",
                column: "RevokeRequestedAtUtc",
                filter: "\"RevokeRequestedAtUtc\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_thread_participant_grants_unique",
                table: "thread_participant_grants",
                columns: new[] { "ApplicationId", "UserId", "Email" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "thread_participant_grants");
        }
    }
}
