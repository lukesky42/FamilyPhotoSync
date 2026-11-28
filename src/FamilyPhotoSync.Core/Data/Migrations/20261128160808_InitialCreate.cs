using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FamilyPhotoSync.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class InitialCreate : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "AndroidDevices",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Name = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    PlatformLabel = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    ProtectedToken = table.Column<string>(type: "TEXT", nullable: false),
                    IsEnabled = table.Column<bool>(type: "INTEGER", nullable: false),
                    RetentionDaysOverride = table.Column<int>(type: "INTEGER", nullable: true),
                    CreatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    LastSeenUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    LastUploadUtc = table.Column<DateTime>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AndroidDevices", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "AppSettings",
                columns: table => new
                {
                    Key = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    Value = table.Column<string>(type: "TEXT", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AppSettings", x => x.Key);
                });

            migrationBuilder.CreateTable(
                name: "IngestLog",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    TimestampUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    Level = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                    Category = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    Message = table.Column<string>(type: "TEXT", maxLength: 1024, nullable: false),
                    Detail = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_IngestLog", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "StagingLedger",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    StagingMappingId = table.Column<int>(type: "INTEGER", nullable: false),
                    SourcePath = table.Column<string>(type: "TEXT", maxLength: 1024, nullable: false),
                    SizeBytes = table.Column<long>(type: "INTEGER", nullable: false),
                    LastWriteUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    ProcessedUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    Outcome = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_StagingLedger", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "StagingMappings",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Name = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    SourceLocalPath = table.Column<string>(type: "TEXT", maxLength: 1024, nullable: false),
                    TargetNasRoot = table.Column<string>(type: "TEXT", maxLength: 1024, nullable: false),
                    TargetDeviceLabel = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    IncludeSubdirectories = table.Column<bool>(type: "INTEGER", nullable: false),
                    PostIngestAction = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    IsEnabled = table.Column<bool>(type: "INTEGER", nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    LastRunUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    LastError = table.Column<string>(type: "TEXT", nullable: true),
                    TotalFilesIngested = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_StagingMappings", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "SyncedAssets",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Sha256Hash = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    SourceLabel = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    OriginalFileName = table.Column<string>(type: "TEXT", maxLength: 255, nullable: false),
                    StoredFileName = table.Column<string>(type: "TEXT", maxLength: 255, nullable: false),
                    RelativePath = table.Column<string>(type: "TEXT", maxLength: 600, nullable: false),
                    FullPath = table.Column<string>(type: "TEXT", maxLength: 1024, nullable: false),
                    SizeBytes = table.Column<long>(type: "INTEGER", nullable: false),
                    MediaKind = table.Column<int>(type: "INTEGER", nullable: false),
                    CapturedAtLocal = table.Column<DateTime>(type: "TEXT", nullable: false),
                    CaptureDateSource = table.Column<int>(type: "INTEGER", nullable: false),
                    Origin = table.Column<int>(type: "INTEGER", nullable: false),
                    DeviceId = table.Column<int>(type: "INTEGER", nullable: true),
                    StagingMappingId = table.Column<int>(type: "INTEGER", nullable: true),
                    SyncedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SyncedAssets", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AndroidDevices_Name",
                table: "AndroidDevices",
                column: "Name",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_IngestLog_TimestampUtc",
                table: "IngestLog",
                column: "TimestampUtc");

            migrationBuilder.CreateIndex(
                name: "IX_StagingLedger_Fingerprint",
                table: "StagingLedger",
                columns: new[] { "StagingMappingId", "SourcePath", "SizeBytes", "LastWriteUtc" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_StagingMappings_Name",
                table: "StagingMappings",
                column: "Name",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SyncedAssets_CapturedAtLocal",
                table: "SyncedAssets",
                column: "CapturedAtLocal");

            migrationBuilder.CreateIndex(
                name: "IX_SyncedAssets_FullPath",
                table: "SyncedAssets",
                column: "FullPath",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SyncedAssets_SourceLabel_Sha256Hash",
                table: "SyncedAssets",
                columns: new[] { "SourceLabel", "Sha256Hash" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SyncedAssets_SyncedAtUtc",
                table: "SyncedAssets",
                column: "SyncedAtUtc");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AndroidDevices");

            migrationBuilder.DropTable(
                name: "AppSettings");

            migrationBuilder.DropTable(
                name: "IngestLog");

            migrationBuilder.DropTable(
                name: "StagingLedger");

            migrationBuilder.DropTable(
                name: "StagingMappings");

            migrationBuilder.DropTable(
                name: "SyncedAssets");
        }
    }
}
