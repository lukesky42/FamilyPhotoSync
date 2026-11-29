# Project Specification: FamilyPhotoSync (Android + Multi-Folder Desktop Ingestor + .NET Core)

## 1. System Overview
**FamilyPhotoSync** is a self-hosted, local-network photo and video backup platform designed for a household with **3 Android devices** (1 Samsung, 2 Realme) and a desktop PC connected to a **NAS** over SMB.

The system ingests original-quality photos and videos from two mandatory pipelines:
1. **Wi-Fi Android Pipeline:** Custom Android clients on the 3 family phones run daily at a scheduled hour, stream raw media to a **.NET 10 (LTS)** background service, verify integrity via SHA-256, and silently delete verified local files older than *N* days.
2. **Multi-Folder Desktop Staging Ingestor (Mandatory):** The .NET 10 service continuously monitors multiple configured local folders (e.g., iCloud for Windows, Dropbox, manual camera imports) and routes each source folder to its mapped NAS target.

Both pipelines share the same atomic `.tmp` staging writer, SHA-256 deduplicator, `{YYYY}/{MM}/{DD}/{DeviceName}` directory router, SQLite catalog, Web Admin UI, and daily email digest.

---

## 2. Technology Stack

### 2.1 Backend Server & Web Admin UI (.NET 10 LTS)
- **Framework:** ASP.NET Core 10 Web API + `BackgroundService` workers.
- **Hosting:** Native Windows Service (`Microsoft.Extensions.Hosting.WindowsServices`) or Linux `systemd` daemon.
- **Database:** SQLite via Entity Framework Core (`FamilyPhotoSync.db` stored on the PC's local SSD/NVMe for reliable file locking, never on the SMB share).
- **Web Admin Frontend:** Razor Pages or Blazor Web App served by Kestrel on `http://0.0.0.0:5080`.
- **Credential Encryption:** ASP.NET Core Data Protection (`IDataProtector`) for encrypting SMB and SMTP passwords at rest.
- **EXIF Parsing:** `MetadataExtractor` NuGet package (`ExifSubIFDDirectory.TagDateTimeOriginal`).
- **Email Service:** `MailKit` (SMTP with STARTTLS/SSL).

### 2.2 Android Client (Native Kotlin — 3 Devices)
- **Language & UI:** Kotlin + Jetpack Compose (Material 3) + CameraX/MLKit (or ZXing) for QR-code onboarding.
- **Networking:** OkHttp 4 (streaming request bodies for 4K videos without buffering in RAM) + Retrofit + Kotlinx Serialization.
- **Background Execution:** `WorkManager` (`PeriodicWorkRequest` aligned to `PreferredSyncHour` with `NetworkType.UNMETERED`) promoted to a **Foreground Service** (`ServiceInfo.FOREGROUND_SERVICE_TYPE_DATA_SYNC`).
- **Media Access:** Android `MediaStore` API (`MediaStore.Images` & `MediaStore.Video`) with `MediaStore.setRequireOriginal(uri)`.

---

## 3. NAS SMB Authentication Policy & Storage Rules

### 3.1 SMB Connection & Authentication Policy (`NasSmbPolicy`)
All NAS access must go through an `ISmbSessionManager` service rather than raw unauthenticated `System.IO` calls:
- **UNC Paths Only:** Mapped drive letters (`Z:\`) are forbidden; all targets must use UNC format (`\\{Host}\{ShareName}\...`, e.g., `\\192.168.1.50\FamilyPhotos`).
- **Explicit SMB Credentials:** Configured in `appsettings.json` (`NasSmbPolicy`) and overrideable via the Web Admin UI:
  - `Host`: NAS IP or hostname (e.g., `192.168.1.50`)
  - `ShareName`: SMB share name (e.g., `FamilyPhotos`)
  - `Domain`: Optional workgroup/domain (nullable)
  - `Username`: Dedicated NAS service account username
  - `EncryptedPassword`: Password encrypted via `IDataProtector` (plain password supported in initial `appsettings.json` bootstrap and migrated/masked in UI)
  - `ReconnectOnFailure`: `true` (default)
- **Session Lifecycle & Auto-Recovery:**
  - On service startup and prior to any upload or staging-ingest batch, `ISmbSessionManager.EnsureConnectedAsync()` checks write access to the target share.
  - On Windows, it invokes Win32 `WNetAddConnection2` (`mpr.dll`, `RESOURCETYPE_DISK`) to bind the SMB credentials to the Windows Service logon session.
  - If an idle SMB session times out (`ERROR_SESSION_CREDENTIAL_CONFLICT` or network disconnect), the manager tears down the stale handle via `WNetCancelConnection2` and re-establishes authentication automatically.
- **Security Rules:**
  - Never write SMB passwords to logs, exception messages, SQLite, or email reports.
  - Always mask passwords (`••••••••`) in Web UI forms and API responses.

### 3.2 Target Folder Hierarchy
Files from both Android clients and Desktop Staging Mappings are organized using the media's **EXIF Creation Date** (`DateTimeOriginal`, falling back to file creation/modification timestamp if EXIF is missing):

`{TargetNasRoot}\{YYYY}\{MM}\{DD}\{DeviceOrSourceLabel}\{OriginalFileName}`

**Example:**
`\\192.168.1.50\FamilyPhotos\2026\11\28\LucaPhone\20261128_143210.jpg`
`\\192.168.1.50\FamilyPhotos\2026\11\28\iPhone13Pro\IMG_4821.HEIC`

### 3.3 Atomic Writes, Integrity & Deduplication
1. **Staging Write:** Stream file bytes to `{TargetNasRoot}\.staging\{Guid}.tmp` while computing a streaming **SHA-256** hash.
2. **Hash Verification:** For Android uploads, verify computed SHA-256 equals `X-Sha256` (return `422 Unprocessable Entity` and delete `.tmp` on mismatch).
3. **Deduplication & Name Collisions:**
   - If `{OriginalFileName}` already exists at the destination path (or same `(DeviceOrSourceLabel, Sha256Hash)` is already recorded in `SyncedAssets`), delete `.tmp` and skip.
   - If `{OriginalFileName}` exists at the destination path with a **different** SHA-256 hash, rename to `{FileNameWithoutExt}_{ShortHash6}{Ext}`.
4. **Atomic Commit:** Move `.tmp` to the final NAS path and persist the record in SQLite `SyncedAssets`.

---

## 4. Mandatory Multi-Folder Desktop Staging Ingestor (`StagingIngestWorker`)

### 4.1 Configuration (`appsettings.json` & Web Admin UI)
The service loads an array of `StagingMappings` (seeded from `appsettings.json` on first boot and managed dynamically in SQLite + Web UI):

```json
{
  "NasSmbPolicy": {
    "Host": "192.168.1.50",
    "ShareName": "FamilyPhotos",
    "Domain": "",
    "Username": "photosync_svc",
    "Password": "CHANGE_ME",
    "HealthCheckIntervalMinutes": 15
  },
  "StagingIngest": {
    "PollingIntervalSeconds": 30,
    "FileSettleDelaySeconds": 8,
    "AllowedExtensions": [".jpg", ".jpeg", ".png", ".heic", ".heif", ".dng", ".raw", ".mp4", ".mov", ".3gp", ".mkv"],
    "Mappings": [
      {
        "Name": "iPhone13Pro-iCloud",
        "SourceLocalPath": "C:\\PhotoSyncStaging\\iPhone13Pro",
        "TargetNasRoot": "\\\\192.168.1.50\\FamilyPhotos",
        "TargetDeviceLabel": "iPhone13Pro",
        "TargetSubfolder": "Family/iPhone13Pro",
        "SourceKeepDays": 30,
        "IncludeSubdirectories": true,
        "PostIngestAction": "DeleteSource",
        "IsEnabled": true
      },
      {
        "Name": "Dropbox-CameraUploads",
        "SourceLocalPath": "D:\\Dropbox\\Camera Uploads",
        "TargetNasRoot": "\\\\192.168.1.50\\FamilyPhotos",
        "TargetDeviceLabel": "DropboxArchive",
        "TargetSubfolder": "",
        "SourceKeepDays": 0,
        "IncludeSubdirectories": false,
        "PostIngestAction": "KeepSource",
        "IsEnabled": true
      }
    ]
  }
}