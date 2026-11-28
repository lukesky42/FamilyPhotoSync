# Troubleshooting

Fast lookup first, deeper sections below. Log messages are quoted exactly as the app emits them.

## Symptom lookup

| Symptom | Section |
| --- | --- |
| UI unreachable from the phone | [Connectivity](#connectivity) |
| `Test connection` fails | [NAS and SMB](#nas-and-smb) |
| `503 nasUnavailable` on uploads | [NAS and SMB](#nas-and-smb) |
| Mapping shows *Source folder … is not available* | [Desktop staging](#desktop-staging) |
| Files never appear under a mapping | [Desktop staging](#desktop-staging) |
| Phone says *not enrolled* / `401` | [Android](#android-client) |
| Phone uploads `422` | [Android](#android-client) |
| Photos land in the wrong day folder | [Capture date](#capture-date) |
| Duplicate not detected | [Deduplication](#deduplication) |
| Cleanup button does nothing / no dialog | [Local cleanup](#local-cleanup-on-the-phone) |
| Digest never arrives | [E-mail digest](#e-mail-digest) |
| Service does not start / exits immediately | [Service lifecycle](#service-lifecycle) |
| Catalog looks empty after upgrade | [Database](#database) |

---

## Connectivity

**UI unreachable from a phone**

1. Server on the PC: `curl http://localhost:5080/healthz` — if this fails, the process is not running
   or is bound to another port (`Kestrel:Endpoints:Http:Url`).
2. From the phone's browser open `http://<pc-ip>:5080`. If it fails but `localhost` works, the listen
   address is `127.0.0.1` instead of `0.0.0.0`, or the firewall blocks 5080.
3. Allow the port on the private profile:

   ```powershell
   New-NetFirewallRule -DisplayName "FamilyPhotoSync (LAN)" -Direction Inbound `
     -Protocol TCP -LocalPort 5080 -Action Allow -Profile Private
   ```

4. Check the phone is not on guest Wi-Fi with client isolation, and not on mobile data/VPN.

**QR onboarding fails with *The QR code does not contain a server URL*** — the payload was produced by
something else; regenerate it from **Devices → Show QR**.

**Phone pairs but every request fails** — the QR's `url` must be reachable *from the phone*. A QR showing
`http://localhost:5080` was generated while browsing via `localhost`. The Devices page flags this
("Phones cannot reach …") and offers a prefilled LAN address; the value is also editable in
**Settings → Server address for Android phones** (`Server:PublicBaseUrl` is the file fallback).

---

## NAS and SMB

Always start with **Settings → Test connection** and **Dashboard → Check NAS**.

| Error text | Meaning | Fix |
| --- | --- | --- |
| `The share name was not found on the NAS.` (67) | Share name typo, or the NAS hides it from this account | Correct `ShareName` (no slashes) / grant share access |
| `Logon failure: the NAS rejected the configured username or password.` (1326) | Wrong credentials, expired account, or account disabled | Re-enter the password in Settings |
| `Access denied by the NAS for the configured account.` (5) | Account authenticated but lacks write permission | Grant read/write on the share |
| `The NAS host was not found on the network.` (53) | Wrong host, DNS issue, NAS offline | Ping the NAS from the PC |
| `A credential conflict exists for this NAS host.` (1219) | Another session to the same host uses different credentials | `net use \\192.168.1.50\FamilyPhotos /delete`, or restart the service |
| `WNetAddConnection2 failed with Win32 error N.` | Unmapped code | Check NAS logs; code 1219/1326 covered above |
| `The share \\… is not writable. …` | Write probe failed | Check permissions and that the share is not read-only |

**`ReconnectOnFailure = true` already retries once** (tears down the stale handle, then re-authenticates);
if it still fails, the session must be cleaned outside the app.

**Service runs but `WNetAddConnection2` always fails** — the credentials are bound to the *service logon
session*. Running `dotnet run` as your user and the service as another account are two different
sessions; configure credentials while running in the same context you will run in production.

**Everything works after a manual `net use` but not from the service** — the Windows Service account has
no interactive mapping. That is expected: the app performs the connection itself, but the account must
be allowed to authenticate to the NAS (domain trust, same workgroup, or matching credentials).

---

## Desktop staging

**`Source folder '<path>' is not available.`**
The folder is missing, the drive is unmounted, or the service account cannot see it. Verify with the
*service* account, not your desktop session. UNC sources are not supported for staging — sources are
local folders on the PC.

**`Target path rejected: …`**
The mapping's target root is not an acceptable UNC path. Use `\\host\share` (no `Z:\`, no `..`).

**`NAS session unavailable: …`** — see [NAS and SMB](#nas-and-smb).

**Files never appear**

1. Is the mapping enabled, and is the child file's extension in `StagingIngest:AllowedExtensions`?
2. Is the file still being written? Files modified within `FileSettleDelaySeconds` are deferred.
   Check the counter in `Staging pass <name>: … deferred=N`.
3. Was the file already processed? The ledger fingerprints `(path, size, last-write)` for 180 days —
   touching a file changes its fingerprint and it is re-evaluated (and dedups by content).
4. Look at **Mappings → last error** and **Activity** filtered by category `Staging`.
5. Run **Run now** on the mapping to bypass the poll interval.

**`Cannot enumerate '<path>': …`** — permission or IO error walking the tree; check ACLs.

**Files are re-ingested after being deleted from the staging folder and copied back** — expected once:
the ledger row's fingerprint no longer matches a file that reappears with a new write time; content
dedup still prevents a second copy on the NAS.

**`DeleteSource` did not delete** — check the warning
`Ingested '<file>' but could not delete the source file.` A locked file is skipped and the warning is
logged; it is deleted on a later pass after the ledger check (the row exists, but deletion is retried
only when the file is ingested again — delete it manually or clear the lock).

---

## Android client

| Message / symptom | Cause | Fix |
| --- | --- | --- |
| *This phone is not enrolled yet. Scan the QR code from the server.* | No config in app prefs | Onboarding → scan QR |
| `401` / *The device token was rejected. Re-scan the onboarding QR code.* | Token rotated, device disabled or deleted | **Show QR** again, or re-enable the device |
| *Photo and video access is required before a backup can run.* | Permission revoked | Dashboard → **Grant access** (Android 14: also allow "selected photos" only if you accept partial backups) |
| Upload returns `422` | File changed between hashing and upload (rare), or a proxy altered the body | Retry; check storage health |
| *CLEARTEXT communication to … not permitted by network security policy* | Android 9+ blocks plain HTTP; the installed APK predates the network-security-config fix | Install the current APK (`android/app/src/main/res/xml/network_security_config.xml` permits cleartext for the LAN server) |
| Upload returns `503` | Server cannot write to the NAS | Fix the NAS first; the phone keeps the file |
| Upload returns `413` | File larger than `MaxUploadBytes` | Raise the limit (needs a restart) or record shorter clips |
| *Backup finished: 0 uploaded, 0 already archived, N failed* | Per-file failures | Server **Activity** filter `Level=Error`, category `Android` |
| Nothing happens at night | WorkManager constraints: needs unmetered network and battery not low; doze can delay the job | Use **Queue** while charging on Wi-Fi; check `adb shell dumpsys jobscheduler` |
| Phone says *Everything is already backed up* although the server's Assets page is empty | The phone was enrolled against another server/token but kept its old ledger. Current builds clear the ledger automatically when the URL or token changes; for an older build use Settings → **Un-enrol**, then scan the QR again |
| After switching servers the first run is slow | The ledger was cleared, so every file is hashed and `verify`-checked once; nothing is re-uploaded when the server already has it |
| Progress frozen for minutes on one video | Large file streaming; notification updates every 8 MB / 2 s | Normal |
| *Remove local copies* shows no dialog | API < 30 (direct delete) or nothing eligible | Check retention days and the verified count |

**Reading app logs**

```powershell
adb logcat --pid=$(adb shell pidof net.familyphotosync.app)
```

**Reset the client** — Settings → **Un-enrol** keeps the archive and re-syncs from scratch after
re-onboarding; clearing app data also drops the ledger (files are re-verified by hash, nothing is
duplicated).

---

## Capture date

If a photo lands in today's folder instead of the day it was taken:

1. **Assets** page → *Date source* column: `Exif` is the only value that proves metadata was read.
2. `ClientProvided` means the phone sent `X-Captured-Utc` but the file had no EXIF date.
3. `FileCreated` / `FileModified` means neither existed — typical for files copied by iCloud/Dropbox
   that lost EXIF, or for `.heic` variants without metadata.
4. `Unknown` means timestamps were implausible (< 1990 or in the future) and the service clock was used.

Photos are never moved after the fact. Fixing the folder layout for existing files is a manual NAS
operation; to avoid it, check a few files from a new source first.

---

## Deduplication

The catalog key is `(SourceLabel, Sha256Hash)`.

| Observation | Explanation |
| --- | --- |
| Same photo from two phones → two files | Labels are independent archives by design |
| Same photo uploaded twice from one phone → one file | Duplicate, no second row |
| Renamed copy of the same bytes → duplicate, no new file | Hash matches |
| Same name, different content → `name_hash6.ext` | Collision rename |
| Re-upload after deleting the NAS file by hand → **not** re-created | The catalog still has the row; delete the row (or reset the catalog) if you need it back |
| After a catalog reset the Assets page is empty but the NAS has files | Re-run the phones (or staging) once: identical files are answered as `duplicate` and their catalog rows are recreated without copying bytes |

---

## Local cleanup on the phone

- Requires `retentionDays > 0`, files confirmed by the server, and capture older than the horizon.
- Android 11+ always shows one system dialog; declining it changes nothing (the ledger keeps the items).
- Files deleted outside the app leave stale ledger entries — harmless (the keys never match again).

---

## E-mail digest

| Symptom | Check |
| --- | --- |
| No mail at all | `Digest:Enabled = true`; Activity category `Digest`; log `Daily digest skipped: SMTP or recipients are not configured.` |
| **Send test e-mail** fails | Error is shown in the red banner (server response text; never the password) |
| Authentication failures | Use port 587 + STARTTLS, or 465 + "SSL on connect" — not both |
| Mail delivered but empty | The 24 h window had no activity; the digest still reports totals and mapping status |
| Wrong send hour | `Digest:SendHourLocal` is the **server's** local hour |

---

## Service lifecycle

**Service starts then stops immediately** — run it in a console with the same configuration
(`dotnet FamilyPhotoSync.Server.dll`) to see the exception; common causes are a locked/corrupt
database file or an unusable key directory.

**`Unable to persist activity log entry.` in the log** — the database is read-only or locked by another
process; the ingest pipeline keeps working but loses history. Fix file permissions/locks.

**Startup log `Seeded N staging mapping(s) from appsettings.json.`** appears once; if it repeats on every
start, mappings are not being persisted (database not writable).

**`The stored NAS password could not be decrypted. Re-enter it in the Web Admin UI.`** — the Data
Protection key ring changed, or the DB was restored from another machine/account (`CurrentUser` DPAPI
scope). Re-enter NAS and SMTP passwords; device tokens must be rotated as well. To avoid this when the
service account differs from the account used for a trial run, set
`Server:DataProtectionKeyScope` to `LocalMachine` before the first setup
([operations.md](./operations.md#the-account-problem-and-the-fix)).

---

## Database

- **"SQLite Error 1: 'no such table'"** after upgrading from a build that used `EnsureCreated`: stop the
  service, delete `FamilyPhotoSync.db*`, start again (catalog rebuilds; NAS files untouched).
- **"database is locked"** — the file is on a network share or another process has it open. It must be on
  local storage; stop duplicate instances.
- **Catalog empty after restore** — you restored the DB without the `-wal`/`-shm` files while the service
  was stopped mid-write, or restored an empty database. Restore all three files from a consistent backup.
- **Slow Activity page** — `IngestLog` grew large; trim it
  ([operations.md](./operations.md#housekeeping)).

---

## When you need more detail

| Need | Do |
| --- | --- |
| Verbose framework logs | `Logging:LogLevel:Default = Debug` and `Microsoft.EntityFrameworkCore = Information`, restart |
| Trace a single request | Add `?` filters on **Activity** by category (`Android`, `Staging`) |
| Check the effective settings | **Settings** page shows the effective share root, masked secrets and policy values |
| Confirm migrations ran | `dotnet dotnet-ef migrations list --project src\FamilyPhotoSync.Core --startup-project src\FamilyPhotoSync.Core` |
| Prove the NAS is writable outside the app | Create and delete a file in `\\host\share` from the same account |
