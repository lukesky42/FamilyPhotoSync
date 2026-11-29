# Architecture

## Goals and constraints

- **Original quality only.** No transcoding, no downscaling; phone uploads must use
  `MediaStore.setRequireOriginal`.
- **Integrity first.** Every byte written is hashed; Android uploads are rejected when the advertised
  SHA-256 differs (`422`).
- **Never lose data on failure.** Bytes go to `.staging/*.tmp` and only become visible at the final
  path after the hash/dedup checks pass.
- **One household, one LAN, one archive.** No cluster, no queue, no external database — a single
  process, SQLite on local disk, SMB to the NAS.
- **Unattended operation.** Background workers, a sync report e-mail after every pass and an optional
  daily digest; the UI is for setup and
  troubleshooting.

## Component view

```mermaid
flowchart LR
    subgraph Phone["Android phones"]
        WM["WorkManager<br/>per-device schedule"] --> ENG["SyncEngine"]
        ENG --> MS["MediaStore<br/>setRequireOriginal"]
        ENG --> OK["OkHttp<br/>streaming body"]
    end

    subgraph Server[".NET 10 host (Kestrel :5080)"]
        API["SyncApi<br/>/api/sync/*"]
        UI["Razor Pages<br/>admin UI + cookie auth"]
        GAL["Gallery pages + /gallery/*<br/>public, anonymous"]
        SW["StagingIngestWorker"]
        NW["NasHealthCheckWorker"]
        DW["DailyDigestWorker"]
        ST["AssetStorageService<br/>.tmp + SHA-256 + dedup"]
        SMB["ISmbSessionManager<br/>WNetAddConnection2"]
        SET["Settings providers<br/>Data Protection"]
        DB[("SQLite<br/>local disk")]
        MAIL["MailKit"]
        ACT["ActivityLog"]
    end

    subgraph NAS["NAS (SMB)"]
        SHARE[["\\HOST\Share"]]
    end

    subgraph Desktop["Desktop folders"]
        SRC[["iCloud / Dropbox / camera"]]
    end

    OK -->|"POST /api/sync/upload"| API
    OK -->|"POST /api/sync/report"| API
    SRC --> SW
    API --> ST
    SW --> ST
    ST --> SMB --> SHARE
    ST --> DB
    ST --> ACT --> DB
    API --> DB
    UI --> DB
    GAL -->|"read files"| SHARE
    UI --> SET --> DB
    NW --> SMB
    NW --> DB
    API -->|"sync report"| MAIL
    SW -->|"sync report"| MAIL
    DW --> DB
    DW --> MAIL
    SET -.->|"encrypted"| DB
```

| Layer | Types |
| --- | --- |
| Host / composition | [`Program.cs`](../src/FamilyPhotoSync.Server/Program.cs), [`ServiceCollectionExtensions.cs`](../src/FamilyPhotoSync.Core/ServiceCollectionExtensions.cs) |
| Inbound HTTP | [`SyncApi`](../src/FamilyPhotoSync.Server/Api/SyncApi.cs), [`GalleryApi`](../src/FamilyPhotoSync.Server/Api/GalleryApi.cs), [`Pages`](../src/FamilyPhotoSync.Server/Pages) |
| Auth | [`AdminAuthOptions`](../src/FamilyPhotoSync.Core/Options/AdminAuthOptions.cs), [`AdminAuthRequirement`](../src/FamilyPhotoSync.Server/Infrastructure/AdminAuthRequirement.cs) (fallback policy), Razor Pages `/Login` |
| Orchestration | [`StagingIngestRunner`](../src/FamilyPhotoSync.Core/Services/StagingIngestRunner.cs), [`NasMonitorService`](../src/FamilyPhotoSync.Core/Services/NasMonitorService.cs), [`DigestService`](../src/FamilyPhotoSync.Core/Services/DigestService.cs), [`SyncNotificationService`](../src/FamilyPhotoSync.Core/Services/SyncNotificationService.cs) |
| Domain / IO | [`AssetStorageService`](../src/FamilyPhotoSync.Core/Storage/AssetStorageService.cs), [`ArchivePathBuilder`](../src/FamilyPhotoSync.Core/Storage/ArchivePathBuilder.cs), [`MediaDateResolver`](../src/FamilyPhotoSync.Core/Storage/MediaDateResolver.cs), [`NasPath`](../src/FamilyPhotoSync.Core/Storage/NasPath.cs), [`ISmbSessionManager`](../src/FamilyPhotoSync.Core/Smb/ISmbSessionManager.cs) |
| Gallery | [`ArchiveBrowser`](../src/FamilyPhotoSync.Server/Infrastructure/ArchiveBrowser.cs) (path sandbox), [`ThumbnailService`](../src/FamilyPhotoSync.Server/Infrastructure/ThumbnailService.cs) (SkiaSharp + disk cache) |
| Cross-cutting | [`ActivityLog`](../src/FamilyPhotoSync.Core/Services/ActivityLog.cs), [`SecretProtector`](../src/FamilyPhotoSync.Core/Security/SecretProtector.cs), [`AppSettingsStore`](../src/FamilyPhotoSync.Core/Services/AppSettingsStore.cs) |

## Processes and timers

| Hosted service | First action | Loop |
| --- | --- | --- |
| `StagingIngestWorker` | waits 5 s | run all enabled mappings → sweep stale `.tmp` (> 6 h) → wait `PollingIntervalSeconds` (min 5 s) |
| `NasHealthCheckWorker` | waits 2 s | `EnsureConnectedAsync` → wait the UI/configured interval (min 1 min) |
| `DailyDigestWorker` | sleeps until `Digest:SendHourLocal` | send digest → sleep 24 h; on failure wait 5 min and retry |

All services are `BackgroundService` instances registered as singletons; long work is delegated to
singletons that create their own DI scopes for EF Core (a `DbContext` is never shared across
threads).

## Android upload flow

```mermaid
sequenceDiagram
    participant P as Phone
    participant A as SyncApi
    participant S as AssetStorageService
    participant N as NAS

    P->>P: query MediaStore (oldest first)
    P->>P: ledger filter (already verified?)
    P->>P: SHA-256 of the original stream
    P->>A: GET /api/sync/verify?sha256=…
    A-->>P: { exists }
    alt not on server
        P->>A: POST /api/sync/upload<br/>X-File-Name, X-Sha256, X-Captured-Utc
        A->>A: device token → AndroidDevices (fixed-time compare)
        A->>A: NAS status fresh? else probe
        A->>S: IngestAsync(stream, TargetSubfolder = device.TargetSubfolder)
        S->>N: write .staging/{guid}.tmp (streaming hash)
        S->>S: compare with X-Sha256 → 422 on mismatch
        S->>S: dedup (label,hash) + destination content
        S->>N: move to YYYY/MM[/DD]/<target>/name
        S->>S: insert SyncedAsset + ActivityLog
        S-->>A: Stored / Duplicate
        A-->>P: 201 / 200 (+ relativePath)
    end
    P->>P: ledger.markVerified(key)
```

Status mapping: `201` stored, `200` duplicate, `422` hash mismatch, `400` invalid request,
`401` unknown/disabled token, `413` body over `MaxUploadBytes`, `503` NAS unavailable,
`500` unexpected. Details in [server-api.md](./server-api.md).

## Desktop staging flow

```mermaid
flowchart TD
    A["Load enabled mappings + ledger (180 d)"] --> B{"target root valid UNC?"}
    B -- no --> E["LastError = reason"]
    B -- yes --> C{"source folder exists?"}
    C -- no --> F["skip, LastRunUtc updated"]
    C -- yes --> G{"UNC target?"}
    G -- yes --> H["EnsureConnectedAsync"]
    H -- failed --> E
    H -- ok --> I["enumerate allowed media"]
    G -- no --> I
    I --> J{"modified < now - settle?"}
    J -- no --> K["deferred"]
    J -- yes --> L{"fingerprint in ledger?"}
    L -- yes --> M["duplicate (no hashing)"]
    L -- no --> N["IngestAsync"]
    N --> O{"Stored / Duplicate?"}
    O -- yes --> P["ledger + PostIngestAction"]
    O -- no --> Q["failed, keep source"]
```

The ledger fingerprint is `(SourcePath, SizeBytes, LastWriteTimeUtc)` truncated to milliseconds, so
`KeepSource` mappings do not re-hash the same files on every poll. Entries are pruned after 180 days.

## NAS session lifecycle

```mermaid
stateDiagram-v2
    [*] --> Unknown
    Unknown --> Probing: EnsureConnectedAsync
    Probing --> Connected: write probe OK
    Probing --> Recovering: probe failed
    Recovering --> Connected: WNetAddConnection2 OK + probe OK
    Recovering --> Failed: error mapped (1326, 53, 5, 67, 1219…)
    Connected --> Probing: next health check / upload
    Failed --> Recovering: next health check
```

- The probe writes and deletes `.fps-write-probe-{guid}.tmp` in the share root, so "connected"
  always means **writable**.
- `WNetAddConnection2` binds the credentials to the service logon session (Windows). A stale handle is
  torn down with `WNetCancelConnection2` and retried once (`85`, `1202`, `1219`).
- `NasStatusState` is a volatile singleton snapshot shared by the API, UI and workers. Uploads
  re-probe when the snapshot is older than 2 minutes.
- On non-Windows hosts `MountedShareSmbSessionManager` assumes the OS mounted the share and only
  verifies writability.

## Gallery flow

```mermaid
flowchart LR
    B["Browser (no login)"] --> GI["/Gallery<br/>month index"]
    GI --> GM["/Gallery/Month?year&month"]
    GM --> GV["/Gallery/View?path=…"]
    GM --> TH["/gallery/thumb?path=…"]
    GV --> DL["/gallery/download?path=…"]
    TH --> AB["IArchiveBrowser<br/>sandbox + resolve"]
    DL --> AB
    AB --> ROOT[["storage root<br/>(share or local mount)"]]
    TH --> TC[("thumbnail cache<br/>{DataDirectory}/thumbnails")]
    GI -.->|"month scan"| ROOT
```

- `ArchiveBrowser` walks `{root}/{yyyy}/{MM}/**` once per cache window (`Gallery:CacheSeconds`), groups
  by month and by first-level folder (device or target folder), and resolves every request back through
  a containment check: no `..`, `:`, dot directories, symlink escapes or non-media extensions.
  `Gallery:ExcludedFolders` prunes whole target folders from that walk (they are never enumerated), and
  a folder filter is answered from the cached per-month/per-folder totals — opening a filter does not
  rescan the share. Concurrent requests share one scan (`_scanGate`); an expired scan is served while a
  background refresh runs, and the totals are written to `{DataDirectory}/gallery-index.txt` so a
  restart does not put a full walk of the share in front of the first visitor.
- Thumbnails are rendered with SkiaSharp and cached on **local** disk, keyed by
  `(path, size, last-write)`; the NAS is only read when the cache misses, and a file that cannot be
  decoded leaves a `.none` marker so it is not retried on every page view. The endpoint returns an
  `ETag` derived from that key plus `Cache-Control`, so browsers reuse their copy. The decoder asks the
  codec which downscaled sizes it supports (`SKCodec.GetScaledDimensions` — JPEG: 1/2, 1/4, …) and only
  then resizes to 480 px, because Skia refuses arbitrary target sizes. HEIC/RAW return `415` and the UI shows
  a placeholder instead.
- Downloads stream from the NAS with range support, so the browser can seek inside videos without
  copying the file to the server disk.

## Design decisions

| Decision | Why | Trade-off |
| --- | --- | --- |
| Single in-process `SemaphoreSlim` around staging → commit | dedup/collision checks stay race-free with no distributed lock or DB transaction over SMB | uploads are serialized; fine for a handful of phones + one desktop |
| Phone computes SHA-256 before uploading | server can reject corruption and dedup without trusting the client; hash is also the dedup key | each file is read twice on the phone (hash, then upload) |
| Hash the destination file on collision | avoids `_hash6` renames when the same photo arrives under a different name | one extra read per collision |
| Catalog on local SSD, never SMB | SQLite needs reliable locking/WAL | the catalog is not part of the NAS backup; back it up separately |
| `AppSettings` overrides `appsettings.json` for secrets | UI edits survive publishes; file stays a bootstrap | two places to look — documented in [configuration.md](./configuration.md) |
| Data Protection for secrets **and** device tokens | one key ring, DPAPI-protected on Windows | rotating the key ring requires re-entering secrets and re-onboarding phones |
| Ledger instead of "delete after ingest" only | `KeepSource` mappings and re-polling must not re-upload | 180-day pruning window |
| Consent-based local deletion | Android forbids silent deletion of other apps' media | one confirmation dialog per cleanup batch |
| Automatic backups need two switches | the household decides per phone (client) and per device (server) without touching the other side | two places to look; both are shown in the app and on the device page |
| Per-device schedule in SQLite, not `appsettings` | each phone is different and the admin edits it in the UI while the service runs | not visible in the config file (documented in [configuration.md](./configuration.md#androidclientpolicy)) |
| Monthly layout by default (`{yyyy}/{MM}`) | a month is the unit people browse; fewer folders on the NAS and in the gallery | one folder may hold thousands of files; `AssetStorage:DateFolderLayout = Day` restores the old scheme |
| Per-device `TargetSubfolder`, empty = month root | one phone may want its own folder, another wants everything mixed | files are never moved when the value changes |
| Single clear-text admin password in `appsettings.json` | recoverable on a home server, zero user management | one shared credential; the UI warns while the default is in use |
| Public gallery without login | the point is browsing from any TV/tablet in the house | anyone on the LAN can download the archive |
| `EnsureCreated` replaced by migrations | schema evolution for a long-lived service | pre-existing dev databases must be recreated |

## Failure handling

| Failure | Behaviour |
| --- | --- |
| NAS offline during upload | `503 nasUnavailable`; phone keeps the file and retries later; worker reports the mapping as failed |
| Hash mismatch | `.tmp` deleted, `422`, warning in the Activity log, nothing in the catalog |
| Name collision, different bytes | stored as `{stem}_{hash6}{ext}`; logged as "Stored … (name collision)" |
| Identical bytes already at the destination | treated as duplicate, `.tmp` deleted |
| File locked while staging | skipped this pass (`failed`), retried next poll |
| Process killed mid-upload | `.tmp` remains; swept after 6 h |
| DB write fails after the file move | file stays on the NAS, error logged; a retry re-detects it as duplicate by content |
| SMTP failure | digest worker logs, waits 5 min, retries; sync reports log the failure and the sync continues |
| Invalid device token (401) | phone stops the pass and asks to re-scan the QR |

## Extension points

| Interface | Default | Replace to… |
| --- | --- | --- |
| `ISmbSessionManager` | Windows `WNetAddConnection2` / mounted share | use a different credential store or protocol |
| `IAssetStorageService` | atomic writer described above | add thumbnails, encryption, object storage |
| `IMediaDateResolver` | MetadataExtractor EXIF/QuickTime | use a different metadata source |
| `IEmailSender` | MailKit SMTP | use a webhook or a different mail service |
| `IActivityLog` | SQLite + `ILogger` | add Seq/Application Insights sinks |
| `IAndroidDeviceService` | SQLite + Data Protection tokens | integrate with an identity provider |
| `IArchiveBrowser` | share-root sandbox over the resolved storage root | swap SMB for WebDAV/S3 |
| `IThumbnailService` | SkiaSharp JPEG 480 px + disk cache | use libvips or pre-generated proxies |

## Non-goals

- No multi-user accounts or per-user permissions; a single application password gates the admin UI and
  the gallery is public ([security.md](./security.md)).
- No editing of archived files from the UI — the archive is append-only by design (the gallery can only
  read and download).
- No cloud relay; everything stays on the local network.
