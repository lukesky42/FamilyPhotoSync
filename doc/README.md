# FamilyPhotoSync documentation

Complete documentation for the self-hosted household photo/video backup platform described in
[PROJECT_SPEC.md](../PROJECT_SPEC.md).

## Where to start

| I want to… | Read |
| --- | --- |
| Install it and get the first photo backed up | [usage.md](./usage.md) |
| Browse the photos from a TV/tablet browser | [usage.md §5.4](./usage.md#54-public-gallery) |
| Look up a setting | [configuration.md](./configuration.md) |
| Understand how the pieces fit together | [architecture.md](./architecture.md) |
| See exactly what happens to a file | [storage-pipeline.md](./storage-pipeline.md) |
| Call the API from my own client | [server-api.md](./server-api.md) |
| Build/install the Android app | [android-client.md](./android-client.md) |
| Inspect or query the database | [database.md](./database.md) |
| Run it as a service, back it up, recover it | [operations.md](./operations.md) |
| Know what is protected and what is not | [security.md](./security.md) |
| Fix a problem | [troubleshooting.md](./troubleshooting.md) |
| Change the code | [development.md](./development.md) |

## What the system does

Two pipelines write into the same archive on the NAS; a public gallery reads it back:

```
                     ┌──────────────────────────────┐
 N Android phones ──▶│  /api/sync/upload (HTTP)     │──┐
 (scheduled, Wi-Fi)  │  SHA-256 verified, streamed  │  │
                     └──────────────────────────────┘  │      ┌───────────────────┐
                                                       ├─────▶│ Atomic .tmp write │
                     ┌──────────────────────────────┐  │      │ SHA-256 dedup     │
 Desktop folders ───▶│ StagingIngestWorker (poll)   │──┘      │ Date routing      │
 (iCloud, Dropbox…)  └──────────────────────────────┘         └─────────┬─────────┘
                                                                        │
                                     \\NAS\Share\YYYY\MM\<target folder>\file.jpg
                                                                        │
                    SQLite catalog + admin UI (password) + digest + public gallery /Gallery
```

## Components at a glance

| Component | Project | Purpose |
| --- | --- | --- |
| Core library | [`src/FamilyPhotoSync.Core`](../src/FamilyPhotoSync.Core) | Storage pipeline, EF Core catalog, SMB session, settings, e-mail |
| Server | [`src/FamilyPhotoSync.Server`](../src/FamilyPhotoSync.Server) | ASP.NET Core host: Razor Pages admin UI (cookie auth), Android API, public gallery, background workers |
| Android client | [`android`](../android) | Kotlin/Compose app: optional scheduled streaming uploads, QR onboarding, manual backup/cleanup, upload log |
| Tests | [`tests/FamilyPhotoSync.Tests`](../tests/FamilyPhotoSync.Tests) | xUnit: pipeline, path rules, API, admin pages, auth, gallery |
| Client tests | [`android/app/src/test`](../android/app/src/test) | JVM tests: payload parsing, schedule arithmetic, ledger keys, on-device retention policy |

## Requirement coverage

| Spec section | Implemented in |
| --- | --- |
| §2.1 .NET 10 host, SQLite on local disk, Data Protection secrets, MetadataExtractor, MailKit | [`Program.cs`](../src/FamilyPhotoSync.Server/Program.cs), [`SecretProtector.cs`](../src/FamilyPhotoSync.Core/Security/SecretProtector.cs) |
| §2.2 Android client (Compose, OkHttp streaming, WorkManager → foreground service, MediaStore originals, QR onboarding) | [`android/app/src/main/java/net/familyphotosync/app`](../android/app/src/main/java/net/familyphotosync/app) |
| §3.1 UNC-only targets, `ISmbSessionManager`, `WNetAddConnection2`, auto-recovery, no secrets in logs | [`Smb/ISmbSessionManager.cs`](../src/FamilyPhotoSync.Core/Smb/ISmbSessionManager.cs), [`Storage/NasPath.cs`](../src/FamilyPhotoSync.Core/Storage/NasPath.cs) |
| §3.2 date routing by EXIF creation date — `{YYYY}/{MM}/{target}` (month layout), `{YYYY}/{MM}/{DD}` optional | [`Storage/MediaDateResolver.cs`](../src/FamilyPhotoSync.Core/Storage/MediaDateResolver.cs), [`Storage/ArchivePathBuilder.cs`](../src/FamilyPhotoSync.Core/Storage/ArchivePathBuilder.cs) |
| §3.3 `.tmp` staging, streaming SHA-256, `422` on mismatch, dedup, `_hash6` collision rename, atomic commit | [`Storage/AssetStorageService.cs`](../src/FamilyPhotoSync.Core/Storage/AssetStorageService.cs) |
| §4 Multi-folder staging ingestor with mappings, settle delay, post-ingest action | [`Services/StagingIngestRunner.cs`](../src/FamilyPhotoSync.Core/Services/StagingIngestRunner.cs) |
| E-mail: sync report after every pass, optional daily digest | [`Services/SyncNotificationService.cs`](../src/FamilyPhotoSync.Core/Services/SyncNotificationService.cs), [`Services/DigestService.cs`](../src/FamilyPhotoSync.Core/Services/DigestService.cs) |
| Admin UI behind an application password | [`Infrastructure/AdminAuthRequirement.cs`](../src/FamilyPhotoSync.Server/Infrastructure/AdminAuthRequirement.cs), [`Pages/Login.cshtml`](../src/FamilyPhotoSync.Server/Pages/Login.cshtml) |
| Per-device target folder + schedule (daily/weekly) | [`Pages/Devices/Edit.cshtml`](../src/FamilyPhotoSync.Server/Pages/Devices/Edit.cshtml) |
| Public gallery with preview and download | [`Pages/Gallery`](../src/FamilyPhotoSync.Server/Pages/Gallery), [`Api/GalleryApi.cs`](../src/FamilyPhotoSync.Server/Api/GalleryApi.cs) |
| Gallery filter by target subfolder (all / root / LucaPhone…) | [`Infrastructure/ArchiveBrowser.cs`](../src/FamilyPhotoSync.Server/Infrastructure/ArchiveBrowser.cs) |
| Web Admin UI | [`src/FamilyPhotoSync.Server/Pages`](../src/FamilyPhotoSync.Server/Pages) |

## Conventions used in these docs

- `{TargetNasRoot}` is the root of the archive, e.g. `\\192.168.1.50\FamilyPhotos` (or the local mount).
  A device may override it with `AndroidDevice.TargetNasRoot`; staging mappings always have their own.
- `{TargetSubfolder}` is the per-device/per-mapping folder under `{YYYY}/{MM}` — `AndroidDevice.TargetSubfolder`
  or `StagingMapping.TargetSubfolder` (falling back to its label). It may be empty (date root) or nested (`Family/Luca`).
- Times: "capture time" values are wall-clock and used verbatim for folder names; operational
  timestamps (`SyncedAtUtc`, `TimestampUtc`, `*Utc`) are UTC.
- Configuration keys are written as `Section:Key`, which is also the environment-variable form with
  `__` separators (`Section__Key`).

## License and support

FamilyPhotoSync is free software under the [GNU General Public License v3](../LICENSE),
copyright (C) 2026 lukesky42, and comes with **no warranty**. Automated retention and
`DeleteSource` mappings remove local files permanently - read the safety notes before enabling them.

Optional support for ongoing development: [GitHub Sponsors](https://github.com/sponsors/lukesky42),
[Ko-fi](https://ko-fi.com/lukesky42), [PayPal](https://www.paypal.com/paypalme/lukesky42).