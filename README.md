# FamilyPhotoSync

Self-hosted photo and video backup for a household: three Android phones push original-quality
media over Wi-Fi to a .NET 10 background service, and a desktop staging ingestor routes local
folders (iCloud for Windows, Dropbox, camera imports) to the NAS. Both pipelines share the same
atomic staging writer, SHA-256 deduplicator, `{YYYY}/{MM}/<target folder>` router, SQLite
catalog, admin UI (application password), daily e-mail digest and a public gallery for browsing the
archive from any browser. See [PROJECT_SPEC.md](./PROJECT_SPEC.md).

📚 **Full documentation: [doc/](./doc/README.md)** — [usage guide](./doc/usage.md),
[configuration](./doc/configuration.md), [architecture](./doc/architecture.md),
[API](./doc/server-api.md), [Android client](./doc/android-client.md), [operations](./doc/operations.md),
[troubleshooting](./doc/troubleshooting.md).

## Status

| Area | State |
| --- | --- |
| .NET 10 service, SQLite catalog, SMB session manager | implemented |
| EF Core migrations for the catalog | implemented |
| Desktop staging ingestor (`StagingIngestWorker`) | implemented |
| Android sync API + QR onboarding | implemented |
| Per-device target folder + schedule (daily/weekly, server side) | implemented |
| Monthly archive layout `{YYYY}/{MM}` | implemented (default; `Day` layout still available) |
| Admin UI (Razor Pages, `http://0.0.0.0:5080`) behind an application password | implemented |
| Public gallery with thumbnails, preview and download | implemented || Daily e-mail digest (MailKit) | implemented |
| Kotlin Android client (`android/`, Compose + WorkManager) | implemented, APK builds, JVM tests + lint green |

## Layout

```
src/FamilyPhotoSync.Core      Domain, EF Core catalog, storage pipeline, SMB, settings, e-mail
src/FamilyPhotoSync.Server    ASP.NET Core host: Razor Pages UI, Android API, background workers
android/                      Kotlin client: Compose UI, WorkManager + foreground data-sync upload
tests/FamilyPhotoSync.Tests   xUnit tests (pipeline, path rules, API integration)
doc/                          full documentation (usage, configuration, architecture, API, ops…)
```

Key types:

- [`AssetStorageService`](./src/FamilyPhotoSync.Core/Storage/AssetStorageService.cs) — `.staging`
  write + streaming SHA-256, hash verification, dedup, collision rename, atomic commit.
- [`ArchivePathBuilder`](./src/FamilyPhotoSync.Core/Storage/ArchivePathBuilder.cs) — month/day layout and
  per-device target-folder validation.
- [`ISmbSessionManager`](./src/FamilyPhotoSync.Core/Smb/ISmbSessionManager.cs) — `WNetAddConnection2`
  credential binding with stale-session recovery; passwords are masked in `ToString()`.
- [`StagingIngestRunner`](./src/FamilyPhotoSync.Core/Services/StagingIngestRunner.cs) — one pass
  over all enabled mappings (settle delay, ledger, post-ingest action).
- [`SyncApi`](./src/FamilyPhotoSync.Server/Api/SyncApi.cs) — Android upload/verify/policy/heartbeat.
- [`AdminAuthRequirement`](./src/FamilyPhotoSync.Server/Infrastructure/AdminAuthRequirement.cs) — fallback
  authorization policy that puts the whole admin UI behind `AdminAuth`.
- [`ArchiveBrowser`](./src/FamilyPhotoSync.Server/Infrastructure/ArchiveBrowser.cs) / [`GalleryApi`](./src/FamilyPhotoSync.Server/Api/GalleryApi.cs)
  — sandboxed NAS reads, thumbnails and downloads for the public gallery.
- [`SyncEngine`](./android/app/src/main/java/net/familyphotosync/app/sync/SyncEngine.kt) — phone-side
  policy → scan → hash/verify → streaming upload → ledger.
- [`SchedulePlanner`](./android/app/src/main/java/net/familyphotosync/app/work/SchedulePlanner.kt) —
  daily/weekly next-run arithmetic for the server-defined schedule.
- [`QrScannerView`](./android/app/src/main/java/net/familyphotosync/app/ui/QrScannerView.kt) —
  CameraX + ZXing onboarding.

## Running locally

```powershell
dotnet run --project src\FamilyPhotoSync.Server
```

- Web Admin UI: <http://localhost:5080> — sign in with `AdminAuth` from `appsettings.json`
  (default `admin` / `CHANGE_ME_ADMIN`, **change it**)
- Public gallery: <http://localhost:5080/Gallery> (no login)
- Health probe: `GET /healthz` (503 while the NAS share is unreachable)
- `appsettings.Development.json` allows local (non-UNC) target roots so the pipeline can be tried
  without a NAS; production keeps `AssetStorage:AllowNonUncTargets = false`.

Default storage locations (override in configuration):

| Setting | Default |
| --- | --- |
| `Server:DatabaseDirectory` | `%ProgramData%\FamilyPhotoSync\data` (`FamilyPhotoSync.db`) |
| `Server:DataProtectionKeyDirectory` | `%ProgramData%\FamilyPhotoSync\keys` |

The catalog must stay on local storage, never on the SMB share.

## Configuration

`appsettings.json` mirrors the spec: `NasSmbPolicy`, `StagingIngest` (with `Mappings`), `Smtp`,
`Digest`, `AndroidClientPolicy`, `AssetStorage`, `Server`, `AdminAuth`, plus the Kestrel endpoint.

- NAS and SMTP settings can be changed in the Web Admin UI; values are stored in SQLite and
  override `appsettings.json`. Secrets are encrypted with ASP.NET Core Data Protection (DPAPI
  protected key ring on Windows) and always rendered as `••••••••`.
- The admin UI password lives in clear text in `AdminAuth` (by design, so it is recoverable on a home
  server); the UI warns while the default value is in use. The `/Gallery` pages are public.
- On first boot the plain `NasSmbPolicy:Password` / `Smtp:Password` from configuration is
  encrypted and stored; the plain value is never used again. Remove it from the file afterwards.
- Staging mappings seed the catalog on first boot and are managed from the UI afterwards.

## Database migrations

The SQLite catalog is created and upgraded with EF Core migrations at startup
(`DatabaseBootstrapper` → `Database.MigrateAsync`). Schema changes:

```powershell
dotnet tool restore
dotnet dotnet-ef migrations add <Name> --project src\FamilyPhotoSync.Core --startup-project src\FamilyPhotoSync.Core --output-dir Data\Migrations
```

The test suite applies the migrations to a fresh database, so a broken migration fails `dotnet test`.

## Installing as a Windows service

```powershell
.\scripts\production-service.ps1 -Action Install
```

For later releases, run `.\scripts\production-service.ps1 -Action Update`. The default deployment
directory is `assets\production` (gitignored); pass `-InstallDirectory` to use another location.
Updates preserve the installed `appsettings.json` and `localdata` directory. A missing
`appsettings.json` is seeded from the publish output; a missing `localdata` is copied from
`src\FamilyPhotoSync.Server\localdata` if that development folder exists.

The service account needs read access to the staging folders and the SMB credentials configured in
`NasSmbPolicy`. If the account changes, re-enter the NAS/SMTP passwords in the UI (the DPAPI key
ring is bound to the account).

## Android client contract

All sync calls use `X-Device-Token`; tokens are created in **Devices → Enrol device**, which also
shows the onboarding QR (JSON payload `{ "v": 1, "name", "url", "token", "retentionDays" }`).

| Endpoint | Purpose |
| --- | --- |
| `POST /api/sync/upload` | Headers `X-File-Name`, `X-Sha256`, optional `X-Captured-Utc`; raw body stream. `201` stored, `200` duplicate, `422` hash mismatch, `400` invalid, `401` bad token, `503` NAS offline |
| `GET /api/sync/verify?sha256=` | Confirms the asset is archived (`{ exists, relativePath }`) |
| `GET /api/sync/policy` | Retention days, per-device `schedule` (daily/weekly at HH:mm), max upload size, allowed extensions |
| `POST /api/sync/heartbeat` | Updates last-seen and returns policy |

Non-ASCII file names must be percent-encoded in `X-File-Name`.

## Android client (`android/`)

Kotlin + Jetpack Compose (Material 3), OkHttp streaming, WorkManager, CameraX/ZXing.

| Behaviour | Implementation |
| --- | --- |
| Automatic backup | **Off by default** — needs the phone switch **and** the server schedule; `PeriodicWorkRequest` every 24 h (`Daily`) or 7 days (`Weekly`) with the initial delay computed by `SchedulePlanner`, `NetworkType.UNMETERED` (+ battery not low) |
| Manual backup | Dashboard → **Back up now** (foreground, any network) or **Queue** (one-shot worker, Wi-Fi) |
| Long uploads | `CoroutineWorker` promoted to a foreground `dataSync` service with progress notification |
| Original quality | `MediaStore.setRequireOriginal()` on API 29+, `READ_MEDIA_IMAGES/VIDEO` on 33+ |
| Streaming upload | custom OkHttp `RequestBody` pipes the `ContentResolver` stream to the socket in 128 KB chunks; SHA-256 is computed first and sent as `X-Sha256` |
| Duplicate detection | local ledger (`verified_keys` in SharedPreferences) + `GET /api/sync/verify` before uploading |
| Onboarding | QR scanner (`CameraX` + ZXing) reading `{"v","name","url","token","retentionDays"}`, plus manual entry |
| Local deletion | **Delete verified copies** on the Dashboard removes every verified copy on demand; the retention window additionally drives an automatic reminder; Android 11+ shows one `MediaStore.createDeleteRequest` dialog for the whole batch (silent deletion of other apps' media is not permitted by the OS) |
| Upload log | **Log** tab: one line per failed file (name, size, HTTP status, reason, attempts), run-level errors, **Copy**/**Clear**; capped at 200 entries, cleared on un-enrol |
| Stale file sizes | the declared `Content-Length` is the **measured** provider length; a mismatch (*expected N bytes but received M*, typical for edited screenshots) triggers one chunked retry, so such a file no longer blocks the pass |

### Building

Requires JDK 17 and the Android SDK (platform 35, build-tools 35.0.0):

```powershell
cd android
.\gradlew.bat :app:assembleDebug :app:testDebugUnitTest :app:lintDebug
adb install -r app/build/outputs/apk/debug/FamilyPhotoSync.apk
```

`android/local.properties` (git-ignored) must point at the SDK:

```properties
sdk.dir=C\:\\path\\to\\android-sdk
```

### Enrolling a phone

1. Server → **Devices** → enter a device name → **Enrol device** → **Show QR**.
2. Open the app → **Onboarding** → grant camera → scan the QR.
3. Grant photo/video access on the **Dashboard** tab, then **Back up now**.
4. Optional: server → **Devices → Edit** sets the target folder and the schedule, then the phone's
   **Settings → Automatic backup** switch turns the scheduling on.

## Tests

```powershell
dotnet test                                       # server + pipeline (76 tests)
cd android; .\gradlew.bat :app:testDebugUnitTest  # client JVM tests (38 tests)
```

Server tests cover the storage pipeline (date routing in both layouts, per-device target folders, dedup,
collision rename, hash mismatch, traversal hardening), UNC validation rules, the sync API (including the
schedule payload and chunked uploads), the admin pages through `WebApplicationFactory`, the admin login
and the gallery (months, downscaled + EXIF-oriented thumbnails, download, path traversal). Client tests cover onboarding payload parsing, config
persistence, `SchedulePlanner` daily/weekly arithmetic, the upload log (merging, capping, copy dump) and
ledger keys; `:app:lintDebug` runs clean (0 errors).

## Next increments

1. Optional: resumable Android uploads and multi-user accounts for the admin UI (currently one shared
   `AdminAuth` credential).
2. Run the APK on the three family phones (`adb install`) and tune `FileSettleDelaySeconds` /
   `MaxUploadBytes` from the real device sizes.
