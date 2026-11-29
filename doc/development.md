# Development

## Repository layout

```
PROJECT_SPEC.md                 original specification (source of truth for behaviour)
README.md                       overview + quick start
doc/                            this documentation set
FamilyPhotoSync.slnx            solution (src + tests)
.config/dotnet-tools.json       pinned dotnet-ef
src/FamilyPhotoSync.Core/       domain + IO, no ASP.NET Core dependency except Data Protection
  Data/                         EF Core entities, DbContext, migrations, design-time factory
  Email/                        MailKit sender
  Options/                      strongly typed configuration
  Security/                     IDataProtector wrapper, secret masking
  Services/                     staging runner, digest, settings, activity log, devices, NAS monitor
  Smb/                          ISmbSessionManager (+ Windows and mounted-share implementations)
  Storage/                      path rules, EXIF dates, atomic writer
src/FamilyPhotoSync.Server/     ASP.NET Core host
  Api/                          SyncApi (Android endpoints), GalleryApi (thumb/download)
  Infrastructure/               AppPaths, DisplayFormat, AdminAuth*, ArchiveBrowser, ThumbnailService
  Pages/                        Razor Pages (Dashboard, Assets, Mappings, Devices, Activity, Settings,
                                Login, Gallery)
  Workers/                      staging, NAS health, digest
  wwwroot/css/site.css          UI styles (no JS framework)
tests/FamilyPhotoSync.Tests/    xUnit (pipeline, path rules, API + admin pages + gallery/auth)
android/                        Kotlin app (Gradle project)
  app/src/main/java/net/familyphotosync/app/
    data/  net/  media/  sync/  work/  ui/
  app/src/test/                 JVM unit tests
```

## Prerequisites

| Tool | Version used | Notes |
| --- | --- | --- |
| .NET SDK | 10.0.404 | `dotnet --version` |
| JDK | 17 (Temurin 17.0.21) | Gradle/AGP require 17; JDK 8 does not work |
| Android SDK | platform 35, build-tools 35.0.0 | `android/local.properties` → `sdk.dir=…` |
| Gradle | wrapper 8.14 | `.\gradlew.bat`, no installation needed |
| Node/Python | not required | |

Optional for local runs: a NAS or a plain folder (Development allows non-UNC targets).

## Build and test

```powershell
# server
dotnet build FamilyPhotoSync.slnx
dotnet test

# android (JDK 17 + SDK configured, see prerequisites)
.\scripts\build-android-apk.ps1 -Test -Lint

# equivalent raw Gradle tasks
cd android
.\gradlew.bat :app:assembleDebug :app:testDebugUnitTest :app:lintDebug
```

Quality gates expected before a change is done:

- `dotnet build` → 0 warnings, 0 errors.
- `dotnet test` → all green (121 tests today).
- `:app:assembleDebug` succeeds, `:app:testDebugUnitTest` green (57 tests), `:app:lintDebug` **0 errors**
  (dependency-version notices are acceptable).

### Why the test fixture matters

[`TestEnvironment`](../tests/FamilyPhotoSync.Tests/TestEnvironment.cs) and
[`FamilyPhotoSyncAppFactory`](../tests/FamilyPhotoSync.Tests/SyncApiTests.cs) run the **real
migrations** against SQLite and host the real `Program`. A broken migration, a missing DI
registration or a Razor Page that throws will fail the suite:

| Test file | Covers |
| --- | --- |
| `AssetStorageServiceTests` | date routing (month + day layout), per-device subfolder, dedup, collision rename, hash mismatch, traversal, label sanitising, mapped-drive rejection |
| `NasPathTests` | UNC validation, containment, extension/kind classification |
| `SyncApiTests` | auth, heartbeat, verify, policy schedule payload, 400/503 paths, `/healthz`, dashboard render |
| `ChunkedUploadTests` | uploads without a `Content-Length` (the Android stale-size fallback) are stored intact, and a bad hash is still rejected |
| `AdminPagesTests` | settings persistence (encrypted, masked), mapping CRUD validation |
| `GalleryAndAuthTests` | admin redirect + login/logout, gallery month index, month page, thumbnails (including a phone-sized JPEG that must be downscaled and an EXIF-orientation portrait), `ETag`/`304`, cached "no preview" markers, excluded folders, download, gallery path traversal |
| `ArchiveBrowserCacheTests` | the scan cache behind `/Gallery` and `/Gallery/Month`: repeated views reuse one enumeration, folder filters are answered from memory, `Gallery:CacheSeconds = 0` rescans |
| android `OnboardingPayloadTest`, `SchedulingTest`, `SyncLogTest`, `TransferErrorsTest` | QR payload contract, config round-trip, `SchedulePlanner` daily/weekly arithmetic, ledger keys, upload-log capping/merging, stale `Content-Length` detection |

When you add behaviour, add a focused test in the closest existing file; prefer the real pipeline over
mocks.

## Common tasks

### Add a configuration option

1. Add the property to the matching class in [`Options/`](../src/FamilyPhotoSync.Core/Options).
2. Register it (`AddFamilyPhotoSyncCore` already binds the known sections).
3. Document it in [configuration.md](./configuration.md) and add a default to
   [`appsettings.json`](../src/FamilyPhotoSync.Server/appsettings.json).

Use `IOptionsMonitor<T>` (not `IOptions<T>`) if the value should change without a restart.

### Add a database column

```powershell
dotnet tool restore
# edit the entity in Data/Entities.cs, then:
dotnet dotnet-ef migrations add AddMyColumn --project src\FamilyPhotoSync.Core --startup-project src\FamilyPhotoSync.Core --output-dir Data\Migrations
dotnet test      # the fixture applies the migration to a fresh database
```

Update [database.md](./database.md) and, if the column affects ordering or lookups, the indexes in
`FamilyPhotoSyncDbContext.OnModelCreating`.

### Add an Android API endpoint

1. Add a `group.MapPost/MapGet` call in [`SyncApi.MapSyncApi`](../src/FamilyPhotoSync.Server/Api/SyncApi.cs).
2. Authenticate with `IAndroidDeviceService.AuthenticateAsync(context.Request.Headers[SyncApi.DeviceTokenHeader])`.
3. Resolve the `DbContext` through DI (it is scoped per request).
4. Return `Results.*`; keep secrets out of payloads.
5. Add an integration test in `SyncApiTests` and document it in [server-api.md](./server-api.md).

### Add a Web Admin page

1. Create `Pages/<Area>/Index.cshtml` + `Index.cshtml.cs` (see `Pages/Mappings` for a list/edit pair).
2. Inject the service/`DbContext` through the page constructor.
3. Add POST handlers with `asp-page-handler`; antiforgery is automatic.
4. Put secrets behind the existing settings providers — never render a decrypted value.
5. Link it in [`_Layout.cshtml`](../src/FamilyPhotoSync.Server/Pages/Shared/_Layout.cshtml) and add a
   page test where it writes data.

Authorization is a **fallback policy** (`AdminAuthRequirement`), so a new page is protected automatically
— no `[Authorize]` attribute needed. To make a page public, add
`options.Conventions.AllowAnonymousToPage(...)` in `Program.cs` and explain it in
[security.md](./security.md).

> Two forms on one page: do **not** use `[BindProperty]` for both. `ModelState` is page-wide, so posting
> form A fails validation on the empty fields of form B and the page silently reloads. Bind each form
> with `TryUpdateModelAsync(model, nameof(Model))` inside its own handler (see `Pages/Settings`).

### Change storage behaviour

[`AssetStorageService`](../src/FamilyPhotoSync.Core/Storage/AssetStorageService.cs) is intentionally a
single class with a single lock:

- keep the `.tmp` write + hash + dedup + move inside the lock;
- always delete the temp file on every failure path;
- keep the `IngestResult` contract (status + paths) so both pipelines and the API stay in sync;
- add a case to `AssetStorageServiceTests` and update [storage-pipeline.md](./storage-pipeline.md).

### Change the Android client

- UI lives in `ui/` (Compose), business rules in `sync/SyncEngine.kt`, HTTP in `net/SyncApiClient.kt`.
- Keep pure logic (keys, dates, payloads, schedules) out of Android classes so it stays unit-testable —
  that is why `MediaIdentity` exists as a plain object.
- `:app:lintDebug` fails the build on errors; `MissingPermission`, `SpecifyForegroundServiceType` and
  experimental-API opt-ins have all bitten this project before.

## Conventions

- C#: file-scoped namespaces, nullable enabled, `required`/records for contracts, async all the way,
  cancellable everywhere (`CancellationToken` last parameter).
- Services are singletons; anything that needs a `DbContext` creates a scope via
  `IServiceScopeFactory` (see `ActivityLog`).
- Never log or return secrets; use `SecretMask.Masked` for display.
- Kotlin: no wildcard imports of Android framework classes, `runCatching` only where a failure is
  expected and handled, Compose state hoisted into `MainViewModel`.
- Docs: user-facing behaviour goes in `doc/`; keep `README.md` short and link out.

## Build troubleshooting

| Symptom | Fix |
| --- | --- |
| `Unsupported class file major version` / Gradle cannot find Java 17 | Set `JAVA_HOME` to a JDK 17 before running Gradle |
| `SDK location not found` | Create `android/local.properties` with `sdk.dir=…` (escaped backslashes) |
| `Unable to delete directory …\app\build` | A Gradle/Kotlin daemon holds files: `.\gradlew.bat --stop`, then delete |
| Lint `MissingPermission` on notifications | Check `POST_NOTIFICATIONS` inline at the call site (lint does not follow helper methods) |
| Lint `SpecifyForegroundServiceType` | Declare `androidx.work.impl.foreground.SystemForegroundService` with `foregroundServiceType="dataSync"` in the manifest |
| Design-time DB appears in the repo | It is git-ignored; `dotnet dotnet-ef` recreates it on demand |

## Known gaps

| Gap | Notes |
| --- | --- |
| Resumable uploads | Interrupted uploads restart from zero; OkHttp streams only |
| Mapping containment | Targets are validated as UNC but not required to be under the configured share |
| `IngestLog` growth | No built-in pruning ([operations.md](./operations.md#housekeeping)) |
| One admin credential | `AdminAuth` is a single user/password pair; no roles, no per-user audit |
| HEIC/RAW previews | SkiaSharp cannot decode them, so the gallery shows a placeholder and offers the download |
| Moving existing files | Changing `DateFolderLayout`, a device target folder or a mapping label never reorganises files already on the NAS |

## Release checklist

1. `dotnet build` + `dotnet test` green; `.\scripts\build-android-apk.ps1 -Test -Lint` green.
2. New settings/migrations/endpoints documented in `doc/`.
3. Version bump: `android/app/build.gradle.kts` (`versionCode`, `versionName`).
4. `dotnet publish src\FamilyPhotoSync.Server -c Release -o <folder>`; `.\scripts\build-android-apk.ps1 -Configuration Release`; tag the APK.
5. Verify on a real phone: onboarding, upload, dedup re-run, cleanup dialog.
6. Keep the previous publish folder for rollback ([operations.md](./operations.md#upgrade)).
