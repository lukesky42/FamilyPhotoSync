using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FamilyPhotoSync.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class DeviceTargetNasRoot : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "TargetNasRoot",
                table: "AndroidDevices",
                type: "TEXT",
                maxLength: 1024,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "TargetNasRoot",
                table: "AndroidDevices");
        }
    }
}
