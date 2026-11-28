# FamilyPhotoSync documentation

Complete documentation for the self-hosted household photo/video backup platform described in
[PROJECT_SPEC.md](../PROJECT_SPEC.md).

## Where to start

| I want to… | Read |
| --- | --- |
| Install it and get the first photo backed up | [usage.md](./usage.md) |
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

Two pipelines write into the same archive on the NAS:

```
                     ┌──────────────────────────────┐
 3 Android phones ──▶│  /api/sync/upload (HTTP)     │──┐
 (daily, Wi-Fi only) │  SHA-256 verified, streamed  │  │
                     └──────────────────────────────┘  │      ┌───────────────────┐
                                                       ├─────▶│ Atomic .tmp write │
                     ┌──────────────────────────────┐  │      │ SHA-256 dedup     │
 Desktop folders ───▶│ StagingIngestWorker (poll)   │──┘      │ Date routing      │
 (iCloud, Dropbox…)  └──────────────────────────────┘         └─────────┬─────────┘
                                                                        │
                                          \\NAS\Share\YYYY\MM\DD\Label\file.jpg
                                                                        │
                                              SQLite catalog + Web Admin UI + daily e-mail digest
```

## Components at a glance

| Component | Project | Purpose |
| --- | --- | --- |
| Core library | [`src/FamilyPhotoSync.Core`](../src/FamilyPhotoSync.Core) | Storage pipeline, EF Core catalog, SMB session, settings, e-mail |
| Server | [`src/FamilyPhotoSync.Server`](../src/FamilyPhotoSync.Server) | ASP.NET Core host: Razor Pages UI, Android API, background workers |
| Android client | [`android`](../android) | Kotlin/Compose app: scheduled streaming uploads, QR onboarding, local cleanup |
| Tests | [`tests/FamilyPhotoSync.Tests`](../tests/FamilyPhotoSync.Tests) | xUnit: pipeline, path rules, API + admin pages |
| Client tests | [`android/app/src/test`](../android/app/src/test) | JVM tests: payload parsing, scheduling, ledger keys |

## Requirement coverage

| Spec section | Implemented in |
| --- | --- |
| §2.1 .NET 10 host, SQLite on local disk, Data Protection secrets, MetadataExtractor, MailKit | [`Program.cs`](../src/FamilyPhotoSync.Server/Program.cs), [`SecretProtector.cs`](../src/FamilyPhotoSync.Core/Security/SecretProtector.cs) |
| §2.2 Android client (Compose, OkHttp streaming, WorkManager → foreground service, MediaStore originals, QR onboarding) | [`android/app/src/main/java/net/familyphotosync/app`](../android/app/src/main/java/net/familyphotosync/app) |
| §3.1 UNC-only targets, `ISmbSessionManager`, `WNetAddConnection2`, auto-recovery, no secrets in logs | [`Smb/ISmbSessionManager.cs`](../src/FamilyPhotoSync.Core/Smb/ISmbSessionManager.cs), [`Storage/NasPath.cs`](../src/FamilyPhotoSync.Core/Storage/NasPath.cs) |
| §3.2 `{YYYY}/{MM}/{DD}/{Label}` routing by EXIF creation date | [`Storage/MediaDateResolver.cs`](../src/FamilyPhotoSync.Core/Storage/MediaDateResolver.cs) |
| §3.3 `.tmp` staging, streaming SHA-256, `422` on mismatch, dedup, `_hash6` collision rename, atomic commit | [`Storage/AssetStorageService.cs`](../src/FamilyPhotoSync.Core/Storage/AssetStorageService.cs) |
| §4 Multi-folder staging ingestor with mappings, settle delay, post-ingest action | [`Services/StagingIngestRunner.cs`](../src/FamilyPhotoSync.Core/Services/StagingIngestRunner.cs) |
| Daily e-mail digest | [`Services/DigestService.cs`](../src/FamilyPhotoSync.Core/Services/DigestService.cs) |
| Web Admin UI | [`src/FamilyPhotoSync.Server/Pages`](../src/FamilyPhotoSync.Server/Pages) |

## Conventions used in these docs

- `{TargetNasRoot}` is the UNC root of the archive, e.g. `\\192.168.1.50\FamilyPhotos`.
- `{Label}` is the device/source folder name (`AndroidDevice.Name` or
  `StagingMapping.TargetDeviceLabel`).
- Times: "capture time" values are wall-clock and used verbatim for folder names; operational
  timestamps (`SyncedAtUtc`, `TimestampUtc`, `*Utc`) are UTC.
- Configuration keys are written as `Section:Key`, which is also the environment-variable form with
  `__` separators (`Section__Key`).
