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

### 3.0 Sign in to the admin UI

Everything except the public gallery and `/healthz` sits behind a single application password:

| Field | Source | Default |
| --- | --- | --- |
| User name | `AdminAuth:Username` | `admin` |
| Password | `AdminAuth:Password` | `CHANGE_ME_ADMIN` |

The password is stored in **clear text in `appsettings.json`** by design (easy to recover on a home
server). While the default value is in use, every admin page shows a red banner and the server logs a
startup warning — change it before the PC is reachable from the guest network.

- The login cookie lasts 8 hours; **Sign out** is in the top bar.
- The gallery stays public on purpose (see [§5.4](#54-public-gallery)).
- Forgot it? Edit `appsettings.json`, restart the service, log in again.

### 3.1 NAS credentials — **Settings → NAS SMB credentials**

| Field | Example | Notes |
| --- | --- | --- |
| Host | `192.168.1.50` | IP or hostname; no `\\`, no port, no drive letter |
| Share name | `FamilyPhotos` | Without slashes |
| Domain / workgroup | `WORKGROUP` | Optional |
| Username | `photosync_svc` | Dedicated account |
| New password | •••••••• | Stored encrypted; leave blank to keep the current one |
| Health check interval (minutes) | `15` | How often the NAS is re-probed |
| Local mount path (optional) | `Z:` / `/mnt/nas` | Usually empty on Windows. On Linux set the absolute path where the share is already mounted; it replaces `\\Host\Share` |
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
| Target folder label | `iPhone13Pro` (source identity and default archive folder) |
| Custom archive folder | `Family/Luca` (optional nested folder under the date folder; blank uses the label) |
| Source folder (desktop PC) | `C:\PhotoSyncStaging\iPhone13Pro` |
| Target NAS root (UNC) | `\\192.168.1.50\FamilyPhotos` |
| After ingest | `KeepSource` or `DeleteSource` |
| Keep source files for at least (days) | `0` (delete immediately after successful ingest when `DeleteSource` is selected) |
| Include subdirectories | ✔ for iCloud/Dropbox trees |
| Enabled | ✔ |

Use **Run now** on a mapping to ingest immediately instead of waiting for the next poll.
Post-ingest deletion only happens after the file is committed and recorded. A nonzero keep-days
window delays that deletion until the source file is old enough; the next polling pass deletes any
previously archived source files that have since passed the window. Choose **Store directly in the
date folder** to omit the custom archive subfolder.

**Delete only** (next to **Run now**) is the desktop equivalent of the phone's *Delete verified
copies*: it uploads nothing and only removes source files that are past the keep window **and** are
already archived — matched through the mapping's ingest ledger, or by comparing the file's SHA-256
with the catalog when the ledger no longer knows it. Files without an archived copy stay put. It is
available when **After ingest** is `DeleteSource`; `KeepSource` mappings answer with a hint instead of
deleting anything.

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

Each device also has its own **Devices → Edit** page, which is where you decide *where* its files go and
*when* it backs up:

| Field | Default | Effect |
| --- | --- | --- |
| Device name | — | Identity shown in the Activity log; also the default target folder |
| NAS target path (full) | server share | Optional full root for this phone, e.g. `\\192.168.1.50\FamilyPhotos\Luca` (must be reachable with the configured NAS account). Blank follows **Settings → NAS SMB credentials** |
| Target folder | device name | Folder under `{root}\{yyyy}\{MM}`. `LucaPhone` → `…\2026\11\LucaPhone\`; `Family/Luca` nests; tick **Store directly in the month folder** for `…\2026\11\photo.jpg`. Several devices may share one folder |
| Retention override (days) | server default | Server side of the cleanup reminder; `0` disables it. The phone's own keep window (Settings → **On this phone**, default 60 days) is a floor on top |
| Automatic backup | off | Server side of the switch. The phone also has its own switch (off by default) — a run needs **both** |
| Frequency | `Daily` | `Daily` or `Weekly` |
| Day of week | Sunday | Used only for `Weekly` (`0` = Sunday … `6` = Saturday) |
| Hour / Minute | `2` / `0` | Local time **on the phone** |
| Enabled | on | Disabling blocks uploads and heartbeat for that device |

Changing the schedule is picked up by the phone on its next policy fetch (next run or heartbeat), with no
re-enrolment. The NAS target path and target folder are editable here **and** from the phone
(**App → Settings → NAS target path**); the server stores the value and pushes it back on the next
policy fetch, so both stay in sync.

### 3.4 E-mail: sync reports (default) and daily digest — **Settings → E-mail digest**

Fill in host/port, STARTTLS or implicit TLS, credentials, from-address and recipients; press
**Save SMTP settings**, then **Send test e-mail** (the test uses the saved settings).

- **Sync report (on by default).** After **every** phone backup pass — manual **Back up now** included —
  and after every staging pass that stored files (manual **Run staging pass now** / **Run now** always),
  the server sends one mail: `[FamilyPhotoSync] LucaPhone sync report — 3 new` with scanned, new,
  already-archived and failed counts. A failure there never fails the backup, and a staging pass with
  nothing new stays quiet (the folder poll runs every 30 s). Controlled by `Digest:NotifyOnSync`.
- **Daily digest (off by default).** Scheduled by `Digest:Enabled` and `Digest:SendHourLocal`.

Both use the SMTP settings above; see [configuration.md](./configuration.md#digest). Leave the host and
recipients empty to keep mail delivery disabled. The phone must run the current app version because it
posts `/api/sync/report` after each pass.

---

## 4. Install the Android app

Build or obtain `FamilyPhotoSync.apk` ([android-client.md](./android-client.md#building)), then per phone:

```powershell
adb install -r FamilyPhotoSync.apk
```

Or copy the APK to the phone and open it (allow "install unknown apps" for the file manager).

### 4.1 Pair the phone

1. App → **Onboarding** tab → **Open QR scanner** → allow camera.
2. Scan the QR from the server's **Devices** page.
   Expected snackbar: `Enrolled as LucaPhone.`
3. **Dashboard** tab → **Grant access** → allow photos and videos (and notifications).
4. Press **Back up now** for the first run.
5. Decide about automation **on the phone**: **Settings → Automatic backup**. It is **off by default**;
   turn it on only after the server-side schedule for this device is enabled (see
   [§3.3](#33-phones--devices)). With the switch off the phone only backs up when you press
   **Back up now** or **Queue**.
6. Review **Settings → On this phone**: **what to back up** (camera roll only by default — add
   screenshots or *Everything* to include WhatsApp/other downloads), keep the newest 60 days
   (default), never delete files whose name starts with `keep`, and optionally ignore media older
   than N days (off by default). These rules live only on the phone.

Repeat on all three phones. Each phone has its own token; disabling or rotating one does not affect
the others.

---

## 5. Daily operation

Once enrolled and switched on, nothing needs to be done by hand:

| Time | What happens |
| --- | --- |
| Every `PollingIntervalSeconds` (default 30 s) | `StagingIngestWorker` scans the desktop folders, waits out `FileSettleDelaySeconds`, ingests new files |
| Every N minutes (default 15) | NAS health probe; stale SMB sessions are re-established |
| Per device: `Daily` at `HH:mm`, or `Weekly` on `DayOfWeek` at `HH:mm` | WorkManager starts the backup on Wi-Fi (only when the phone switch is also on); uploads stream to the NAS |
| After every phone pass and every staging pass that stored files | Sync report e-mail (`Digest:NotifyOnSync`, on by default) with scanned/new/already-archived/failed counts |
| Daily at `Digest:SendHourLocal` | Digest e-mail with counts, per-source totals, mapping errors and recent errors (`Digest:Enabled`, off by default) |

Manual triggers are always available and ignore both switches and the schedule.

### 5.1 Web Admin UI tour

| Page | What it shows / does |
| --- | --- |
| **Dashboard** (`/`) | NAS status, catalog totals, last-24h counts, mapping status, recent activity, latest files. Buttons: **Check NAS**, **Run staging pass now** |
| **Assets** (`/Assets`) | Paged catalog with source and text filters (file name or path fragment) |
| **Mappings** (`/Mappings`) | Create/edit/delete/toggle mappings, **Run now**, per-mapping last run and error |
| **Devices** (`/Devices`) | Enrol/disable/delete devices, **Show QR**, **Rotate token**; the per-device schedule is edited in **Devices → Edit** (see [§3.3](#33-phones--devices)) |
| **Activity** (`/Activity`) | Log with level/category/text filters (Staging, Android, Nas, Digest, System) |
| **Settings** (`/Settings`) | NAS and SMTP credentials (masked), **Test connection**, **Send test e-mail**, server address for phones, read-only view of staging/client policy |
| **Gallery** (`/Gallery`) | Public, no login: months → files → preview/download (see [§5.4](#54-public-gallery)) |
| **Login** (`/Login`) | Application password (`AdminAuth` in `appsettings.json`) |
| **Health** (`/healthz`) | JSON probe: `200` when the NAS share is writable, `503` otherwise — use it for uptime monitoring |

### 5.2 Manual actions

| Goal | Where |
| --- | --- |
| Ingest staging folders immediately | Dashboard → **Run staging pass now**, or Mappings → **Run now** |
| Re-test the NAS after fixing a password | Settings → **Test connection**; Dashboard → **Check NAS** |
| Send a test digest | Settings → **Send test e-mail** |
| Back up a phone right now | Phone app → Dashboard → **Back up now** (any network, immediate) or **Queue** (background work, Wi-Fi) |
| Free space on a phone | Phone app → Dashboard → **Delete verified copies** (verified copies outside the keep window) |
| See which files failed on a phone | Phone app → **Log** tab (or *See which files failed* on the Dashboard) |
| Turn scheduled backups on/off | Phone app → Settings → **Automatic backup** switch (and the server switch in Devices → Edit) |

### 5.3 Freeing space on a phone

Two paths, both safe: only files recorded as verified in the phone's ledger are ever deleted, so a file
that failed to upload is never touched. Both paths are also limited by the phone-only rules in
**Phone app → Settings → On this phone**:

| Field | Default | Effect |
| --- | --- | --- |
| What to back up | `Camera roll only` | `Camera roll only` = everything under `DCIM` except Screenshots folders; `Camera roll + screenshots` adds `DCIM/Screenshots` and `Pictures/Screenshots`; `Everything` also takes WhatsApp and other downloads. Out-of-scope files are never scanned, uploaded or deleted |
| Keep the newest photos for (days) | `60` | Verified copies younger than this are never deleted, even when the server retention is shorter. `0` removes the floor |
| Keep prefix | `keep` | Files whose name starts with it are never deleted. Empty disables it |
| Ignore media older than (days) | `-1` (off) | Older media is not scanned, hashed or uploaded at all |

- **Automatic reminder.** Files older than both the server retention
  (`AndroidClientPolicy:RetentionDays`, default 14, or the per-device override) **and** the phone keep
  window trigger a notification *"N verified item(s) are outside the keep window and can be removed"*.
  A server retention of `0` keeps the reminder off.
- **Manual.** Open the app → Dashboard → **Delete verified copies**. The card shows how many verified
  items are older than the phone keep window; the button deletes those. The server retention is only
  the reminder trigger, so a long server retention does not block a manual cleanup. Photos and videos
  from the last `keepDays` days — and anything matching the keep prefix — stay on the phone.

In both cases Android shows **one** confirmation dialog for the whole batch. Android does not allow
silent deletion of media owned by other apps; the single dialog is the platform limit, not a missing
feature.

### 5.4 Public gallery

Open <http://192.168.1.50:5080/Gallery> — **no login required**, so any browser in the house (phone,
tablet, smart TV) can browse the archive:

| Page | Content |
| --- | --- |
| `/Gallery` | Years/months with file counts and sizes, newest first; filter buttons for **All folders**, **Root** (files straight under the date folder) and every target subfolder such as `LucaPhone` or `TestPhone` |
| `/Gallery/Month?year=2026&month=11` | Tiles of the month with the same folder filter; video and unsupported formats show a label instead of a thumbnail |
| `/Gallery/View?path=…` | Full-size preview (images) or inline player (videos) plus **Download original** |

The filter matches the target folder a device (or staging mapping) writes to, so `2026/11/LucaPhone`
and `2026/11/28/LucaPhone` both appear under **LucaPhone**, whatever the `DateFolderLayout`. Root
files have no target folder (a device with an empty target folder or a direct staging write).

Thumbnails are JPEGs (480 px longest side) generated by SkiaSharp and cached in
`{DataDirectory}/thumbnails`. HEIC/RAW files cannot be previewed in most browsers — the page offers the
download instead. Paths are validated against the share root, so the gallery can only ever serve files
inside the archive.

On a huge archive the page never walks the whole share per request: a scan is reused for
`Gallery:CacheSeconds` (5 minutes by default) and refreshed in the background, and the browser keeps
thumbnails through `ETag`/`Cache-Control`. Folders you never browse (old devices, years you archived
elsewhere) can be left out entirely with `Gallery:ExcludedFolders` — they disappear from the month
list, the counts and the filter buttons, and are not even enumerated. See
[configuration.md `Gallery`](./configuration.md#gallery).

> Anyone who can reach the PC can see the photos. Keep the port on the LAN, or put the gallery behind a
> reverse proxy with its own auth if the PC is exposed.

### 5.5 Upload log on the phone

When a backup says *N failed*, the phone can tell you **which** files:

1. Open the app → **Log** tab (the Dashboard's *Last run* card links to it).
2. Each failed file is one line: name, size, HTTP status, when, and the reason
   (e.g. `HTTP 503 Service Unavailable: nasUnavailable`, `HTTP 422 … hash mismatch`,
   `Android blocked the connection (network security policy)`).
3. A pass that stopped before touching any file appears as *Backup pass stopped*.
4. **Copy** puts the list on the clipboard for a bug report; **Clear** empties it.

The same file failing again with the same reason is collapsed into one line with `×N`, and only the
newest 200 lines are kept. Failed files are never marked as backed up, so the next pass retries them —
the log is diagnostic only.

---

## 6. Verify a backup end-to-end

1. Take a photo on a phone, run **Back up now**.
2. Server → **Assets**: the file appears with source = device name, kind = `Photo`, capture date.
3. On the PC open `\\192.168.1.50\FamilyPhotos\<year>\<month>\<target folder>\` — the original file is
   there with the original name. The target folder is the device name by default; a device with an
   empty target folder writes straight into `\FamilyPhotos\<year>\<month>\`.
4. If EXIF has `DateTimeOriginal`, the folders match the month the photo was taken, not the month it
   was uploaded.
5. Server → **Activity** shows `Stored '<file>' for '<Label>'.` with the relative path.
6. Open **Gallery** in any browser to see the same file with a preview.

A duplicate upload shows `Everything is already backed up.` on the phone and adds no row.

---

## 7. Moving, resetting, uninstalling

| Task | Steps |
| --- | --- |
| Change the NAS | Settings → new host/share/password → **Test connection**. Existing files stay where they are; new files follow the new root |
| Change the archive layout | `AssetStorage:DateFolderLayout` (`Month` ↔ `Day`). Nothing is moved; only new files follow the new layout |
| Move a device's files to another folder or NAS path | Devices → Edit → **Target folder** / **NAS target path** (or App → Settings → **NAS target path**). Nothing is moved; only new files follow the new value |
| Move a local trial run to the service | UI settings live in the database, not in `appsettings.json` — point both runs at the same folders (or copy `data\*` including `keys\`) and see [operations.md](./operations.md#keeping-settings-when-moving-from-a-local-run-to-the-service) |
| Move an already-enrolled phone to production | Re-scan the **production** QR (or keep the URL/port), see [android-client.md](./android-client.md#moving-a-phone-from-a-local-trial-to-production) |
| Re-create a lost phone | Devices → **Rotate token** → re-scan the QR on the phone |
| Turn automatic backups off for one phone | Phone → Settings → **Automatic backup** off (server schedule can stay enabled) |
| Turn automatic backups off for all phones | Devices → Edit → untick **Automatic backup** per device |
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
| Files land in `\2026\11\28\` instead of `\2026\11\` | `AssetStorage:DateFolderLayout` is still `Day`; set it to `Month` |
| Files land in the month root instead of a device folder | That device's target folder is empty by design (Devices → Edit) |
| Every admin page asks for a password again | The login cookie expired (8 h) or `AdminAuth` changed |
| Gallery shows no thumbnails | HEIC/RAW cannot be decoded; the NAS is unreachable; or `{DataDirectory}` is not writable for the thumbnail cache |
| Staging folder keeps re-processing files | The source file keeps changing (still syncing); raise `FileSettleDelaySeconds` |
| Mapping reports *Source folder … is not available* | Path typo, unmounted drive, or a Windows service account without access |

More: [troubleshooting.md](./troubleshooting.md).
