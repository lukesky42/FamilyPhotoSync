# Operations runbook

Deploying, running, monitoring, backing up and recovering the service.

## Platform support

| Platform | Host | SMB credentials | Android uploads | Notes |
| --- | --- | --- | --- | --- |
| Windows 10/11, Server | Windows Service via `UseWindowsService` | ✅ `WNetAddConnection2` binds credentials to the service logon session | ✅ | Fully supported |
| Linux (systemd) | Works (`dotnet FamilyPhotoSync.Server.dll`) | ⚠️ Only if the share is already mounted and reachable as a local path | ⚠️ The effective share root is built as `\\Host\ShareName`, so the Android pipeline is Windows-first | Desktop staging works with `AssetStorage:AllowNonUncTargets=true` and mount-point target roots |

If you deploy on Linux, mount the share with `cifs` and set the mapping target to the mount path:

```fstab
//192.168.1.50/FamilyPhotos  /mnt/familyphotos  cifs  credentials=/etc/familyphotos.cred,uid=familyphotosync,gid=familyphotosync,iocharset=utf8  0 0
```

`MountedShareSmbSessionManager` then verifies writability only. Extending the Linux path to the Android
pipeline is described in [development.md](./development.md#known-gaps).

## Windows service

```powershell
dotnet publish src\FamilyPhotoSync.Server -c Release -o C:\Services\FamilyPhotoSync

sc.exe create FamilyPhotoSync binPath= "C:\Services\FamilyPhotoSync\FamilyPhotoSync.Server.exe" start= auto
sc.exe description FamilyPhotoSync "Family photo/video backup (Android + desktop staging)"
sc.exe start FamilyPhotoSync
sc.exe query FamilyPhotoSync
```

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

- Kestrel listens on `http://0.0.0.0:5080` (config `Kestrel:Endpoints:Http:Url`).
- Open the port for the private LAN only:

  ```powershell
  New-NetFirewallRule -DisplayName "FamilyPhotoSync (LAN)" -Direction Inbound `
    -Protocol TCP -LocalPort 5080 -Action Allow -Profile Private
  ```

- The UI has **no authentication** — keep it on the trusted LAN or bind to `127.0.0.1` and use a
  reverse proxy with auth ([security.md](./security.md#web-admin-ui)).

## Upgrade

1. Stop the service: `sc.exe stop FamilyPhotoSync`.
2. Keep the previous publish folder (rollback = point `binPath` back at it).
3. `dotnet publish src\FamilyPhotoSync.Server -c Release -o C:\Services\FamilyPhotoSync`.
4. Start: `sc.exe start FamilyPhotoSync`. **Migrations run automatically at startup**; check the Event
   Log for `DatabaseBootstrapper` / migration errors and open `/healthz`.

The catalog and key ring are outside the publish folder, so publishing never touches them.

Rolling back a migration is not supported by the app: to downgrade, restore the database file from
backup (see below).

## Monitoring

| Signal | Where |
| --- | --- |
| `GET /healthz` | `200` = NAS writable, `503` = degraded (body has the error) — wire to your uptime monitor |
| Dashboard | NAS status, totals, mapping status, recent activity |
| Activity page | Filter by `Error` before/after a change |
| Event Log / journald | Worker crashes, migration failures |
| Daily digest | Per-source counts, mapping errors, last 10 errors |

Suggested alert: `/healthz` not `200` for 10 minutes.

## Housekeeping

| Item | Behaviour | Action |
| --- | --- | --- |
| Staging `.tmp` files | Deleted when older than 6 h by `StagingIngestWorker` | none |
| `StagingLedger` | Pruned at 180 days on each full pass | none |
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
| Service account changed | Re-enter NAS and SMTP passwords in the UI (key ring is account-bound); re-scan phones |
| Database corrupted/unreadable | Stop, move the `.db*` files aside, start (fresh catalog). Existing NAS files remain; re-ingestion dedups by content. Devices/mappings must be recreated |
| Catalog lost but NAS intact | Same as above — files are not re-downloaded, but dedup history is gone: a re-upload becomes `Duplicate` only if the identical name+content is still at the destination |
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
| Phones keep more/less data | `AndroidClientPolicy:RetentionDays` or per-device override |

Ingest itself is serialized by one in-process lock, so throughput is bounded by disk/network speed, not
by CPU — tuning intervals only changes latency.

## Decommission

```powershell
sc.exe stop FamilyPhotoSync
sc.exe delete FamilyPhotoSync
# then archive/delete C:\Services\FamilyPhotoSync and %ProgramData%\FamilyPhotoSync
```

The NAS archive stays as a normal folder tree; no lock-in, no proprietary format.
