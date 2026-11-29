# Configuration reference

Configuration is standard ASP.NET Core configuration:

1. `appsettings.json`
2. `appsettings.{Environment}.json` (e.g. `appsettings.Development.json`)
3. Environment variables (`Section__Key`, double underscore)
4. Command-line arguments
5. **Database overrides** for NAS/SMTP values saved in the Web Admin UI — these win over 1–4

The default environment for a published service is `Production`; `dotnet run` in this repo uses
`Development` through `launchSettings.json`.

`appsettings.Development.json` and `appsettings.Production.json` are git-ignored because they hold
machine-specific values. For a local run, copy the template
[`appsettings.example.json`](../src/FamilyPhotoSync.Server/appsettings.example.json) (local `data/`
folders, `AssetStorage:AllowNonUncTargets = true`) next to the server project:

```powershell
Copy-Item src\FamilyPhotoSync.Server\appsettings.example.json src\FamilyPhotoSync.Server\appsettings.Development.json
```

---

## Full example

```jsonc
{
  "Kestrel": { "Endpoints": { "Http": { "Url": "http://0.0.0.0:5080" } } },

  "Server": {
    "DatabaseDirectory": "",            // empty => %ProgramData%\FamilyPhotoSync\data
    "DataProtectionKeyDirectory": "",   // empty => %ProgramData%\FamilyPhotoSync\keys
    "DataProtectionKeyScope": "CurrentUser",  // or "LocalMachine"
    "PublicBaseUrl": ""                 // empty => derived from the request (QR codes)
  },

  "AdminAuth": {
    "Username": "admin",
    "Password": "CHANGE_ME_ADMIN"       // clear text by design; change it before exposing the UI
  },

  "NasSmbPolicy": {
    "Host": "192.168.1.50",
    "ShareName": "FamilyPhotos",
    "Domain": "",
    "Username": "photosync_svc",
    "Password": "CHANGE_ME",            // bootstrap only, encrypted on first boot
    "EncryptedPassword": "",            // alternative: pre-encrypted value
    "LocalMountPath": "",               // e.g. /mnt/nas on Linux, overrides the UNC root
    "ReconnectOnFailure": true,
    "HealthCheckIntervalMinutes": 15
  },

  "StagingIngest": {
    "PollingIntervalSeconds": 30,
    "FileSettleDelaySeconds": 8,
    "MaxFilesPerPass": 0,               // 0 = unlimited
    "AllowedExtensions": [".jpg", ".jpeg", ".png", ".heic", ".heif", ".dng", ".raw",
                          ".mp4", ".mov", ".3gp", ".mkv", ".avi", ".webp"],
    "Mappings": [ /* seed only, see below */ ]
  },

  "Smtp": {
    "Host": "",
    "Port": 587,
    "UseStartTls": true,
    "UseSslOnConnect": false,
    "Username": "",
    "Password": "",
    "FromAddress": "",
    "FromDisplayName": "FamilyPhotoSync",
    "ToAddresses": [],
    "TimeoutSeconds": 30
  },

  "Digest": {
    "Enabled": false,
    "SendHourLocal": 20,
    "SubjectPrefix": "[FamilyPhotoSync]",
    "IncludeRecentAssets": true
  },

  "AndroidClientPolicy": {
    "RetentionDays": 14,
    "PreferredSyncHour": 2,             // default hour for new device schedules
    "MaxUploadBytes": 8589934592,
    "RequireSha256Header": true
  },

  "AssetStorage": {
    "StagingFolderName": ".staging",
    "DateFolderLayout": "Month",        // Month => {yyyy}/{MM}; Day => {yyyy}/{MM}/{dd}
    "ShortHashLength": 6,
    "AllowNonUncTargets": false
  },

  "Gallery": {
    "CacheSeconds": 300,                // reuse a scan of the share for 5 minutes
    "ExcludedFolders": []               // e.g. [ "LucaPhone", "2015/12/OldPhone" ]
  }
}
```

---

## `Server`

| Key | Type | Default | Meaning |
| --- | --- | --- | --- |
| `DatabaseDirectory` | path | `%ProgramData%\FamilyPhotoSync\data` on Windows | Folder for `FamilyPhotoSync.db`. Relative paths resolve against the content root. **Must be local storage**, never the SMB share (SQLite locking) |
| `DataProtectionKeyDirectory` | path | `%ProgramData%\FamilyPhotoSync\keys` | Key ring encrypting the SMB/SMTP passwords and device tokens |
| `DataProtectionKeyScope` | `CurrentUser` \| `LocalMachine` | `CurrentUser` | DPAPI scope that protects the key ring (Windows). Use `LocalMachine` if the same catalog+keys must be readable by a different account than the one that created them (e.g. `dotnet run` → Windows service) |
| `PublicBaseUrl` | URL | *(empty)* | Base URL written into onboarding QR codes. Empty = derived from the request host, i.e. **whatever address you browsed with** — generating a QR from `localhost` yields a URL the phones cannot reach. Editable without a restart in **Settings → Server address for Android phones** (also offered inline on the Devices page when it detects a loopback address); the UI value overrides this file |

Both directories are created on startup; changing them requires a restart.

## `AdminAuth`

Single application password for the whole Web Admin UI (the public gallery excludes itself).

| Key | Type | Default | Meaning |
| --- | --- | --- | --- |
| `Username` | string | `admin` | Login name for `/Login` |
| `Password` | string | `CHANGE_ME_ADMIN` | **Clear text in `appsettings.json` by design.** Compared in constant time |

- The password is a *single* credential: there are no user accounts, no roles and no server-side
  sessions beyond the auth cookie (8 hours, sliding, `HttpOnly`, `SameSite=Lax`).
- Ships with `CHANGE_ME_ADMIN`; while that value is in use the UI shows a red banner and the server
  logs a startup warning. **Change it before the service is reachable from other devices.**
- An empty `Username` or `Password` disables the gate entirely (used by the test suite). Do not
  publish like that.
- Changing the value in the file takes effect for new logins after a restart; existing cookies stay
  valid until they expire (delete `data/` cookies or the device's site data to force re-login).
- There is no password reset flow: edit the file and restart.

## `NasSmbPolicy`

| Key | Type | Default | Meaning |
| --- | --- | --- | --- |
| `Host` | string | — | NAS IP or hostname. Must not contain a drive letter or port |
| `ShareName` | string | — | Share name without slashes |
| `Domain` | string? | `null` | Workgroup/domain prefix for `DOMAIN\user` |
| `Username` | string | — | Dedicated service account |
| `Password` | string | — | Plain bootstrap password; encrypted into `AppSettings` on first boot. Remove it afterwards |
| `EncryptedPassword` | string? | `null` | Alternative bootstrap: a value already encrypted by the same Data Protection key ring |
| `LocalMountPath` | string? | `null` | Fully qualified local path used **instead of** `\\{Host}\{ShareName}` — e.g. `/mnt/nas` on Linux where a `cifs` mount already provides the share. Requires `AssetStorage:AllowNonUncTargets = true`. Editable in **Settings → NAS**, validated to be an absolute path |
| `ReconnectOnFailure` | bool | `true` | Tear down stale sessions and re-authenticate |
| `HealthCheckIntervalMinutes` | int | `15` | Default probe interval; the UI value overrides it |

The effective share root is `LocalMountPath` when set, otherwise `\\{Host}\{ShareName}`. Any additional
target root configured on a mapping must be inside that share
([storage-pipeline.md](./storage-pipeline.md#path-rules)).

## `StagingIngest`

| Key | Type | Default | Meaning |
| --- | --- | --- | --- |
| `PollingIntervalSeconds` | int | `30` | Delay between passes (minimum 5) |
| `FileSettleDelaySeconds` | int | `8` | Files modified more recently than this are skipped until they settle |
| `MaxFilesPerPass` | int | `0` | Cap on files submitted to the pipeline per mapping per pass (stored + duplicate + ingest failure); `0` = unlimited |
| `AllowedExtensions` | string[] | 13 media extensions | Case-insensitive extension filter |
| `Mappings` | array | 2 examples | **Seed only**: inserted into SQLite when the table is empty, then the UI owns the list |

### `StagingIngest:Mappings[]` (seed entries)

| Key | Meaning |
| --- | --- |
| `Name` | Unique mapping name shown in the UI |
| `SourceLocalPath` | Fully qualified local folder on the PC |
| `TargetNasRoot` | UNC root of the archive |
| `TargetDeviceLabel` | Source identity and default archive folder |
| `TargetSubfolder` | Optional archive folder; nested values such as `Family/Luca` are allowed. Empty stores directly in the date folder |
| `SourceKeepDays` | Minimum source-file age in days before `DeleteSource` may remove it; `0` deletes after successful ingest |
| `IncludeSubdirectories` | Recurse into subfolders |
| `PostIngestAction` | `KeepSource` or `DeleteSource` |
| `IsEnabled` | Process this mapping |

Seeding is skipped entirely once at least one mapping exists, so deleted seed entries do not come
back after a restart.

## `Smtp`

| Key | Type | Default | Meaning |
| --- | --- | --- | --- |
| `Host` | string | — | SMTP server; empty disables sending |
| `Port` | int | `587` | 587 for STARTTLS, 465 for implicit TLS |
| `UseStartTls` | bool | `true` | Upgrade the connection with STARTTLS |
| `UseSslOnConnect` | bool | `false` | Implicit TLS (wins over `UseStartTls`) |
| `Username` / `Password` | string | — | Password is encrypted at rest; leave empty for anonymous relays |
| `FromAddress` / `FromDisplayName` | string | — | Envelope sender |
| `ToAddresses` | string[] | `[]` | Recipients; the UI accepts `;`/`,`/space separated input |
| `TimeoutSeconds` | int | `30` | Socket timeout (minimum 5) |

## `Digest`

| Key | Type | Default | Meaning |
| --- | --- | --- | --- |
| `Enabled` | bool | `false` | Send the scheduled daily report |
| `NotifyOnSync` | bool | `true` | Send a **sync report** after every phone backup pass and after a staging pass that ingested files (manual staging runs always report). Needs SMTP + recipients; independent of `Enabled` |
| `SendHourLocal` | int | `20` | Local hour (0–23) of the daily send |
| `SubjectPrefix` | string | `[FamilyPhotoSync]` | Prefix of the subject line |
| `IncludeRecentAssets` | bool | `true` | Adds the 10 most recent files to the e-mail |

Daily digest subject: `{SubjectPrefix} Daily backup report {yyyy-MM-dd}`. The window is the last 24 hours;
the body also lists per-source totals, mapping errors, the last 10 errors and the NAS status.

Sync report subject: `{SubjectPrefix} {device or mapping} sync report — 3 new`. One mail per phone pass
and per staging pass that stored files; the body lists scanned, new, already-archived and failed counts
(failures are highlighted). A delivery failure is logged and never fails the sync.

## `AndroidClientPolicy`

| Key | Type | Default | Meaning |
| --- | --- | --- | --- |
| `RetentionDays` | int | `14` | Default number of days a phone keeps a verified file. `0` disables the automatic cleanup reminder. The phone-side keep window (app Settings, default 60 days) is a floor on top |
| `PreferredSyncHour` | int | `2` | Hour pre-filled when a **new** device is enrolled; the real schedule is per device (Devices → Edit) |
| `MaxUploadBytes` | long | `8589934592` (8 GB) | Kestrel request-body limit **and** the value reported to clients |
| `RequireSha256Header` | bool | `true` | Reject uploads without `X-Sha256` |

Per-device `RetentionDaysOverride` (Devices page) wins over `RetentionDays`. The per-device schedule
(`ScheduleEnabled`, `ScheduleFrequency`, `ScheduleHour`, `ScheduleMinute`, `ScheduleDayOfWeek`) lives in
SQLite, not here, because it is set device by device in the UI:
`Daily` at `HH:mm`, or `Weekly` on `DayOfWeek` at `HH:mm` (`0` = Sunday … `6` = Saturday). Clients are
notified through `GET /api/sync/policy` — see [server-api.md](./server-api.md#get-apisyncpolicy).

## `AssetStorage`

| Key | Type | Default | Meaning |
| --- | --- | --- | --- |
| `StagingFolderName` | string | `.staging` | Temp folder under each target root; abandoned `*.tmp` files older than 6 h are swept |
| `DateFolderLayout` | `Month` \| `Day` | `Month` | `Month` groups files per month (`{yyyy}/{MM}/{subfolder}`); `Day` restores the older `{yyyy}/{MM}/{dd}` layout. Only affects new files — nothing is moved |
| `ShortHashLength` | int | `6` | Length of the hash suffix used for name collisions |
| `AllowNonUncTargets` | bool | `false` | **Development only.** Allows fully-qualified local paths as target roots (also required when `NasSmbPolicy:LocalMountPath` is used). The `appsettings.example.json` template sets `true` |

## `Gallery`

| Key | Type | Default | Meaning |
| --- | --- | --- | --- |
| `CacheSeconds` | int | `300` | Seconds a scan of the share is reused by `/Gallery` and `/Gallery/Month`. While the value is valid, months, counts and filters are answered from memory; after it expires the previous scan is served once more while a background refresh runs, so no page view waits for a full enumeration. The index is also written to `{DataDirectory}/gallery-index.txt` and reused after a restart (then refreshed in the background if older than this window). `0` disables the cache: the share is re-read on every request |
| `ExcludedFolders` | string[] | `[]` | Target subfolders under `{yyyy}/{MM}` the gallery ignores completely: they are not enumerated (the folders are pruned, not scanned and filtered), not counted, not offered as a filter button, and their files answer `404` on `/gallery/*`. Entries are folder names such as `OldPhone` or `Family/Luca`; a date prefix is accepted as well (`2015/12/OldPhone` → `OldPhone`), and excluding a folder also hides everything below it. Use it on a huge archive to leave out the folders you never browse |

```json
"Gallery": {
  "CacheSeconds": 300,
  "ExcludedFolders": [ "OldPhone", "2015/12/OldTablet" ]
}
```

Thumbnails are cached separately (one JPEG per source file, under `{DataDirectory}/thumbnails`) and are
not affected by `CacheSeconds`: the browser keeps them via `ETag`/`Cache-Control`, and a source file
that cannot be decoded is remembered so it is not read from the NAS again.

## `Kestrel`

Listening address comes from the standard Kestrel configuration:

```json
{ "Kestrel": { "Endpoints": { "Http": { "Url": "http://0.0.0.0:5080" } } } }
```

`0.0.0.0` makes the UI reachable from the phones; use `http://127.0.0.1:5080` if only the PC should
reach it. You can also use `ASPNETCORE_URLS` or `--urls`. A restart is required.

---

## Values owned by the database

These are edited in the Web Admin UI and stored in the `AppSettings` table. When present they
override `appsettings.json`; deleting the row falls back to the file again.

| Setting key | UI field |
| --- | --- |
| `NasSmb.Host` | NAS host |
| `NasSmb.ShareName` | Share name |
| `NasSmb.Domain` | Domain / workgroup |
| `NasSmb.Username` | Username |
| `NasSmb.PasswordProtected` | New password (encrypted) |
| `NasSmb.LocalMountPath` | Local mount path used instead of the UNC root |
| `NasSmb.ReconnectOnFailure` | Reconnect automatically |
| `NasSmb.HealthCheckIntervalMinutes` | Health check interval |
| `Smtp.Host`, `Smtp.Port`, `Smtp.UseStartTls`, `Smtp.UseSslOnConnect`, `Smtp.Username`, `Smtp.FromAddress`, `Smtp.FromDisplayName`, `Smtp.ToAddresses` | SMTP form |
| `Smtp.PasswordProtected` | SMTP password (encrypted) |
| `Server.PublicBaseUrl` | Server address used in QR codes (Settings → *Server address for Android phones*) |

Passwords are never returned: the UI shows the mask `••••••••` and an empty password field means
"keep the stored value".

The two Settings forms are **independent**: each one validates and saves only its own fields, so
saving SMTP never rewrites the NAS block (and vice versa).

## Which changes need a restart

| Change | Effect |
| --- | --- |
| `Kestrel:*` | restart |
| `AdminAuth:*` | restart (existing auth cookies keep working until they expire) |
| `Server:DatabaseDirectory`, `Server:DataProtectionKeyDirectory`, `Server:DataProtectionKeyScope` | restart (applied at startup) |
| `Server:PublicBaseUrl` | immediately when saved in the UI; file edits are picked up on the next request (the UI value still wins) |
| `StagingIngest:PollingIntervalSeconds` / `FileSettleDelaySeconds` / `MaxFilesPerPass` / `AllowedExtensions` | next pass (file watcher reloads `appsettings.json`) |
| `AndroidClientPolicy:*`, `Digest:*`, `AssetStorage:*`, `Gallery:*` | picked up on next use |
| `NasSmbPolicy:*` bootstrap values | only used until a UI value is stored |
| `StagingIngest:Mappings` | ignored after the first boot — use the Mappings page |

## Environment-variable examples

```powershell
$env:NasSmbPolicy__Host = '192.168.1.50'
$env:NasSmbPolicy__ShareName = 'FamilyPhotos'
$env:Server__DatabaseDirectory = 'E:\FamilyPhotoSync\db'
$env:AdminAuth__Password = 'a-long-family-password'
$env:Digest__Enabled = 'true'
$env:Kestrel__Endpoints__Http__Url = 'http://0.0.0.0:5080'
```

For a Windows service, put them in the service registry or publish an `appsettings.Production.json`
next to the executable.

## Validating the configuration

- Settings page shows the effective share root and any validation error
  (`Mapped drive letters are not allowed…`, `A UNC path must contain a host and a share name.`,
  `The NAS host must be an IP address or hostname…`).
- `GET /healthz` returns `503` until the share is writable — see [server-api.md](./server-api.md#get-healthz).
- The Activity page records every configuration change (`NAS connection settings updated from the
  Web Admin UI.`).
