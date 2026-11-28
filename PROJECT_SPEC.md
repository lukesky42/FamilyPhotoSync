# Project Specification: FamilyPhotoSync (Android + .NET Core)

## 1. System Overview
**FamilyPhotoSync** is a self-hosted, local-network photo and video backup solution designed for a household with **3 Android devices** (1 Samsung, 2 Realme) and a Windows/Linux desktop machine connected to a **NAS**.

The Android client runs on a daily schedule over local Wi-Fi, streams original-quality photos and videos to a **.NET 10 (LTS)** background service on the desktop PC, verifies byte-level integrity via SHA-256, organizes files into a `{YYYY}/{MM}/{DD}/{DeviceName}` directory hierarchy on the NAS, silently removes verified local media older than *N* days, exposes a web administration UI, and emails a daily sync report.

---

## 2. Technology Stack

### 2.1 Backend Server & Web Admin UI (.NET 10 LTS)
- **Framework:** ASP.NET Core 10 Web API + `BackgroundService` worker.
- **Hosting:** Runs as a native Windows Service (`Microsoft.Extensions.Hosting.WindowsServices`) or Linux `systemd` daemon.
- **Database:** SQLite via Entity Framework Core (`FamilyPhotoSync.db` stored locally on the desktop PC's internal drive for fast transactional locking, never on the SMB/NAS share).
- **Web Admin Frontend:** Razor Pages or Blazor Web App served by Kestrel on `http://0.0.0.0:5080`.
- **EXIF Parsing:** `MetadataExtractor` NuGet package (reads `ExifSubIFDDirectory.TagDateTimeOriginal`).
- **Email Service:** `MailKit` (SMTP with STARTTLS/SSL).

### 2.2 Android Client (Native Kotlin)
- **Language & UI:** Kotlin + Jetpack Compose (Material 3) + CameraX/MLKit (or ZXing) for QR-code onboarding.
- **Networking:** OkHttp 4 (streaming request bodies for large 4K videos without loading files into RAM) + Retrofit + Kotlinx Serialization.
- **Background Execution:** `WorkManager` (`PeriodicWorkRequest` aligned to `PreferredSyncHour` with `NetworkType.UNMETERED` constraint) promoted to a **Foreground Service** (`ServiceInfo.FOREGROUND_SERVICE_TYPE_DATA_SYNC`) during active transfers.
- **Media Access:** Android `MediaStore` API (`MediaStore.Images` & `MediaStore.Video`) with `MediaStore.setRequireOriginal(uri)`.

---

## 3. NAS Storage & Directory Rules

### 3.1 Target Folder Hierarchy
Files are routed using the media's **EXIF Date Taken** (`DateTimeOriginal` in local capture time, falling back to `MediaStore.MediaColumns.DATE_ADDED` / file modified timestamp if EXIF is missing):

`{NasRootPath}/{YYYY}/{MM}/{DD}/{DeviceName}/{OriginalFileName}`

**Example:**
`\\192.168.1.50\FamilyPhotos\2026\11\28\LucaPhone\20261128_143210.jpg`

### 3.2 Atomic Writes & Collision Handling
1. **Staging Write:** Incoming upload streams are written first to `{NasRootPath}/.staging/{SessionId}_{Guid}.tmp` while computing a streaming **SHA-256** hash.
2. **Integrity Verification:** The server compares the computed SHA-256 against the client's `X-Sha256` header. On mismatch, the `.tmp` file is deleted and `422 Unprocessable Entity` is returned.
3. **Deduplication & Collisions:**
   - If `{OriginalFileName}` already exists at the destination path with the **same** SHA-256 hash, discard `.tmp` and return `200 OK` (already synced).
   - If `{OriginalFileName}` already exists with a **different** SHA-256 hash (e.g., burst photo or edited copy), rename to `{FileNameWithoutExt}_{ShortHash6}{Ext}`.
4. **Commit:** Atomically move `.tmp` to the final NAS path and insert the record into SQLite `SyncedAssets`.

### 3.3 Optional Desktop Staging Ingestor (For Single iPhone / Camera Imports)
- A background watcher (`StagingIngestWorker`) monitors an optional local folder `{DesktopStagingPath}/{DeviceName}` (e.g., synced from iCloud for Windows or Dropbox).
- Any file dropped there is processed through the exact same EXIF router, SHA-256 deduplicator, SQLite catalog, and daily email report.

---

## 4. Database Schema (SQLite)

### `Devices`
| Column | Type | Description |
| :--- | :--- | :--- |
| `Id` | `TEXT` (UUID, PK) | Unique device identifier |
| `Name` | `TEXT` (Unique) | Folder & display name (e.g., `LucaPhone`, `WifeRealme`, `KidRealme`) |
| `ApiKeyHash` | `TEXT` | SHA-256 hash of the device's bearer API key |
| `RetentionDays` | `INT` | Auto-delete local files older than `N` days (`0` = disabled) |
| `PreferredSyncHour` | `INT` | Local hour (0–23) when daily sync should trigger |
| `PreferredSyncMinute` | `INT` | Local minute (0–59) when daily sync should trigger |
| `LastSyncAtUtc` | `TEXT?` | Timestamp of last completed sync session |
| `LastAppVersion` | `TEXT?` | Reported Android APK version string |
| `IsEnabled` | `INT` (Bool) | Enable or pause syncing for this device |

### `SyncedAssets`
| Column | Type | Description |
| :--- | :--- | :--- |
| `Id` | `INTEGER` (PK) | Auto-increment row ID |
| `DeviceId` | `TEXT` (FK) | References `Devices.Id` |
| `MediaStoreId` | `INTEGER` | Android `MediaStore._ID` |
| `OriginalFileName` | `TEXT` | Original filename on device |
| `Sha256Hash` | `TEXT` (Indexed) | Hex SHA-256 of original file bytes |
| `FileSizeBytes` | `INTEGER` | Exact byte size |
| `CapturedAtUtc` | `TEXT` | EXIF / capture timestamp (ISO 8601) |
| `NasRelativePath` | `TEXT` | Relative path under `NasRootPath` |
| `UploadedAtUtc` | `TEXT` | Server verification timestamp |
| `DeletedOnDeviceAtUtc` | `TEXT?` | Populated once Android confirms local deletion |

### `SyncSessions`
| Column | Type | Description |
| :--- | :--- | :--- |
| `Id` | `TEXT` (UUID, PK) | Session identifier |
| `DeviceId` | `TEXT` (FK) | References `Devices.Id` |
| `TriggerType` | `TEXT` | `Scheduled` or `Manual` |
| `StartedAtUtc` | `TEXT` | Session start timestamp |
| `EndedAtUtc` | `TEXT?` | Session completion timestamp |
| `FilesUploaded` | `INTEGER` | New photos/videos written to NAS |
| `FilesSkipped` | `INTEGER` | Already-backed-up items skipped |
| `FilesDeletedOnPhone` | `INTEGER` | Expired local files purged from phone |
| `BytesTransferred` | `INTEGER` | Total bytes uploaded |
| `Status` | `TEXT` | `Running`, `Completed`, `PartialError`, `Failed` |
| `ErrorDetailsJson` | `TEXT` | JSON array of per-file error entries |

---

## 5. REST API Contract

All `/api/v1/*` endpoints require header `X-Device-Key: <RawApiKey>`.

1. **`POST /api/v1/sessions/start`**
   - **Body:** `{ "appVersion": "1.0.0", "triggerType": "Scheduled" }`
   - **Response:** `{ "sessionId": "uuid", "deviceName": "LucaPhone", "retentionDays": 30, "preferredSyncHour": 22, "preferredSyncMinute": 0 }`
2. **`POST /api/v1/assets/check-batch`**
   - **Body:** `{ "hashes": ["sha256_a", "sha256_b"] }`
   - **Response:** `{ "missingHashes": ["sha256_b"] }` (allows Android to skip uploading duplicates before sending bytes).
3. **`POST /api/v1/assets/upload`**
   - **Headers:** `X-Session-Id`, `X-MediaStore-Id`, `X-File-Name`, `X-Captured-At-Utc`, `X-Sha256`
   - **Body:** `application/octet-stream` (raw unencoded file bytes streamed directly from Android `ContentResolver`).
   - **Response:** `201 Created` (new file saved) or `200 OK` (duplicate hash confirmed).
4. **`GET /api/v1/assets/eligible-for-deletion`**
   - Returns `{ "mediaStoreIds": [10421, 10425, ...] }` where `DeviceId` matches, `RetentionDays > 0`, `CapturedAtUtc < (UtcNow - RetentionDays)`, `DeletedOnDeviceAtUtc IS NULL`, and the file is verified present in `SyncedAssets`.
5. **`POST /api/v1/assets/confirm-deleted`**
   - **Body:** `{ "sessionId": "uuid", "deletedMediaStoreIds": [10421, 10425] }`
   - Updates `DeletedOnDeviceAtUtc` and increments `SyncSessions.FilesDeletedOnPhone`.
6. **`POST /api/v1/sessions/{sessionId}/complete`**
   - **Body:** `{ "status": "Completed", "filesSkipped": 14, "errors": [] }`
   - Marks session finished and updates `Devices.LastSyncAtUtc`.
7. **`GET /app/latest.apk`** (Unauthenticated local LAN endpoint)
   - Serves the latest Android APK from `{AppBaseDir}/apk/FamilyPhotoSync.apk` for easy updates on all 3 phones.

---

## 6. Android Client Architecture & Permissions

### 6.1 Required `AndroidManifest.xml` Permissions
- `INTERNET`, `ACCESS_NETWORK_STATE`, `ACCESS_WIFI_STATE`
- `READ_MEDIA_IMAGES`, `READ_MEDIA_VIDEO` (API 33+)
- `READ_EXTERNAL_STORAGE` (`maxSdkVersion="32"`)
- `ACCESS_MEDIA_LOCATION` (prevents GPS EXIF stripping)
- `MANAGE_EXTERNAL_STORAGE` (enables silent background deletion of verified old media)
- `FOREGROUND_SERVICE`, `FOREGROUND_SERVICE_DATA_SYNC`, `POST_NOTIFICATIONS`
- `REQUEST_IGNORE_BATTERY_OPTIMIZATIONS`, `RECEIVE_BOOT_COMPLETED`

### 6.2 Onboarding & Permission Checklist Screen
When installed on a new phone, the home screen displays:
1. **QR Code Scanner** (scans server URL + Device Name + API Key generated by the Web Admin UI).
2. **Guided Permission Checklist** with one-tap deep links to Android Settings:
   - Photos & Videos Access (`READ_MEDIA_IMAGES` / `READ_MEDIA_VIDEO` + `ACCESS_MEDIA_LOCATION`)
   - All Files Access (`ACTION_MANAGE_APP_ALL_FILES_ACCESS_PERMISSION`) for silent auto-cleanup
   - Unrestricted Battery Usage (`ACTION_REQUEST_IGNORE_BATTERY_OPTIMIZATIONS`) — critical for Samsung One UI & Realme UI
3. **"Sync Now" Button** + live progress indicator + last sync summary card.

### 6.3 Sync Execution Pipeline (`PhotoSyncWorker`)
1. Verify device is connected to Wi-Fi (`TRANSPORT_WIFI`) and server `/health` endpoint responds within 3 seconds (if PC is asleep/unreachable, exit gracefully and retry with exponential backoff).
2. Call `POST /api/v1/sessions/start` to retrieve up-to-date `retentionDays` and schedule settings (if the user changed `PreferredSyncHour` in the Web UI, reschedule the next `WorkManager` run automatically).
3. Query `MediaStore` (Camera `DCIM/` and `Pictures/` folders, plus optional user-selected folders like WhatsApp Images/Videos) ordered oldest-first.
4. Compute SHA-256 in batches of 100 files and call `POST /api/v1/assets/check-batch`.
5. Stream each missing file via `MediaStore.setRequireOriginal(uri)` to `POST /api/v1/assets/upload` while updating the foreground notification (`Uploading 12/84: VID_20261128.mp4`).
6. If `retentionDays > 0`: fetch `GET /api/v1/assets/eligible-for-deletion`, verify the file still exists locally, delete it via `ContentResolver.delete()` / `File.delete()`, and report deleted IDs to `POST /api/v1/assets/confirm-deleted`.
7. Call `POST /api/v1/sessions/{sessionId}/complete`.

---

## 7. Web Administration Interface (`http://<pc-ip>:5080`)
Protected by cookie-based Admin Login (username/password stored in `appsettings.json` / SQLite):
- **Dashboard:** NAS connection & write-test status, available NAS disk space, per-device last sync status badges, and recent transfer activity.
- **Devices:** Create/edit devices (`LucaPhone`, etc.), set per-device `RetentionDays` and `PreferredSyncHour:Minute`, rotate API keys, and display a **Setup QR Code** (`{"serverUrl":"http://192.168.1.100:5080","apiKey":"..."}`).
- **Storage & Staging:** Configure `NasRootPath` (UNC path e.g. `\\192.168.1.50\Photos`), verify folder permissions, and optionally enable the desktop staging watcher for non-Android imports.
- **Notifications (SMTP):** Configure SMTP server, port, TLS, credentials, recipient emails, and daily digest send time (plus a **"Send Test Email"** button).
- **Session History:** Filterable table of all `SyncSessions` with expandable error logs.

---

## 8. Daily Email Report Specification
Sent automatically via `MailKit` once per day (e.g., 30 minutes after the latest device's `PreferredSyncHour`):
- **Subject:** `[FamilyPhotoSync] Daily Report — {YYYY-MM-DD} ({TotalUploaded} new, {TotalDeleted} cleaned)`
- **Body (HTML + Plain Text):**
  - **NAS Health:** Path, online status, free space remaining (GB/TB).
  - **Device Breakdown Table:**
    - Device Name (`LucaPhone`, `Realme1`, `Realme2`, plus optional `iPhone13Pro` staging)
    - Last Sync Time & Status (`Success` / `No Sync > 48h Warning` / `Errors`)
    - New Photos & Videos Uploaded
    - Total Data Transferred (MB/GB)
    - Duplicates Skipped
    - Old Files Deleted from Phone (`RetentionDays` rule)
  - **Error Section:** Lists any failed filenames and reasons if `Status != Completed`.

---

## 9. Agent Implementation Plan (VS Code + DeepSeek Pro)

- **Step 1 — Solution & Backend Core (`FamilyPhotoSync.Server`):**
  Create .NET 10 Web API + Windows Service project, EF Core SQLite context, API key middleware, streaming `.tmp` + SHA-256 upload endpoint, EXIF date router (`MetadataExtractor`), and `StagingIngestWorker`.
- **Step 2 — Web Admin UI & MailKit Reporter:**
  Add Razor/Blazor admin pages, QR code generator (`QRCoder` NuGet), NAS health checker, and scheduled daily `MailKit` HTML report worker.
- **Step 3 — Android App (`FamilyPhotoSync.Android`):**
  Scaffold Kotlin + Jetpack Compose project, QR onboarding & permission checklist screen, `MediaStore` original-byte scanner, OkHttp streaming uploader, `WorkManager` + Foreground Service scheduler, and silent retention cleaner.
- **Step 4 — Deployment Scripts:**
  Provide a PowerShell script to install/start the .NET service on Windows (configured to run under a user account with NAS SMB access) and build the release-signed `.apk` into `wwwroot/app/latest.apk`.
