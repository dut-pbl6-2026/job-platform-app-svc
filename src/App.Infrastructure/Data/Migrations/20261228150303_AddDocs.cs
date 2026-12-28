using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace App.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddDocs : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "doc_spaces",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    Description = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    CreatedBy = table.Column<Guid>(type: "uuid", nullable: false),
                    CreatedByName = table.Column<string>(type: "text", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_doc_spaces", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "doc_pages",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                    SpaceId = table.Column<Guid>(type: "uuid", nullable: false),
                    ParentId = table.Column<Guid>(type: "uuid", nullable: true),
                    Title = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    BodyHtml = table.Column<string>(type: "text", nullable: false),
                    SortOrder = table.Column<int>(type: "integer", nullable: false),
                    CreatedBy = table.Column<Guid>(type: "uuid", nullable: false),
                    CreatedByName = table.Column<string>(type: "text", nullable: true),
                    UpdatedBy = table.Column<Guid>(type: "uuid", nullable: false),
                    UpdatedByName = table.Column<string>(type: "text", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_doc_pages", x => x.Id);
                    table.ForeignKey(
                        name: "FK_doc_pages_doc_pages_ParentId",
                        column: x => x.ParentId,
                        principalTable: "doc_pages",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_doc_pages_doc_spaces_SpaceId",
                        column: x => x.SpaceId,
                        principalTable: "doc_spaces",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "doc_comments",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                    PageId = table.Column<Guid>(type: "uuid", nullable: false),
                    ParentId = table.Column<Guid>(type: "uuid", nullable: true),
                    AuthorId = table.Column<Guid>(type: "uuid", nullable: false),
                    AuthorName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    Body = table.Column<string>(type: "character varying(8000)", maxLength: 8000, nullable: false),
                    AnchorText = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    AnchorStart = table.Column<int>(type: "integer", nullable: true),
                    AnchorEnd = table.Column<int>(type: "integer", nullable: true),
                    EditedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_doc_comments", x => x.Id);
                    table.ForeignKey(
                        name: "FK_doc_comments_doc_comments_ParentId",
                        column: x => x.ParentId,
                        principalTable: "doc_comments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_doc_comments_doc_pages_PageId",
                        column: x => x.PageId,
                        principalTable: "doc_pages",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_doc_comments_company_author",
                table: "doc_comments",
                columns: new[] { "CompanyId", "AuthorId" });

            migrationBuilder.CreateIndex(
                name: "IX_doc_comments_page_created",
                table: "doc_comments",
                columns: new[] { "PageId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_doc_comments_ParentId",
                table: "doc_comments",
                column: "ParentId");

            migrationBuilder.CreateIndex(
                name: "IX_doc_pages_company_space",
                table: "doc_pages",
                columns: new[] { "CompanyId", "SpaceId" });

            migrationBuilder.CreateIndex(
                name: "IX_doc_pages_ParentId",
                table: "doc_pages",
                column: "ParentId");

            migrationBuilder.CreateIndex(
                name: "IX_doc_pages_space_parent_sort",
                table: "doc_pages",
                columns: new[] { "SpaceId", "ParentId", "SortOrder" });

            migrationBuilder.CreateIndex(
                name: "IX_doc_spaces_company_created",
                table: "doc_spaces",
                columns: new[] { "CompanyId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_doc_spaces_company_name_unique",
                table: "doc_spaces",
                columns: new[] { "CompanyId", "Name" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "doc_comments");

            migrationBuilder.DropTable(
                name: "doc_pages");

            migrationBuilder.DropTable(
                name: "doc_spaces");
        }
    }
}
