# FamilyPhotoSync

[![License: GPL v3](https://img.shields.io/badge/License-GPLv3-blue.svg)](https://www.gnu.org/licenses/gpl-3.0)
[![.NET 10](https://img.shields.io/badge/.NET-10-512BD4)](https://dotnet.microsoft.com/)
[![Android 8.0+](https://img.shields.io/badge/Android-8.0%2B-3DDC84)](https://developer.android.com/)

Self-hosted, local-first photo and video backup for a household. Any number of Android phones push
original-quality media over your own Wi-Fi to a .NET 10 background service, and a desktop staging
ingestor routes local folders (iCloud for Windows, Dropbox, camera imports) into the same archive on
an SMB NAS. Both pipelines share one atomic staging writer, SHA-256 deduplication, a
`{YYYY}/{MM}/<target folder>` router, a SQLite catalog, a password-protected Web Admin UI, a public
NAS photo gallery, and daily SMTP e-mail reports.

No cloud account, no subscription, no telemetry: the server binds to your LAN, keeps its catalog on
local disk, and never talks to the internet on its own.

**Full documentation: [doc/](./doc/README.md)** - [usage](./doc/usage.md),
[configuration](./doc/configuration.md), [architecture](./doc/architecture.md),
[API](./doc/server-api.md), [Android client](./doc/android-client.md), [storage pipeline](./doc/storage-pipeline.md),
[operations](./doc/operations.md), [security](./doc/security.md), [troubleshooting](./doc/troubleshooting.md).

---

## Screenshots

### Android client

<table>
  <tr>
    <td align="center" width="25%"><a href="doc/screenshots/android-dashboard.jpeg"><img src="doc/screenshots/android-dashboard.jpeg" alt="Android dashboard" width="200"></a><br><sub><b>Dashboard</b><br>back up now, queue, local cleanup</sub></td>
    <td align="center" width="25%"><a href="doc/screenshots/android-onboarding.jpeg"><img src="doc/screenshots/android-onboarding.jpeg" alt="Android onboarding" width="200"></a><br><sub><b>Onboarding</b><br>QR scan or manual entry</sub></td>
    <td align="center" width="25%"><a href="doc/screenshots/android-settings.jpeg"><img src="doc/screenshots/android-settings.jpeg" alt="Android backup policy" width="200"></a><br><sub><b>Settings</b><br>policy, retention, NAS path</sub></td>
    <td align="center" width="25%"><a href="doc/screenshots/android-log.jpeg"><img src="doc/screenshots/android-log.jpeg" alt="Android upload log" width="200"></a><br><sub><b>Log</b><br>failed files and last run</sub></td>
  </tr>
</table>

### Web Admin UI

<table>
  <tr>
    <td align="center" width="33%"><a href="doc/screenshots/web-login.png"><img src="doc/screenshots/web-login.png" alt="Admin login" width="380"></a><br><sub><b>Sign in</b><br>single application password</sub></td>
    <td align="center" width="33%"><a href="doc/screenshots/web-dashboard.png"><img src="doc/screenshots/web-dashboard.png" alt="Admin dashboard" width="380"></a><br><sub><b>Dashboard</b><br>NAS status, catalog, devices, activity</sub></td>
    <td align="center" width="33%"><a href="doc/screenshots/web-devices.png"><img src="doc/screenshots/web-devices.png" alt="Devices page" width="380"></a><br><sub><b>Devices</b><br>target folder, schedule, QR onboarding</sub></td>
  </tr>
  <tr>
    <td align="center" width="33%"><a href="doc/screenshots/web-assets.png"><img src="doc/screenshots/web-assets.png" alt="Archived assets" width="380"></a><br><sub><b>Assets</b><br>catalog with capture date and SHA-256</sub></td>
    <td align="center" width="33%"><a href="doc/screenshots/web-mappings.png"><img src="doc/screenshots/web-mappings.png" alt="Staging mappings" width="380"></a><br><sub><b>Staging mappings</b><br>watched folders and post-ingest action</sub></td>
    <td align="center" width="33%"><a href="doc/screenshots/web-activity.png"><img src="doc/screenshots/web-activity.png" alt="Activity log" width="380"></a><br><sub><b>Activity</b><br>every ingest, filtered by level/category</sub></td>
  </tr>
</table>

---

## Features

### Server (.NET 10)

- **Background service + Kestrel** on `http://0.0.0.0:5080`; runs as a Windows Service or under
  `systemd` on Linux.
- **Two ingest pipelines into one archive**: Android uploads (`/api/sync/upload`) and a polling
  desktop staging ingestor over any number of configured folders.
- **Win32 SMB session authentication** (`NasSmbPolicy`) with `WNetAddConnection2`, stale-session
  recovery, and a periodic reachability/writability health check. Linux uses a `cifs` mount
  (`NasSmbPolicy:LocalMountPath`).
- **Atomic writes**: every file is streamed to a `.tmp` staging file while SHA-256 is computed,
  verified, then committed in a single rename. Hash mismatches are rejected (`422`), duplicates are
  detected by hash, and name collisions get a `_hash6` suffix.
- **Date routing by EXIF/GPS/media date**: `{YYYY}/{MM}/{CustomTarget}` (or the optional
  `{YYYY}/{MM}/{DD}` layout) with per-device and per-mapping target folders.
- **SQLite catalog** with EF Core migrations on local disk (never on the SMB share).
- **Password-protected Web Admin UI** (Razor Pages, single application password): dashboard, devices
  with setup QR codes, staging mappings, NAS/SMTP settings, archive browser, activity log.
- **Public photo gallery** (`/Gallery`) with month browsing, thumbnail preview and download - no
  login, meant for the tablet in the living room.
- **Daily SMTP digest and per-sync reports** through MailKit, with secrets encrypted at rest using
  ASP.NET Core Data Protection.

### Android client (Kotlin + Jetpack Compose)

- **QR-code onboarding** (`CameraX` + ZXing) or manual entry; per-device token issued by the server.
- **Server-configurable daily/weekly scheduling**, **disabled by default** and additionally gated by
  an in-app switch.
- **Manual backup / cleanup triggers**, plus a queued one-shot worker on Wi-Fi.
- **Streaming uploads** with a custom OkHttp `RequestBody` (128 KB chunks), SHA-256 sent up front and
  re-verified server side.
- **In-app error log** (one line per failed file, capped at 200 entries, copy/clear).
- **Silent retention cleanup** after uploads are verified, using `MANAGE_EXTERNAL_STORAGE` (Android 11+
  otherwise falls back to a single batch delete dialog).
- Original media via `MediaStore.setRequireOriginal()` on API 29+; works on Android 8.0 (API 26) and up.

### Archive layout

```
\\NAS\FamilyPhotos\
    2026\11\PhoneB\20261128_143210.jpg          <- Android, per-device target folder
    2026\11\Family\Luca\IMG_4821.HEIC           <- staging mapping, nested target folder
    2026\11\IMG_4821.HEIC                       <- device with an empty target folder
    .staging\*.tmp                              <- in-flight writes, swept after 6 h
```

---

## Architecture

```mermaid
flowchart LR
    A["Android phones<br/>scheduled Wi-Fi upload"] -->|"POST /api/sync/upload<br/>streamed + X-Sha256"| S
    B["Desktop staging folders<br/>iCloud, Dropbox, camera"] -->|"StagingIngestWorker<br/>polling + settle delay"| S
    S["AssetStorageService<br/>.tmp staging, hash verify, dedup, rename"] --> P{"ArchivePathBuilder<br/>YYYY/MM/target folder"}
    P --> N["NAS share<br/>(SMB / UNC or cifs mount)"]
    N --> C["SQLite catalog<br/>admin UI (password), digest, public gallery"]
```

| Component | Project | Purpose |
| --- | --- | --- |
| Core library | [`src/FamilyPhotoSync.Core`](./src/FamilyPhotoSync.Core) | Storage pipeline, EF Core catalog, SMB session, settings, e-mail |
| Server | [`src/FamilyPhotoSync.Server`](./src/FamilyPhotoSync.Server) | ASP.NET Core host: Razor Pages admin UI, Android API, public gallery, background workers |
| Android client | [`android`](./android) | Kotlin/Compose app: scheduled streaming uploads, QR onboarding, manual backup/cleanup, upload log |
| Server tests | [`tests/FamilyPhotoSync.Tests`](./tests/FamilyPhotoSync.Tests) | xUnit: pipeline, path rules, API, admin pages, auth, gallery |
| Client tests | [`android/app/src/test`](./android/app/src/test) | JVM tests: payload parsing, schedule arithmetic, ledger keys, retention policy |

Key types:

- [`AssetStorageService`](./src/FamilyPhotoSync.Core/Storage/AssetStorageService.cs) - `.staging`
  write + streaming SHA-256, verification, dedup, collision rename, atomic commit.
- [`ArchivePathBuilder`](./src/FamilyPhotoSync.Core/Storage/ArchivePathBuilder.cs) - month/day layout
  and target-folder validation.
- [`ISmbSessionManager`](./src/FamilyPhotoSync.Core/Smb/ISmbSessionManager.cs) - credential binding
  with stale-session recovery; passwords are masked in `ToString()`.
- [`StagingIngestRunner`](./src/FamilyPhotoSync.Core/Services/StagingIngestRunner.cs) - one pass over
  all enabled mappings (settle delay, ledger, post-ingest action).
- [`SyncApi`](./src/FamilyPhotoSync.Server/Api/SyncApi.cs) - Android upload/verify/policy/heartbeat.
- [`AdminAuthRequirement`](./src/FamilyPhotoSync.Server/Infrastructure/AdminAuthRequirement.cs) -
  fallback authorization policy behind the whole admin UI.
- [`ArchiveBrowser`](./src/FamilyPhotoSync.Server/Infrastructure/ArchiveBrowser.cs) and
  [`GalleryApi`](./src/FamilyPhotoSync.Server/Api/GalleryApi.cs) - sandboxed NAS reads, thumbnails and
  downloads for the public gallery.
- [`SyncEngine`](./android/app/src/main/java/net/familyphotosync/app/sync/SyncEngine.kt) - phone-side
  policy -> scan -> hash/verify -> streaming upload -> ledger.

---

## Quick start

### Requirements

| Piece | Needs |
| --- | --- |
| Server | [.NET 10 SDK](https://dotnet.microsoft.com/download) (or the ASP.NET Core 10 runtime for a published build) |
| NAS | Any SMB/CIFS share reachable by UNC path, e.g. `\\192.168.1.50\FamilyPhotos` |
| Android build | JDK 17 + Android SDK platform 35 / build-tools 35.0.0 (Android Studio or command line) |
| Phones | Android 8.0 (API 26) or newer, same Wi-Fi as the server |

### 1. Build and run the server

```powershell
dotnet build
dotnet run --project src\FamilyPhotoSync.Server
```

Open <http://localhost:5080> and sign in with `AdminAuth` from `appsettings.json` - the shipped
default is `admin` / `CHANGE_ME_ADMIN`. **Change it before the first real use** (the UI shows a red
banner while the default is active). The public gallery is at <http://localhost:5080/Gallery>, the
health probe at `GET /healthz` (503 while the NAS share is unreachable).

For a local trial without a NAS, copy the template first:

```powershell
Copy-Item src\FamilyPhotoSync.Server\appsettings.example.json src\FamilyPhotoSync.Server\appsettings.Development.json
```

It points the catalog at `src\FamilyPhotoSync.Server\data`, allows local (non-UNC) target roots
(`AssetStorage:AllowNonUncTargets`), and is git-ignored. Store real overrides there or in
`appsettings.Production.json`; never commit them.

### 2. Configure `appsettings.json`

| Section | What to set |
| --- | --- |
| `AdminAuth` | `Username` / `Password` for the Web Admin UI (clear text by design, so it is recoverable; compared in constant time) |
| `NasSmbPolicy` | `Host`, `ShareName`, `Domain`, `Username`, `Password` of the NAS account; `LocalMountPath` on Linux |
| `StagingIngest` | `Mappings` - one entry per watched folder (`SourceLocalPath`, `TargetNasRoot`, `TargetDeviceLabel`, `PostIngestAction`) |
| `Smtp` / `Digest` | Mail server, sender, recipients, digest hour (`Digest:Enabled` is `false` by default) |
| `AndroidClientPolicy` | `RetentionDays`, default sync hour, `MaxUploadBytes` |
| `AssetStorage` | `DateFolderLayout` (`Month` or `Day`), `StagingFolderName`, `AllowNonUncTargets` |
| `Server` | `DatabaseDirectory`, `DataProtectionKeyDirectory`, `PublicBaseUrl` (used in QR codes) |

Everything except `AdminAuth` and the storage roots can also be edited in the Web Admin UI; those
values live in SQLite, override `appsettings.json`, and are encrypted with Data Protection. On the
first boot the plain `NasSmbPolicy:Password` / `Smtp:Password` are encrypted into the catalog, so
you can remove them from the file afterwards. See [doc/configuration.md](./doc/configuration.md) for
every key.

### 3. Deploy as a service

**Windows service** (run PowerShell as Administrator):

```powershell
.\scripts\production-service.ps1 -Action Install     # publishes to assets\production and installs
.\scripts\production-service.ps1 -Action Update      # later releases, keeps appsettings + localdata
```

**Linux systemd**:

```ini
# /etc/systemd/system/familyphotosync.service
[Unit]
Description=FamilyPhotoSync
After=network-online.target

[Service]
WorkingDirectory=/opt/familyphotosync
ExecStart=/usr/bin/dotnet /opt/familyphotosync/FamilyPhotoSync.Server.dll
Restart=always
User=familyphotosync
Environment=ASPNETCORE_ENVIRONMENT=Production
Environment=Server__DatabaseDirectory=/var/lib/familyphotosync
Environment=Server__DataProtectionKeyDirectory=/var/lib/familyphotosync/keys
Environment=AssetStorage__AllowNonUncTargets=true

[Install]
WantedBy=multi-user.target
```

Mount the share with `cifs`, point `NasSmbPolicy:LocalMountPath` at the mount, then
`sudo systemctl enable --now familyphotosync`. Details: [doc/operations.md](./doc/operations.md).

### 4. Build and sideload the Android app

```powershell
.\scripts\build-android-apk.ps1 -Test -Lint    # build APK + client JVM tests + Android lint
.\scripts\build-android-apk.ps1 -Install       # build, then `adb install -r` on the connected phone
```

`android/local.properties` (git-ignored) must point at your SDK:
`sdk.dir=C\:\\path\\to\\android-sdk`, and a JDK 17+ must be installed (`JAVA_HOME`, or pass
`-JavaHome`). The script copies the APK to `assets\android`. Onboarding needs no Google Play services
and no cloud account.

### 5. Enrol a phone

1. Server -> **Devices** -> enter a name -> **Enrol device** -> **Show QR**.
2. App -> **Onboarding** -> allow camera -> scan the QR (payload
   `{ "v": 1, "name", "url", "token", "retentionDays", "targetNasRoot", "targetSubfolder" }`).
3. Grant photo/video access on the **Dashboard** tab, then run **Back up now**.
4. Optional: **Devices -> Edit** sets the per-device target folder and the daily/weekly schedule; the
   phone's **Settings -> Automatic backup** switch turns scheduling on. Automatic backup is off by
   default and stays off until *both* switches are on.

### 6. Give the app the permissions it needs

- **All files access** (`MANAGE_EXTERNAL_STORAGE`): required for *silent* retention deletion. Android
  Settings -> Apps -> FamilyPhotoSync -> **All files access**. Without it, the app still backs
  everything up, but deleting local originals needs one confirmation dialog per batch.
- **Battery usage: Unrestricted**: on Samsung One UI, Realme UI/ColorOS and other aggressive
  power managers, scheduled WorkManager jobs are silently dropped in "Optimized"/"Sleeping apps"
  mode. Settings -> Apps -> FamilyPhotoSync -> Battery -> **Unrestricted**, and exclude the app from
  the vendor's "sleeping apps" list.
- Keep the server address reachable from the phone (`PublicBaseUrl` in `Server` settings, or the
  inline prompt on the Devices page if it detects `localhost`).

---

## Safety and data loss disclaimer

FamilyPhotoSync is distributed under the GNU GPLv3 **without any warranty**. It performs
**permanent deletions of local files**:

- Android `RetentionDays` (default 14) removes originals from the phone after the upload has been
  verified by SHA-256 and confirmed by `GET /api/sync/verify`.
- Server-side staging mappings with `PostIngestAction = "DeleteSource"` remove the file from the
  watched folder after the archive copy has been verified.

These deletions are irreversible. Start with `RetentionDays: 0` (keep everything) and
`PostIngestAction: "KeepSource"`, confirm that the archive contains byte-identical copies, and only
then enable deletion. Always keep an independent backup of anything that must not be lost.

---

## Support the project

FamilyPhotoSync is 100% free and open source under the GPLv3 - no paid tier, no telemetry, no
ads. If it saved your family's photos (or you just like the idea), you can support ongoing
development voluntarily:

- **GitHub Sponsors:** <https://github.com/sponsors/lukesky42>
- **Ko-fi:** <https://ko-fi.com/lukesky42>
- **PayPal:** <https://www.paypal.com/paypalme/lukesky42>

Donations are optional and have no effect on what is available to everyone.

---

## Android API contract

All sync calls use the `X-Device-Token` header; tokens are created in **Devices -> Enrol device**.

| Endpoint | Purpose |
| --- | --- |
| `POST /api/sync/upload` | Headers `X-File-Name`, `X-Sha256`, optional `X-Captured-Utc`; raw body stream. `201` stored, `200` duplicate, `422` hash mismatch, `400` invalid, `401` bad token, `503` NAS offline |
| `GET /api/sync/verify?sha256=` | Confirms the asset is archived (`{ exists, relativePath }`) |
| `GET /api/sync/policy` | Retention days, per-device `schedule` (daily/weekly at HH:mm), max upload size, allowed extensions |
| `POST /api/sync/heartbeat` | Updates last-seen and returns the policy |

Non-ASCII file names must be percent-encoded in `X-File-Name`. The full reference is
[doc/server-api.md](./doc/server-api.md).

## Development

```powershell
dotnet test                                        # server + pipeline (xUnit)
.\scripts\build-android-apk.ps1 -Test -Lint        # APK + client JVM tests + Android lint

# equivalent raw Gradle tasks
cd android; .\gradlew.bat :app:testDebugUnitTest
cd android; .\gradlew.bat :app:lintDebug
```

Schema changes use EF Core migrations:

```powershell
dotnet tool restore
dotnet dotnet-ef migrations add <Name> --project src\FamilyPhotoSync.Core --startup-project src\FamilyPhotoSync.Core --output-dir Data\Migrations
```

The test suite applies the migrations to a fresh database, so a broken migration fails `dotnet test`.
Contributor workflow, conventions and release steps are in [doc/development.md](./doc/development.md).

## License

Copyright (C) 2026 lukesky42.

FamilyPhotoSync is free software: you can redistribute it and/or modify it under the terms of the
**GNU General Public License version 3** as published by the Free Software Foundation. It is
distributed in the hope that it will be useful, but **without any warranty**; without even the
implied warranty of merchantability or fitness for a particular purpose. See [LICENSE](./LICENSE)
for the full text.