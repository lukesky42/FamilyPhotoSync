using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FamilyPhotoSync.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class StagingMappingFolderAndKeepDays : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "SourceKeepDays",
                table: "StagingMappings",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "TargetSubfolder",
                table: "StagingMappings",
                type: "TEXT",
                maxLength: 200,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "SourceKeepDays",
                table: "StagingMappings");

            migrationBuilder.DropColumn(
                name: "TargetSubfolder",
                table: "StagingMappings");
        }
    }
}
