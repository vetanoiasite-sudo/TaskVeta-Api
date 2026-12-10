using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace CompanyManagement.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class TemplateFiles : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "CompanyTemplateFiles",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    TemplateId = table.Column<int>(type: "integer", nullable: false),
                    FileName = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    StoredFileName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    ContentType = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: false),
                    SizeBytes = table.Column<long>(type: "bigint", nullable: false),
                    UploadedByUserId = table.Column<int>(type: "integer", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CompanyTemplateFiles", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CompanyTemplateFiles_CompanyTemplates_TemplateId",
                        column: x => x.TemplateId,
                        principalTable: "CompanyTemplates",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_CompanyTemplateFiles_Users_UploadedByUserId",
                        column: x => x.UploadedByUserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_CompanyTemplateFiles_StoredFileName",
                table: "CompanyTemplateFiles",
                column: "StoredFileName",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CompanyTemplateFiles_TemplateId",
                table: "CompanyTemplateFiles",
                column: "TemplateId");

            migrationBuilder.CreateIndex(
                name: "IX_CompanyTemplateFiles_UploadedByUserId",
                table: "CompanyTemplateFiles",
                column: "UploadedByUserId");

            // Move every existing template's single file into the new table before the old columns go (no data is lost;
            // the stored files on disk keep their names, only the rows that point to them move).
            migrationBuilder.Sql("""
                INSERT INTO "CompanyTemplateFiles"
                    ("TemplateId", "FileName", "StoredFileName", "ContentType", "SizeBytes", "UploadedByUserId", "CreatedAt", "UpdatedAt")
                SELECT "Id", "FileName", "StoredFileName", "ContentType", "SizeBytes", "UploadedByUserId", "CreatedAt", "UpdatedAt"
                FROM "CompanyTemplates";
                """);

            migrationBuilder.DropIndex(
                name: "IX_CompanyTemplates_StoredFileName",
                table: "CompanyTemplates");

            migrationBuilder.DropColumn(
                name: "ContentType",
                table: "CompanyTemplates");

            migrationBuilder.DropColumn(
                name: "FileName",
                table: "CompanyTemplates");

            migrationBuilder.DropColumn(
                name: "SizeBytes",
                table: "CompanyTemplates");

            migrationBuilder.DropColumn(
                name: "StoredFileName",
                table: "CompanyTemplates");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ContentType",
                table: "CompanyTemplates",
                type: "character varying(150)",
                maxLength: 150,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "FileName",
                table: "CompanyTemplates",
                type: "character varying(255)",
                maxLength: 255,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<long>(
                name: "SizeBytes",
                table: "CompanyTemplates",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<string>(
                name: "StoredFileName",
                table: "CompanyTemplates",
                type: "character varying(100)",
                maxLength: 100,
                nullable: false,
                defaultValue: "");

            // Put each template's first file back on the template. Extra files stay on disk but are no longer listed.
            migrationBuilder.Sql("""
                UPDATE "CompanyTemplates" t
                SET "FileName" = f."FileName", "StoredFileName" = f."StoredFileName", "ContentType" = f."ContentType", "SizeBytes" = f."SizeBytes"
                FROM (
                    SELECT DISTINCT ON ("TemplateId") "TemplateId", "FileName", "StoredFileName", "ContentType", "SizeBytes"
                    FROM "CompanyTemplateFiles"
                    ORDER BY "TemplateId", "CreatedAt", "Id"
                ) f
                WHERE f."TemplateId" = t."Id";
                """);

            migrationBuilder.DropTable(
                name: "CompanyTemplateFiles");

            migrationBuilder.CreateIndex(
                name: "IX_CompanyTemplates_StoredFileName",
                table: "CompanyTemplates",
                column: "StoredFileName",
                unique: true);
        }
    }
}
