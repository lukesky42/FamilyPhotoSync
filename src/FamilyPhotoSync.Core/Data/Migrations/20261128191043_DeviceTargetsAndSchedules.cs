using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FamilyPhotoSync.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class DeviceTargetsAndSchedules : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "ScheduleDayOfWeek",
                table: "AndroidDevices",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<bool>(
                name: "ScheduleEnabled",
                table: "AndroidDevices",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "ScheduleFrequency",
                table: "AndroidDevices",
                type: "TEXT",
                maxLength: 16,
                nullable: false,
                defaultValue: "Daily");

            migrationBuilder.AddColumn<int>(
                name: "ScheduleHour",
                table: "AndroidDevices",
                type: "INTEGER",
                nullable: false,
                defaultValue: 2);

            migrationBuilder.AddColumn<int>(
                name: "ScheduleMinute",
                table: "AndroidDevices",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "TargetSubfolder",
                table: "AndroidDevices",
                type: "TEXT",
                maxLength: 200,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ScheduleDayOfWeek",
                table: "AndroidDevices");

            migrationBuilder.DropColumn(
                name: "ScheduleEnabled",
                table: "AndroidDevices");

            migrationBuilder.DropColumn(
                name: "ScheduleFrequency",
                table: "AndroidDevices");

            migrationBuilder.DropColumn(
                name: "ScheduleHour",
                table: "AndroidDevices");

            migrationBuilder.DropColumn(
                name: "ScheduleMinute",
                table: "AndroidDevices");

            migrationBuilder.DropColumn(
                name: "TargetSubfolder",
                table: "AndroidDevices");
        }
    }
}
