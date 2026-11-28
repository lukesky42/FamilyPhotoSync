# Configuration reference

Configuration is standard ASP.NET Core configuration:

1. `appsettings.json`
2. `appsettings.{Environment}.json` (e.g. `appsettings.Development.json`)
3. Environment variables (`Section__Key`, double underscore)
4. Command-line arguments
5. **Database overrides** for NAS/SMTP values saved in the Web Admin UI — these win over 1–4

The default environment for a published service is `Production`; `dotnet run` in this repo uses
`Development` through `launchSettings.json`.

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

  "NasSmbPolicy": {
    "Host": "192.168.1.50",
    "ShareName": "FamilyPhotos",
    "Domain": "",
    "Username": "photosync_svc",
    "Password": "CHANGE_ME",            // bootstrap only, encrypted on first boot
    "EncryptedPassword": "",            // alternative: pre-encrypted value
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
    "PreferredSyncHour": 2,
    "MaxUploadBytes": 8589934592,
    "RequireSha256Header": true
  },

  "AssetStorage": {
    "StagingFolderName": ".staging",
    "ShortHashLength": 6,
    "AllowNonUncTargets": false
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

## `NasSmbPolicy`

| Key | Type | Default | Meaning |
| --- | --- | --- | --- |
| `Host` | string | — | NAS IP or hostname. Must not contain a drive letter or port |
| `ShareName` | string | — | Share name without slashes |
| `Domain` | string? | `null` | Workgroup/domain prefix for `DOMAIN\user` |
| `Username` | string | — | Dedicated service account |
| `Password` | string | — | Plain bootstrap password; encrypted into `AppSettings` on first boot. Remove it afterwards |
| `EncryptedPassword` | string? | `null` | Alternative bootstrap: a value already encrypted by the same Data Protection key ring |
| `ReconnectOnFailure` | bool | `true` | Tear down stale sessions and re-authenticate |
| `HealthCheckIntervalMinutes` | int | `15` | Default probe interval; the UI value overrides it |

The effective share root is `\\{Host}\{ShareName}`. Any additional target root configured on a
mapping must be inside that share ([storage-pipeline.md](./storage-pipeline.md#path-rules)).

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
| `TargetDeviceLabel` | Value used as `{Label}` in the destination path |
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
| `Enabled` | bool | `false` | Send the daily report |
| `SendHourLocal` | int | `20` | Local hour (0–23) of the daily send |
| `SubjectPrefix` | string | `[FamilyPhotoSync]` | Prefix of the subject line |
| `IncludeRecentAssets` | bool | `true` | Adds the 10 most recent files to the e-mail |

Subject: `{SubjectPrefix} Daily backup report {yyyy-MM-dd}`. The window is the last 24 hours; the
body also lists per-source totals, mapping errors, the last 10 errors and the NAS status.

## `AndroidClientPolicy`

| Key | Type | Default | Meaning |
| --- | --- | --- | --- |
| `RetentionDays` | int | `14` | Days a phone keeps a verified file. `0` disables local deletion |
| `PreferredSyncHour` | int | `2` | Local hour on the phone for the daily run (WorkManager initial delay) |
| `MaxUploadBytes` | long | `8589934592` (8 GB) | Kestrel request-body limit **and** the value reported to clients |
| `RequireSha256Header` | bool | `true` | Reject uploads without `X-Sha256` |

Per-device `RetentionDaysOverride` (Devices page) wins over `RetentionDays`.

## `AssetStorage`

| Key | Type | Default | Meaning |
| --- | --- | --- | --- |
| `StagingFolderName` | string | `.staging` | Temp folder under each target root; abandoned `*.tmp` files older than 6 h are swept |
| `ShortHashLength` | int | `6` | Length of the hash suffix used for name collisions |
| `AllowNonUncTargets` | bool | `false` | **Development only.** Allows fully-qualified local paths as target roots. `appsettings.Development.json` sets `true` |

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
| `Server:DatabaseDirectory`, `Server:DataProtectionKeyDirectory`, `Server:DataProtectionKeyScope` | restart (applied at startup) |
| `Server:PublicBaseUrl` | immediately when saved in the UI; file edits are picked up on the next request (the UI value still wins) |
| `StagingIngest:PollingIntervalSeconds` / `FileSettleDelaySeconds` / `MaxFilesPerPass` / `AllowedExtensions` | next pass (file watcher reloads `appsettings.json`) |
| `AndroidClientPolicy:*`, `Digest:*`, `AssetStorage:*` | picked up on next use |
| `NasSmbPolicy:*` bootstrap values | only used until a UI value is stored |
| `StagingIngest:Mappings` | ignored after the first boot — use the Mappings page |

## Environment-variable examples

```powershell
$env:NasSmbPolicy__Host = '192.168.1.50'
$env:NasSmbPolicy__ShareName = 'FamilyPhotos'
$env:Server__DatabaseDirectory = 'E:\FamilyPhotoSync\db'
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
