# Usage guide

End-to-end walkthrough: from an empty machine to three phones backing themselves up every night.
For the reference of every setting see [configuration.md](./configuration.md); for diagnostics see
[troubleshooting.md](./troubleshooting.md).

---

## 1. What you need

| Item | Requirement |
| --- | --- |
| Host PC | Windows 10/11 or a Linux box with .NET 10 runtime; must stay on while backups run |
| NAS | SMB share reachable by UNC path, e.g. `\\192.168.1.50\FamilyPhotos` |
| NAS account | A dedicated account with read/write on that share (`photosync_svc`) |
| Phones | Android 8.0 (API 26) or newer, on the same Wi-Fi as the PC |
| Disk | SQLite catalog + Data Protection keys on the PC's **local** SSD/NVMe (never on the share) |
| Optional | SMTP account for the daily digest e-mail |

Mapped drive letters (`Z:\`) are rejected by design — the service always uses the UNC path so it
works for a Windows Service account that has no drive mappings.

---

## 2. Get the server running

### 2.1 Trial run (no service, console window)

```powershell
dotnet run --project src\FamilyPhotoSync.Server
```

Open <http://localhost:5080>. In Development the catalog and keys live under
`src\FamilyPhotoSync.Server\data\` and local (non-UNC) target folders are allowed for experiments
(`AssetStorage:AllowNonUncTargets = true`).

### 2.2 Production (Windows service)

```powershell
dotnet publish src\FamilyPhotoSync.Server -c Release -o C:\Services\FamilyPhotoSync
sc.exe create FamilyPhotoSync binPath= "C:\Services\FamilyPhotoSync\FamilyPhotoSync.Server.exe" start= auto
sc.exe description FamilyPhotoSync "Family photo/video backup (Android + desktop staging)"
sc.exe start FamilyPhotoSync
```

The service listens on `http://0.0.0.0:5080` (see [operations.md](./operations.md) for Linux,
firewall rules, and service accounts).

> **Service account matters.** The SMB credentials are bound to the account the service runs as,
> and the Data Protection key ring is DPAPI-protected for that account. If you change the account,
> re-enter the NAS and SMTP passwords in the UI.

---

## 3. First-run setup

Open <http://192.168.1.50:5080> from any device on the LAN (or `localhost` on the PC).

### 3.1 NAS credentials — **Settings → NAS SMB credentials**

| Field | Example | Notes |
| --- | --- | --- |
| Host | `192.168.1.50` | IP or hostname; no `\\`, no port, no drive letter |
| Share name | `FamilyPhotos` | Without slashes |
| Domain / workgroup | `WORKGROUP` | Optional |
| Username | `photosync_svc` | Dedicated account |
| New password | •••••••• | Stored encrypted; leave blank to keep the current one |
| Health check interval (minutes) | `15` | How often the NAS is re-probed |
| Reconnect automatically on failure | ✔ | Tear down stale sessions and re-authenticate |

Press **Test connection**. Expected result:
`Connected to \\192.168.1.50\FamilyPhotos and the share is writable.`

The test writes and immediately deletes a `.fps-write-probe-*.tmp` file in the share root — if it
fails, the share or the account is not writable.

> If `appsettings.json` still contains `NasSmbPolicy:Password`, it is encrypted into the database on
> first boot. Remove the plain value from the file afterwards.

### 3.2 Desktop folders — **Mappings**

Mappings seed from `appsettings.json → StagingIngest:Mappings` on first boot and are then managed in
the UI. Create one per source folder:

| Field | Example |
| --- | --- |
| Mapping name | `iPhone13Pro-iCloud` |
| Target folder label | `iPhone13Pro` (becomes the `{Label}` folder) |
| Source folder (desktop PC) | `C:\PhotoSyncStaging\iPhone13Pro` |
| Target NAS root (UNC) | `\\192.168.1.50\FamilyPhotos` |
| After ingest | `KeepSource` or `DeleteSource` |
| Include subdirectories | ✔ for iCloud/Dropbox trees |
| Enabled | ✔ |

Use **Run now** on a mapping to ingest immediately instead of waiting for the next poll.
Post-ingest deletion only happens after the file is committed and recorded.

### 3.3 Phones — **Devices**

Before enrolling, make sure the QR contains a URL the phone can reach. The Devices page checks this
for you: if the address you are browsing with is `localhost`/`127.0.0.1`, it shows
**"Phones cannot reach …"** with a form pre-filled with a detected LAN address (e.g.
`http://192.168.1.50:5080`). Press **Use this address** once. The same value can be set in
**Settings → Server address for Android phones** (`Server:PublicBaseUrl` in `appsettings.json` is the
fallback).

1. Type a device name (`LucaPhone`, `RealmeAnna`, `RealmeBen`) and press **Enrol device**.
2. The onboarding QR is shown immediately (re-open with **Show QR**).
3. The e-mail/retention defaults come from `AndroidClientPolicy`; per-device overrides are optional.

### 3.4 E-mail digest (optional) — **Settings → E-mail digest**

Fill in host/port, STARTTLS or implicit TLS, credentials, from-address and recipients; press
**Save SMTP settings**, then **Send test e-mail** (the test uses the saved settings). The digest itself
is scheduled by `Digest:Enabled` and `Digest:SendHourLocal` in `appsettings.json` (see
[configuration.md](./configuration.md#digest)). Leave the host and recipients empty to keep mail
delivery disabled.

---

## 4. Install the Android app

Build or obtain `app-debug.apk` ([android-client.md](./android-client.md#building)), then per phone:

```powershell
adb install -r app-debug.apk
```

Or copy the APK to the phone and open it (allow "install unknown apps" for the file manager).

### 4.1 Pair the phone

1. App → **Onboarding** tab → **Open QR scanner** → allow camera.
2. Scan the QR from the server's **Devices** page.
   Expected snackbar: `Enrolled as LucaPhone.`
3. **Dashboard** tab → **Grant access** → allow photos and videos (and notifications).
4. Press **Back up now** for the first run.

Repeat on all three phones. Each phone has its own token; disabling or rotating one does not affect
the others.

---

## 5. Daily operation

Once enrolled, nothing needs to be done by hand:

| Time | What happens |
| --- | --- |
| Every `PollingIntervalSeconds` (default 30 s) | `StagingIngestWorker` scans the desktop folders, waits out `FileSettleDelaySeconds`, ingests new files |
| Every N minutes (default 15) | NAS health probe; stale SMB sessions are re-established |
| Once per day at the phone's `preferredSyncHour` | WorkManager starts the backup on Wi-Fi; uploads stream to the NAS |
| Daily at `Digest:SendHourLocal` | Digest e-mail with counts, per-source totals, mapping errors and recent errors |

### 5.1 Web Admin UI tour

| Page | What it shows / does |
| --- | --- |
| **Dashboard** (`/`) | NAS status, catalog totals, last-24h counts, mapping status, recent activity, latest files. Buttons: **Check NAS**, **Run staging pass now** |
| **Assets** (`/Assets`) | Paged catalog with source and text filters (file name or path fragment) |
| **Mappings** (`/Mappings`) | Create/edit/delete/toggle mappings, **Run now**, per-mapping last run and error |
| **Devices** (`/Devices`) | Enrol/disable/delete devices, **Show QR**, **Rotate token**, per-device retention |
| **Activity** (`/Activity`) | Log with level/category/text filters (Staging, Android, Nas, Digest, System) |
| **Settings** (`/Settings`) | NAS and SMTP credentials (masked), **Test connection**, **Send test e-mail**, read-only view of staging/client policy |
| **Health** (`/healthz`) | JSON probe: `200` when the NAS share is writable, `503` otherwise — use it for uptime monitoring |

### 5.2 Manual actions

| Goal | Where |
| --- | --- |
| Ingest staging folders immediately | Dashboard → **Run staging pass now**, or Mappings → **Run now** |
| Re-test the NAS after fixing a password | Settings → **Test connection**; Dashboard → **Check NAS** |
| Send a test digest | Settings → **Send test e-mail** |
| Back up a phone right now | Phone app → Dashboard → **Back up now** (uses any network) or **Queue** (background, Wi-Fi) |
| Free space on a phone | Phone app → Dashboard → **Remove local copies** |

### 5.3 Freeing space on a phone

Verified files stay on the phone until they are older than the retention window
(`AndroidClientPolicy:RetentionDays`, default 14, or the device override). Then:

1. The worker posts a notification *"N verified item(s) older than the retention window can be removed"*.
2. Open the app → Dashboard → **Remove local copies**.
3. Android shows **one** confirmation dialog for the whole batch; accept it.

Only files recorded as verified in the phone's ledger are ever offered, so a file that failed to
upload is never deleted. Android does not allow silent deletion of media owned by other apps; the
single confirmation dialog is the platform limit, not a missing feature.

---

## 6. Verify a backup end-to-end

1. Take a photo on a phone, run **Back up now**.
2. Server → **Assets**: the file appears with source = device name, kind = `Photo`, capture date.
3. On the PC open `\\192.168.1.50\FamilyPhotos\<year>\<month>\<day>\<Label>\` — the original file is
   there with the original name.
4. If EXIF has `DateTimeOriginal`, the folders match the day the photo was taken, not the day it was
   uploaded.
5. Server → **Activity** shows `Stored '<file>' for '<Label>'.` with the relative path.

A duplicate upload shows `Everything is already backed up.` on the phone and adds no row.

---

## 7. Moving, resetting, uninstalling

| Task | Steps |
| --- | --- |
| Change the NAS | Settings → new host/share/password → **Test connection**. Existing files stay where they are; new files follow the new root |
| Move a local trial run to the service | UI settings live in the database, not in `appsettings.json` — point both runs at the same folders (or copy `data\*` including `keys\`) and see [operations.md](./operations.md#keeping-settings-when-moving-from-a-local-run-to-the-service) |
| Move an already-enrolled phone to production | Re-scan the **production** QR (or keep the URL/port), see [android-client.md](./android-client.md#moving-a-phone-from-a-local-trial-to-production) |
| Re-create a lost phone | Devices → **Rotate token** → re-scan the QR on the phone |
| Reset the server catalog | Stop the service, delete `FamilyPhotoSync.db*` from `Server:DatabaseDirectory`, start again (files on the NAS are untouched, mappings re-seed from `appsettings.json`) |
| Un-enrol one phone | Devices → **Delete** (archived files stay) |
| Remove the service | `sc.exe stop FamilyPhotoSync` then `sc.exe delete FamilyPhotoSync` |

Full backup/restore and migration procedure: [operations.md](./operations.md#backup-and-restore).

---

## 8. First-run pitfalls

| Symptom | Likely cause |
| --- | --- |
| **Test connection** fails with *share name was not found* | Wrong share name, or the NAS blocks the PC |
| `ERROR_SESSION_CREDENTIAL_CONFLICT (1219)` | Another session to the same NAS uses different credentials — the manager tears it down and retries; if it persists, disconnect the stale session on the PC |
| Phone says *The device token was rejected* | Token rotated or device disabled — re-scan the QR |
| Phone uploads get `503` | Server cannot write to the NAS; check **Check NAS** and the Activity log |
| Files land in today's folder instead of the capture day | The file has no EXIF date and no client timestamp was sent |
| Staging folder keeps re-processing files | The source file keeps changing (still syncing); raise `FileSettleDelaySeconds` |
| Mapping reports *Source folder … is not available* | Path typo, unmounted drive, or a Windows service account without access |

More: [troubleshooting.md](./troubleshooting.md).
