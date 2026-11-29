# Database

SQLite catalog, created and upgraded with EF Core migrations at startup. It lives on **local**
storage (`Server:DatabaseDirectory`, default `%ProgramData%\FamilyPhotoSync\data\FamilyPhotoSync.db`),
never on the SMB share.

DbContext: [`FamilyPhotoSyncDbContext`](../src/FamilyPhotoSync.Core/Data/FamilyPhotoSyncDbContext.cs) ·
Entities: [`Entities.cs`](../src/FamilyPhotoSync.Core/Data/Entities.cs) ·
Migrations: [`Data/Migrations`](../src/FamilyPhotoSync.Core/Data/Migrations)

## Tables

### `SyncedAssets` — one row per archived file

| Column | Type | Notes |
| --- | --- | --- |
| `Id` | INTEGER | PK, auto-increment |
| `Sha256Hash` | TEXT(64) | Lower-case hex of the stored bytes |
| `SourceLabel` | TEXT(128) | Device name or mapping label — the duplicate-detection scope |
| `OriginalFileName` | TEXT(255) | Name as supplied |
| `StoredFileName` | TEXT(255) | Name on disk (differs on collision) |
| `RelativePath` | TEXT(600) | `2026/11/LucaPhone/IMG_0001.jpg` (forward slashes; month layout) |
| `FullPath` | TEXT(1024) | Full UNC path |
| `SizeBytes` | INTEGER | |
| `MediaKind` | INTEGER | `0` Photo, `1` Video |
| `CapturedAtLocal` | TEXT | Wall clock, used for folders |
| `CaptureDateSource` | INTEGER | `0` Exif, `1` ClientProvided, `2` FileCreated, `3` FileModified, `4` Unknown |
| `Origin` | INTEGER | `0` AndroidUpload, `1` StagingIngest |
| `DeviceId` | INTEGER? | `AndroidDevices.Id` when uploaded |
| `StagingMappingId` | INTEGER? | `StagingMappings.Id` when ingested |
| `SyncedAtUtc` | TEXT | When committed |

Indexes: unique `(SourceLabel, Sha256Hash)`, unique `FullPath`, `CapturedAtLocal`, `SyncedAtUtc`.

### `AndroidDevices`

| Column | Type | Notes |
| --- | --- | --- |
| `Id` | INTEGER | PK |
| `Name` | TEXT(128) | Unique; device identity |
| `PlatformLabel` | TEXT(128) | Free text (e.g. "Samsung Galaxy S23") |
| `ProtectedToken` | TEXT | Data Protection ciphertext of the 64-hex token |
| `IsEnabled` | INTEGER | Disabled devices get `401` |
| `RetentionDaysOverride` | INTEGER? | Wins over `AndroidClientPolicy:RetentionDays` |
| `TargetSubfolder` | TEXT(200) | Folder under `{yyyy}/{MM}`; `NULL` = the device name, `''` = month root. Validated by `ArchivePathBuilder.NormalizeSubfolder` |
| `TargetNasRoot` | TEXT(1024)? | Optional full archive root for this device (UNC); `NULL` = the global `NasSmbPolicy` share |
| `ScheduleEnabled` | INTEGER | Server side of the automatic-backup switch (default `0` = manual only) |
| `ScheduleFrequency` | TEXT(16) | `Daily` / `Weekly` (stored as text, default `Daily`) |
| `ScheduleHour` | INTEGER | Local hour on the phone, `0`–`23` (default `2`) |
| `ScheduleMinute` | INTEGER | `0`–`59` (default `0`) |
| `ScheduleDayOfWeek` | INTEGER | `0` = Sunday … `6` = Saturday, used by `Weekly` (default `0`) |
| `CreatedUtc`, `LastSeenUtc?`, `LastUploadUtc?` | TEXT | |

Index: unique `Name`.

`TargetSubfolder` is independent from `Name`: renaming a device does not move files, and two devices may
point at the same folder. `TargetNasRoot` is optional: when set it replaces the global share root for
that device only (`{TargetNasRoot}\{yyyy}\{MM}\{TargetSubfolder}`); blank keeps following the share
configured in Settings.

### `StagingMappings`

| Column | Type | Notes |
| --- | --- | --- |
| `Id` | INTEGER | PK |
| `Name` | TEXT(128) | Unique |
| `SourceLocalPath` | TEXT(1024) | Local folder on the PC |
| `TargetNasRoot` | TEXT(1024) | UNC root |
| `TargetDeviceLabel` | TEXT(128) | Source identity and default target folder |
| `TargetSubfolder` | TEXT(200)? | Optional archive folder; null follows the label, empty means date folder root |
| `SourceKeepDays` | INTEGER | Minimum age of the source file before post-ingest deletion |
| `IncludeSubdirectories` | INTEGER | |
| `PostIngestAction` | TEXT(32) | `KeepSource` / `DeleteSource` (stored as text) |
| `IsEnabled` | INTEGER | |
| `CreatedUtc` | TEXT | |
| `LastRunUtc` | TEXT? | Last pass |
| `LastError` | TEXT? | Cleared on the next successful edit/save |
| `TotalFilesIngested` | INTEGER | Counter, incremented by `Stored` results |

Index: unique `Name`.

### `StagingLedger` — processed-file fingerprints

| Column | Type | Notes |
| --- | --- | --- |
| `Id` | INTEGER | PK |
| `StagingMappingId` | INTEGER | Owning mapping |
| `SourcePath` | TEXT(1024) | Full local path |
| `SizeBytes` | INTEGER | |
| `LastWriteUtc` | TEXT | Truncated to milliseconds to match SQLite precision |
| `ProcessedUtc` | TEXT | When processed |
| `Outcome` | TEXT(32) | `Stored` or `Duplicate` |

Index: unique `(StagingMappingId, SourcePath, SizeBytes, LastWriteUtc)`.
Rows older than **180 days** are deleted at the start of each full pass.

### `IngestLog` — Activity page

| Column | Type | Notes |
| --- | --- | --- |
| `Id` | INTEGER | PK |
| `TimestampUtc` | TEXT | Indexed |
| `Level` | TEXT(16) | `Information`, `Warning`, `Error` |
| `Category` | TEXT(32) | `Staging`, `Android`, `Nas`, `Digest`, `System` |
| `Message` | TEXT(1024) | |
| `Detail` | TEXT? | Path or error detail (never a secret) |

There is no automatic pruning — see [operations.md](./operations.md#housekeeping).

### `AppSettings` — UI overrides

| Column | Type | Notes |
| --- | --- | --- |
| `Key` | TEXT(128) | PK, e.g. `NasSmb.Host` |
| `Value` | TEXT | Encrypted values for `*.PasswordProtected` |
| `UpdatedUtc` | TEXT | |

## Entity relationships

```mermaid
erDiagram
    AndroidDevices ||--o{ SyncedAssets : "DeviceId"
    StagingMappings ||--o{ SyncedAssets : "StagingMappingId"
    StagingMappings ||--o{ StagingLedger : "StagingMappingId"
```

Foreign keys are **not** declared: the columns are historical references, so deleting a device or a
mapping never touches archived rows (and never cascades). The Web UI shows the history unaffected.

## Migrations

Applied automatically on startup (`DatabaseBootstrapper` → `Database.MigrateAsync`), and by the test
fixture, so a broken migration fails `dotnet test`.

```powershell
dotnet tool restore
dotnet dotnet-ef migrations add <Name> --project src\FamilyPhotoSync.Core --startup-project src\FamilyPhotoSync.Core --output-dir Data\Migrations
dotnet dotnet-ef migrations list --project src\FamilyPhotoSync.Core --startup-project src\FamilyPhotoSync.Core
```

Current migrations: `InitialCreate`, `DeviceTargetsAndSchedules` (visible in `__EFMigrationsHistory`).

The design-time factory
([`FamilyPhotoSyncDbContextFactory`](../src/FamilyPhotoSync.Core/Data/FamilyPhotoSyncDbContextFactory.cs))
uses a throwaway `design-time.db`; it is git-ignored.

> Databases created by an older build that used `EnsureCreated` have no migrations history. Delete
> `FamilyPhotoSync.db*` once and let the service recreate it — files on the NAS are not affected, but
> the catalog (dedup history, device/mapping rows) is lost.

## Inspecting and querying

```powershell
$db = "$env:ProgramData\FamilyPhotoSync\data\FamilyPhotoSync.db"
python -c "import sqlite3,sys; c=sqlite3.connect(sys.argv[1]); print(c.execute('select count(*) from SyncedAssets').fetchone())" $db
```

Useful queries:

```sql
-- ingest volume per label for the last 7 days
SELECT SourceLabel, COUNT(*) AS Files, SUM(SizeBytes)/1048576 AS MiB
FROM SyncedAssets
WHERE SyncedAtUtc >= datetime('now', '-7 days')
GROUP BY SourceLabel ORDER BY Files DESC;

-- files whose capture date came from a fallback (metadata problems)
SELECT COUNT(*) FROM SyncedAssets WHERE CaptureDateSource IN (2,3,4);

-- mapping health
SELECT Name, IsEnabled, LastRunUtc, LastError, TotalFilesIngested FROM StagingMappings;

-- recent errors
SELECT TimestampUtc, Category, Message FROM IngestLog
WHERE Level = 'Error' ORDER BY TimestampUtc DESC LIMIT 20;
```

`SyncedAtUtc`, `TimestampUtc`, `ProcessedUtc` and `CreatedUtc` are ISO-8601 text; `datetime('now')`
comparisons assume the same UTC basis.

## Backup and retention

| Object | Location | Backup |
| --- | --- | --- |
| Catalog | `FamilyPhotoSync.db` (+ `-wal`, `-shm`) | Stop the service, copy all three files |
| Key ring | `Server:DataProtectionKeyDirectory` | Copy with the catalog — without it the stored secrets and device tokens are unreadable |
| Archive | NAS share | Independent of the catalog; the catalog is metadata only |

Restore = put both back in the configured locations and start the service; no import step.
Details: [operations.md](./operations.md#backup-and-restore).

Without a catalog backup the metadata can be rebuilt from the archive: re-running the phones and the
staging mappings re-verifies each file against the destination content and recreates the
`SyncedAssets` rows (no bytes are copied). Device rows and their tokens cannot be recovered this way —
re-enrol and rotate.
