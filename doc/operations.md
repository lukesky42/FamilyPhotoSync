# Operations runbook

Deploying, running, monitoring, backing up and recovering the service.

## Platform support

| Platform | Host | SMB credentials | Android uploads | Notes |
| --- | --- | --- | --- | --- |
| Windows 10/11, Server | Windows Service via `UseWindowsService` | ✅ `WNetAddConnection2` binds credentials to the service logon session | ✅ | Fully supported |
| Linux (systemd) | Works (`dotnet FamilyPhotoSync.Server.dll`) | ✅ via a `cifs` mount + `NasSmbPolicy:LocalMountPath` | ✅ the share root becomes the mount path | Set `NasSmbPolicy:LocalMountPath=/mnt/familyphotos` (or the Settings field) and `AssetStorage:AllowNonUncTargets=true`. `MountedShareSmbSessionManager` verifies writability only |

If you deploy on Linux, mount the share with `cifs` and point the app at the mount:

```fstab
//192.168.1.50/FamilyPhotos  /mnt/familyphotos  cifs  credentials=/etc/familyphotos.cred,uid=familyphotosync,gid=familyphotosync,iocharset=utf8  0 0
```

```bash
# appsettings.Production.json next to the dll, or environment variables
NasSmbPolicy__LocalMountPath=/mnt/familyphotos
AssetStorage__AllowNonUncTargets=true
```

`MountedShareSmbSessionManager` then verifies writability only (there is no SMB session to establish), and
every pipeline — Android uploads, desktop staging, the gallery — resolves paths under the mount.

## Windows service

```powershell
.\scripts\production-service.ps1 -Action Install
```

- Run PowerShell as Administrator. The default install location is `assets\production`, which is
  gitignored; use `-InstallDirectory` to choose another deployment folder.
- Deploy subsequent releases with
  `.\scripts\production-service.ps1 -Action Update`. The script publishes to a temporary directory,
  stops the service for file replacement, then starts it again.
- Updates preserve the installed `appsettings.json` and `localdata`. A missing `appsettings.json` is
  seeded from the publish output; a missing `localdata` is copied from
  `src\FamilyPhotoSync.Server\localdata` when that development folder exists.
- The script installs the service with automatic startup. Use `-ServiceName` to override the
  default `FamilyPhotoSync` service name.

- Service name: `FamilyPhotoSync` (set in `Program.cs` via `UseWindowsService`).
- Runs as **LocalSystem** unless you set an account. Prefer a dedicated account:

  ```powershell
  sc.exe config FamilyPhotoSync obj= "DOMAIN\svc_familyphotosync" password= "…"
  ```

  That account then needs: read on every staging folder, write on
  `Server:DatabaseDirectory` / `DataProtectionKeyDirectory`, **and** the NAS credentials entered in the
  UI (they are bound to this logon session).
- When running as a service, logs also go to the Windows **Event Log** (`Windows Logs → Application`,
  source `FamilyPhotoSync`).

## Linux systemd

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

```bash
sudo systemctl daemon-reload && sudo systemctl enable --now familyphotosync
journalctl -u familyphotosync -f
```

On Linux the Data Protection keys are not DPAPI-protected — restrict the key directory to the service
user (`chmod 700`).

## Network

- Kestrel listens on `http://0.0.0.0:5080` (config `Kestrel:Endpoints:Http:Url`). That is the **bind**
  address; the address phone QR codes advertise is separate and lives in **Settings → Server address
  for Android phones** (`Server:PublicBaseUrl` as file fallback). `0.0.0.0` is what makes the UI and the
  API reachable from the phones at all.
- Open the port for the private LAN only:

  ```powershell
  New-NetFirewallRule -DisplayName "FamilyPhotoSync (LAN)" -Direction Inbound `
    -Protocol TCP -LocalPort 5080 -Action Allow -Profile Private
  ```

- The admin UI is protected by the single application password from `AdminAuth` (default
  `admin` / `CHANGE_ME_ADMIN`) — change it, and keep the port on the trusted LAN anyway because the
  public gallery has no login at all ([security.md](./security.md#web-admin-ui)). Binding to
  `127.0.0.1` plus a reverse proxy with TLS/auth remains the safest option.

## Upgrade

On Windows, run `.\scripts\production-service.ps1 -Action Update` from an elevated PowerShell
session. The default destination is `assets\production`; `-InstallDirectory` can override it.
The deployment preserves `appsettings.json` and `localdata`; it seeds a missing settings file from
the publish output and copies a missing local data folder from the development `localdata` folder
if present. **Migrations run automatically at startup**; check the Event Log for
`DatabaseBootstrapper` / migration errors and open `/healthz`.

Keep a backup before updating if rollback is required. The catalog and key ring remain outside
ordinary publish output unless explicitly configured under `localdata`.

Rolling back a migration is not supported by the app: to downgrade, restore the database file from
backup (see below).

## Keeping settings when moving from a local run to the service

Everything saved in the UI lives **in the SQLite catalog**, not in `appsettings.json`, and the
encrypted secrets are tied to the Data Protection key ring. A `dotnet run` uses
`src\FamilyPhotoSync.Server\data\` while the service uses `%ProgramData%\FamilyPhotoSync\` — so by
default a fresh service starts with an empty catalog.

Pick one of these:

**A. Same storage folder for both (recommended)** — configure absolute paths once, so the trial run
and the service share one catalog:

```jsonc
// appsettings.json (or appsettings.Production.json next to the published exe)
{
  "Server": {
    "DatabaseDirectory": "C:\\FamilyPhotoSync\\data",
    "DataProtectionKeyDirectory": "C:\\FamilyPhotoSync\\keys"
  }
}
```

Grant the service account modify rights on `C:\FamilyPhotoSync`, and never run both instances at the
same time (SQLite takes an exclusive writer lock).

**B. Copy the folders once** — stop the app, then:

```powershell
$src = "C:\Development\FamilyPhotoSync\src\FamilyPhotoSync.Server\data"   # dev location
$dst = "C:\Services\FamilyPhotoSyncData"                                   # or %ProgramData%\FamilyPhotoSync
New-Item -ItemType Directory -Force $dst | Out-Null
Copy-Item "$src\*" $dst -Recurse -Force     # FamilyPhotoSync.db*, keys\
```

Then point the service at `$dst` (`Server__DatabaseDirectory`, `Server__DataProtectionKeyDirectory`).

### The account problem (and the fix)

DPAPI `CurrentUser` scope (the default) binds the key ring to the **Windows account** that created it.
`dotnet run` runs as you; the service usually runs as `LocalSystem` — so the copied keys would be
unreadable: the log shows
`The stored NAS password could not be decrypted. Re-enter it in the Web Admin UI.` and every phone
starts getting `401`.

Two options:

| Option | How |
| --- | --- |
| Keep one account | Run the service under the same account you used for the trial (`sc.exe config FamilyPhotoSync obj= "DOMAIN\you" password= "…"`) |
| Machine scope (recommended for a service) | Set `Server:DataProtectionKeyScope` to `LocalMachine` **before the first setup run**, so the key ring is machine-bound and any account with file access can use it |

Changing the scope on an existing key ring does not re-encrypt it: delete the key ring files once,
restart, and re-enter the NAS/SMTP passwords (device tokens are then invalid → **Rotate token** + re-scan
on each phone).

Quick check after switching: **Settings** should show `••••••••` in the password field (not
`not set`) and **Activity** must not contain *could not be decrypted*.

### Phones

A phone only stores its server URL and device token, so it keeps working as long as production has the
**same device record** (moved catalog) — otherwise re-enrol it. The full decision table, including the
fresh-catalog case where the phone re-verifies and the archive heals itself, is in
[android-client.md](./android-client.md#moving-a-phone-from-a-local-trial-to-production).

## Monitoring

| Signal | Where |
| --- | --- |
| `GET /healthz` | `200` = NAS writable, `503` = degraded (body has the error) — wire to your uptime monitor |
| Dashboard | NAS status, totals, mapping status, recent activity |
| Activity page | Filter by `Error` before/after a change |
| Event Log / journald | Worker crashes, migration failures, `Web Admin UI protected by AdminAuth user …`, default-password warning |
| Daily digest | Per-source counts, mapping errors, last 10 errors |
| Gallery `/Gallery` | Quickest way to confirm the share is readable, not only writable |

Suggested alert: `/healthz` not `200` for 10 minutes.

## Housekeeping

| Item | Behaviour | Action |
| --- | --- | --- |
| Staging `.tmp` files | Deleted when older than 6 h by `StagingIngestWorker` | none |
| `StagingLedger` | Pruned at 180 days on each full pass | none |
| Gallery thumbnail cache | `{DataDirectory}/thumbnails`, one JPEG per archived file per size change plus a `.none` marker for files that cannot be previewed | safe to delete at any time (regenerated on demand) |
| Gallery index | `{DataDirectory}/gallery-index.txt`, the last month/folder scan (counts only) so the first page view after a restart is instant | safe to delete at any time (a full scan follows) |
| `IngestLog` | **Grows forever** (one row per stored file, duplicate, warning, error) | trim periodically, see below |
| Digest history | Not stored | none |

```sql
-- keep 90 days of activity
DELETE FROM IngestLog WHERE TimestampUtc < datetime('now', '-90 days');
VACUUM;
```

Run it with the service stopped (or accept a brief lock). Typical growth is a few rows per ingested
file.

## Backup and restore

| What | Where | Why |
| --- | --- | --- |
| `FamilyPhotoSync.db`, `-wal`, `-shm` | `Server:DatabaseDirectory` | Catalog: dedup history, devices/tokens, mappings, ledger, activity |
| Key ring files | `Server:DataProtectionKeyDirectory` | Without it the encrypted NAS/SMTP passwords **and device tokens** are lost |
| NAS archive | the share | Actual media — back this up with your NAS tooling |

```powershell
# stop, copy, start
sc.exe stop FamilyPhotoSync
Copy-Item "$env:ProgramData\FamilyPhotoSync\data\*" "D:\Backup\fps\data\" -Recurse -Force
Copy-Item "$env:ProgramData\FamilyPhotoSync\keys\*" "D:\Backup\fps\keys\" -Recurse -Force
sc.exe start FamilyPhotoSync
```

Restore: stop the service, copy the files back into the configured directories, start. No import step.

If the key ring is lost but the database survives: the secrets cannot be decrypted →
re-enter the NAS and SMTP passwords in the UI; **every device token becomes invalid**, so
**Rotate token** + re-scan the QR on each phone. Archived files are unaffected.

## Recovery scenarios

| Scenario | Action |
| --- | --- |
| NAS password changed | Settings → new password → **Test connection** |
| NAS rebooted / share dropped | Nothing: the health worker reconnects (`ReconnectOnFailure = true`). Verify with **Check NAS** |
| `ERROR_SESSION_CREDENTIAL_CONFLICT (1219)` persists | On the PC: `net use \\192.168.1.50\FamilyPhotos /delete`, then **Test connection**. Restarting the service also drops the session |
| Service account changed | Re-enter NAS and SMTP passwords in the UI (key ring is account-bound unless `DataProtectionKeyScope` is `LocalMachine`); re-scan phones |
| Database corrupted/unreadable | Stop, move the `.db*` files aside, start (fresh catalog). Existing NAS files remain; re-running the phone apps (or the staging mappings) re-verifies them and rebuilds the rows without copying files (see below) |
| Catalog lost but NAS intact | Same as above — the next phone pass or staging run records the files it finds at the destination ("Recovered existing file …"); delete a device/mapping only if you also want to re-enrol it |
| Phone lost or stolen | Devices → **Delete** (or **Rotate token** if the phone is recovered) |
| Wrong mapping deleted | Mappings → **New mapping** with the same source/label; the ledger rows are gone, so files still present in the source are re-checked once |
| Digest not arriving | Settings → **Send test e-mail**; check host/port/TLS and `Digest:Enabled` |

## Tuning

| Goal | Change |
| --- | --- |
| Faster pickup of new staging files | `StagingIngest:PollingIntervalSeconds` ↓ (min 5) |
| Avoid ingesting half-synced iCloud files | `FileSettleDelaySeconds` ↑ (e.g. 30) |
| Limit load during business hours | `MaxFilesPerPass` (e.g. 50) |
| Very large videos rejected | `AndroidClientPolicy:MaxUploadBytes` ↑, then restart (Kestrel limit) |
| More/less frequent NAS probing | Settings → health check interval |
| Phones keep more/less data | App → Settings → **On this phone** (keep window, keep prefix, ignore-older cutoff); server-side `AndroidClientPolicy:RetentionDays` or the per-device override |

Ingest itself is serialized by one in-process lock, so throughput is bounded by disk/network speed, not
by CPU — tuning intervals only changes latency.

## Decommission

```powershell
sc.exe stop FamilyPhotoSync
sc.exe delete FamilyPhotoSync
# then archive/delete C:\Services\FamilyPhotoSync and %ProgramData%\FamilyPhotoSync
```

The NAS archive stays as a normal folder tree; no lock-in, no proprietary format.
