using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace App.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddInterviewSequenceAndInviteState : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "InviteFailedAtUtc",
                table: "interviews",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "InviteSentAtUtc",
                table: "interviews",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "Sequence",
                table: "interviews",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            // Cancellations were always written with SEQUENCE:1. Keep that for existing rows so a
            // downloaded .ics of an old cancellation does not go back to 0.
            migrationBuilder.Sql("UPDATE interviews SET \"Sequence\" = 1 WHERE \"Status\" = 'Cancelled';");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "InviteFailedAtUtc",
                table: "interviews");

            migrationBuilder.DropColumn(
                name: "InviteSentAtUtc",
                table: "interviews");

            migrationBuilder.DropColumn(
                name: "Sequence",
                table: "interviews");
        }
    }
}
