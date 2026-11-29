# Android client

Native Kotlin app in [`android/`](../android) — one instance on each family phone. It uploads
original-quality media over Wi-Fi, remembers what the server confirmed, and offers to free space.
Automatic backups are **off by default**: the user enables them on the phone, and the server decides
the schedule per device.

| | |
| --- | --- |
| Package | `net.familyphotosync.app` |
| Version | 1.0.0 (versionCode 1) |
| minSdk / target / compile | 26 / 35 / 35 |
| UI | Jetpack Compose, Material 3 |
| Networking | OkHttp 4 (streaming bodies) + kotlinx.serialization |
| Scheduling | WorkManager (`CoroutineWorker`, foreground `dataSync`) |
| Onboarding | CameraX + ZXing QR scanner, manual entry fallback |

## Screens

```mermaid
flowchart LR
    A["Dashboard"] -->|"Grant access"| B["Media permission"]
    A -->|"Back up now"| C["SyncEngine (foreground)"]
    A -->|"Queue"| D["WorkManager one-shot"]
    A -->|"Delete verified copies"| E["MediaStore.createDeleteRequest"]
    A -->|"See which files failed"| L["Log tab"]
    F["Onboarding"] -->|"QR scan / manual"| G["ServerConfig saved + scheduled"]
    H["Settings"] -->|"Automatic backup switch"| G
    H -->|"Queue / Un-enrol"| G
```

| Tab | Contents |
| --- | --- |
| **Dashboard** | Server + device name, confirmed-item count, automatic-backup state, permission banner, **Back up now**, **Queue**, live progress (phase, current file, n/total, uploaded/failed), **Pause**/**Resume** and **Stop** while a pass runs, **Delete verified copies** card (always visible), last-run summary/error with a link to the log when failures exist |
| **Onboarding** | QR scanner (camera permission on demand), manual entry (URL, device name, token, retention) |
| **Settings** | Effective policy (device, server, retention, confirmed count), **NAS target path** editor with **Save NAS path** / **Use default**, **Automatic backup** switch with the server schedule and the next-run countdown, **On this phone** rules (what to back up, keep prefix, keep window, ignore-older cutoff), **Queue background pass**, **Un-enrol**, About |
| **Log** | Upload failures and passes that stopped early: file name, reason, HTTP status, size, when, how many attempts; **Copy** and **Clear** |

## Permissions

| Permission | When it is requested | Used for |
| --- | --- | --- |
| `READ_MEDIA_IMAGES`, `READ_MEDIA_VIDEO`, `READ_MEDIA_VISUAL_USER_SELECTED` (33+/34+) | Dashboard **Grant access** | Reading original media |
| `READ_EXTERNAL_STORAGE` (≤ 32) | same | Same on older releases |
| `WRITE_EXTERNAL_STORAGE` (≤ 29) | implicit | Direct deletion on API 26–29 |
| `POST_NOTIFICATIONS` (33+) | system prompt after first channel use | Progress and cleanup notifications |
| `CAMERA` | **Open QR scanner** | Onboarding only |
| `INTERNET`, `ACCESS_NETWORK_STATE` | install time | Uploads, Wi-Fi checks |
| `FOREGROUND_SERVICE`, `FOREGROUND_SERVICE_DATA_SYNC` | install time | Surviving screen-off during long uploads |
| `RECEIVE_BOOT_COMPLETED` | install time | WorkManager reschedules after reboot |

If media access is missing the worker stops immediately with the message
*"Photo and video access is required before a backup can run."* and the app posts a reminder.

## Synchronisation algorithm

[`SyncEngine.run`](../android/app/src/main/java/net/familyphotosync/app/sync/SyncEngine.kt):

1. Read `ServerConfig`; not enrolled → stop with `This phone is not enrolled yet…`.
2. `POST /api/sync/heartbeat` (best effort, updates last-seen on the server).
3. `GET /api/sync/policy` → retention days, the per-device `schedule` and the device's
   `targetNasRoot`/`targetSubfolder`; when any changed they are persisted and the periodic work is
   re-enqueued if the schedule changed.
4. Query `MediaStore` (images + videos, `IS_PENDING = 0`) oldest capture first. The *what to back up*
   scope from **Settings → On this phone** decides which folders are read at all: **Camera roll only**
   (default, everything under `DCIM` except Screenshots folders), **Camera roll + screenshots**
   (also `DCIM/Screenshots` and `Pictures/Screenshots`), or **Everything** (`RELATIVE_PATH`/
   `_data` unfiltered, so WhatsApp and other downloads are included). Then drop items older than the
   phone's *ignore media older than* cutoff (off by default).
5. Skip ledger entries already known as verified.
6. For each remaining item:
   - SHA-256 of the original stream;
   - `GET /api/sync/verify` → if present, mark verified (no upload);
   - else `POST /api/sync/upload` with `X-File-Name`, `X-Sha256`, `X-Captured-Utc`;
     the `Content-Length` is the **measured** provider length (`openAssetFileDescriptor(...).length`),
     not the cached MediaStore `SIZE`. If OkHttp still aborts with
     *expected N bytes but received M* (an edited screenshot whose MediaStore row is stale, or a
     provider that streams a different length than it reports), the file is re-posted **once** as a
     chunked body with no length at all — see [Upload log](#upload-log);
   - `stored`/`duplicate` → mark verified; `401` → abort the pass and ask for a new QR.
7. Persist summary (`lastRunSummary`, `lastRunAtMs`, `lastError`).
8. Return the verified items outside the keep window as *deletable*: older than both the server
   retention and the phone-side keep days, and never those matching the keep prefix.
9. `POST /api/sync/report` with the counters (also when nothing was uploaded and when the pass failed)
   so the server can email the **sync report**. A failure here is ignored — mail never blocks a backup.

Progress is reported at most every 8 MB or 2 s during an upload to keep the notification cheap.

**Pause / Stop.** The dashboard drives a [`SyncControl`](../android/app/src/main/java/net/familyphotosync/app/sync/SyncControl.kt)
shared with the running pass. *Pause* is cooperative: the engine holds at the next item boundary, so
the file in flight completes (and is ledgered) but nothing new starts. *Stop* sets a flag, cancels the
active OkHttp call (so a multi-gigabyte upload ends immediately) and the engine returns a partial
outcome — no report email is sent, but items verified before the stop stay verified. A one-shot pass
queued through WorkManager is cancelled at the same time.

## Local state

`SharedPreferences` file `family_photo_sync`:

| Key | Content |
| --- | --- |
| `config` | JSON `ServerConfig` (`deviceName`, `serverUrl`, `token`, `retentionDays`, `automaticSyncEnabled`, `schedule`) |
| `sync_log` | JSON array of upload-log entries (see [Upload log](#upload-log)), newest first, capped at 200 |
| `verified_keys` | JSON set of `"<mediaId>:<dateTakenMs>"` confirmed by the server |
| `verified_at` | JSON map key→epoch millis |
| `local_policy` | JSON `LocalPolicy` (`scanScope`, `skipPrefix`, `keepDays`, `ignoreOlderThanDays`) — phone-only scan and retention rules |
| `last_summary`, `last_run_at`, `last_error` | Dashboard state |

`"<mediaId>:<dateTakenMs>"` survives MediaStore re-indexing. The ledger is **not** a second catalog:
it only says "this phone's row was confirmed".

**When the ledger is cleared** — the ledger only means something for the exact `(server, token)` pair
that confirmed it ([`EnrolmentPolicy`](../android/app/src/main/java/net/familyphotosync/app/data/EnrolmentPolicy.kt)):

| Event | Ledger | Why |
| --- | --- | --- |
| Normal run, app update | kept | same identity |
| Re-scan QR with the same URL **and** the same token | kept | same server, same device record |
| QR/manual enrolment with a **different URL** (e.g. `localhost:5118` → production) | **cleared** | files must be verified against the new server |
| QR/manual enrolment with a **different token** (device re-created, token rotated) | **cleared** | the old confirmations belong to another record |
| **Un-enrol** | **cleared** | "forget this server and what it confirmed" |

After a clear, the next run hashes each file and asks `GET /api/sync/verify`; nothing is re-uploaded
when the server already has it.

## Upload log

The **Log** tab is the phone-side answer to *"which files did not get backed up, and why?"* — the
server's Activity page shows the request side, the phone shows the file side.

| Recorded | Detail |
| --- | --- |
| One line per failed file | `fileName` · size · `HTTP nnn` · when · reason |
| One line per run-level failure | A pass that stopped before finishing (no token, no media permission, NAS unreachable, `401`, unhandled exception) is listed as *Backup pass stopped* |
| Attempts | The same file failing with the same message is **one** line with `×N` and the latest timestamp, so a nightly retry does not flood the list |
| Cap | The newest **200** entries are kept (oldest dropped) |

Sources of the message text: [`FailureMessages`](../android/app/src/main/java/net/familyphotosync/app/sync/FailureMessages.kt)
turns transport errors into actionable text (`network security policy`, `TLS error …`, *file changed on the phone after it was scanned…*), [`ApiException`](../android/app/src/main/java/net/familyphotosync/app/net/SyncApiClient.kt)
keeps `HTTP <code> <reason>: <server body>` (e.g. `HTTP 503 Service Unavailable: {"status":"nasUnavailable", …}`),
and unexpected exceptions fall back to their own message.

> **`expected N bytes but received M`** — OkHttp's request-body check against the declared
> `Content-Length`. It means the phone cached a stale file size (typical after editing a screenshot)
> or the provider streams a different length than it reports. The client measures the real length
> before uploading and re-posts the file once without a fixed length, so a single occurrence is
> expected to heal itself and never reach the log; if it does, re-save the picture so MediaStore
> refreshes its size.

| Action | Effect |
| --- | --- |
| **Copy** | Puts the whole log on the clipboard as plain text (`2026-11-28 21:04  IMG_0001.jpg [4137211 bytes] HTTP 503  …`) — paste it into a bug report |
| **Clear** | Empties the log (`Upload log cleared.`) |
| Un-enrol / re-enrol against another server or token | The log is cleared together with the ledger, because the entries describe the previous server |
| Nothing failed | The tab explains that every attempted file was accepted |

Failed files are never marked verified, so the next pass retries them automatically; the log is purely
diagnostic and never blocks a backup.

## Scheduling

Automatic backups need **both** switches: the phone's own `automaticSyncEnabled` (Settings →
**Automatic backup**, **off by default**) and the server's per-device `ScheduleEnabled`
(server → Devices → Edit). The time window itself comes from the server.

| Trigger | Request |
| --- | --- |
| `Application.onCreate` (enrolled only), after enrolment, after toggling the switch or after a policy change | `enqueueUniquePeriodicWork("family-photo-sync-periodic", UPDATE, interval)` with `interval` = 24 h (`Daily`) or 7 days (`Weekly`) and an initial delay computed by [`SchedulePlanner.nextRunDelayMillis`](../android/app/src/main/java/net/familyphotosync/app/work/SchedulePlanner.kt); constraints `UNMETERED` + `batteryNotLow` |
| Phone switch off **or** server schedule disabled | `cancelUniqueWork("family-photo-sync-periodic")` — nothing runs automatically |
| Dashboard **Queue** / Settings **Queue background pass** | `enqueueUniqueWork("family-photo-sync-now", KEEP)` with `NetworkType.CONNECTED` |
| Dashboard **Back up now** | Runs in the UI's `ViewModel` with live progress (uses any network, stops if the app is destroyed — use **Queue** for unattended runs). **Pause** finishes the current item and holds the rest until **Resume**; **Stop** aborts the in-flight upload, leaves already verified items in the ledger and also cancels a queued one-shot pass |
| Dashboard **Delete verified copies** | Not scheduled at all: deletes every verified copy through one `MediaStore` confirmation |

`SchedulePlanner` is pure Kotlin (no Android types) so the arithmetic is unit-tested:

| Server value | Meaning on the phone |
| --- | --- |
| `frequency = Daily`, `hour = 2`, `minute = 30` | next run today at 02:30, or tomorrow if already past |
| `frequency = Weekly`, `dayOfWeek = 0` (Sunday), `hour = 3` | next Sunday at 03:00; `0` = Sunday … `6` = Saturday |

WorkManager may delay a run (doze, battery, no Wi-Fi): the window is a *target*, not a guarantee. If the
server schedule is edited, the phone picks it up on its next policy fetch and re-enqueues.

The worker calls `setForegroundAsync` with a `dataSync` foreground notification; the manifest declares
`androidx.work.impl.foreground.SystemForegroundService` with `foregroundServiceType="dataSync"`.

## Moving a phone from a local trial to production

The phone only stores four things: `serverUrl`, the device `token`, a display name and a retention
default. The `token` is the identity — it lives in the production database, encrypted. So the question
is always *"does the production server have the same device record?"*

| You already… | Do this on the phone | Ledger |
| --- | --- | --- |
| **A.** copied the trial `data\*` (catalog **and** `keys\`) to production, same URL later | nothing if the URL/port stays the same | kept |
| **B.** copied the trial catalog, but production has a different URL/port | Onboarding → scan the **production** QR (same token, new URL) | cleared once, then every file is re-verified (no re-upload) |
| **C.** started production with a **fresh** catalog | enrol the device again on production (**Devices → Enrol device**) and scan its QR (new token) | cleared; files are re-verified and re-uploaded where needed |
| **D.** production runs on the same host/port with the same catalog | nothing | kept |

Steps that apply to all cases:

1. Server → **Settings**: verify `/healthz` is `200` and the NAS **Test connection** succeeds — a phone
   only uploads when the server can write to the share.
2. Generate the QR from the **production** UI. If you open the UI via `localhost`, the QR would contain
   `http://localhost:5080`, which the phone cannot reach: the Devices page detects this and offers a
   prefilled LAN address (**Use this address**), or set it in **Settings → Server address for Android
   phones** (file fallback: `Server:PublicBaseUrl`). Browse the UI from the LAN IP as a third option.
3. Phone → **Onboarding** → scan the QR. A snackbar confirms the enrolment; if the server or token
   changed it also says that the sync history was reset.
4. Dashboard → **Grant access** (if the production server is a different install on a new phone image)
   → **Back up now** and watch the counters.
5. Server → **Assets** should list the files (case A and B keep the rows; case C rebuilds them as the
   phone re-verifies).

**Case C details.** Because the phone re-uploads, the pipeline compares each file with what is already
at the destination path: identical bytes are answered as `duplicate`, no second copy is created, and the
missing catalog row is recorded ("Recovered existing file …"). So a fresh catalog on top of an existing
archive heals itself — for the files the phones still have. Staging mappings repopulate the same way on
their next pass.

**Do not** just clear app data instead of re-enrolling: that loses the token as well, which is fine, but
you must then scan a QR anyway.

> Manual entry (Onboarding → *Enter the details manually*) is the way to change **only the URL**: paste
> the same token from the server's QR. If you paste an old token against a fresh catalog you get
> `401`, and **Rotate token** on the server is the fix.

## Freeing space

Deletion is limited by the phone-only policy in **Settings → On this phone**. The rules are stored in
`SharedPreferences`; the server cannot change them.

| Field | Default | Effect |
| --- | --- | --- |
| **What to back up** | Camera roll only | `Camera roll only` scans everything under `DCIM` except Screenshots folders (the stock camera output); `Camera roll + screenshots` also includes `DCIM/Screenshots` and `Pictures/Screenshots`; `Everything` scans every image and video MediaStore lists, including WhatsApp and other downloads. Out-of-scope files are never hashed, uploaded or offered for deletion |
| **Keep the newest photos for (days)** | `60` | A verified copy younger than this is never offered for deletion — the phone floor on top of the server retention. `0` removes the floor |
| **Keep prefix** | `keep` | Files whose display name starts with this prefix (case-insensitive) are never deleted. Empty disables it |
| **Ignore media older than (days)** | `-1` (off) | Media older than this is not scanned, hashed or uploaded at all. `-1`/blank disables the cutoff |

Two deletion paths, both safe:

- **Automatic reminder.** The worker collects verified items older than
  `max(server retentionDays, keepDays)` (`retentionDays = 0` still disables the reminder) and posts a
  notification *"N verified item(s) are outside the keep window and can be removed"*.
- **Manual.** Dashboard → **Delete verified copies** deletes every verified copy older than
  `keepDays` — the phone floor only; the server retention is just the reminder trigger. The card shows
  how many are eligible. Photos and videos from the last `keepDays` days are always kept, so nothing
  is mass-deleted by accident; set `keepDays = 0` to restore the old "delete everything verified"
  behaviour.

Both go through `MediaDeleter`:

- Android 11+ → one `MediaStore.createDeleteRequest` dialog for the whole batch, launched through
  `ActivityResultContracts.StartIntentSenderForResult`; on `RESULT_OK` the ledger keys are dropped.
- Android 8–10 → direct `ContentResolver.delete`, failures are ignored.
- Files that were never confirmed are never offered, and neither are files matching the keep prefix.

> Silent deletion of other apps' media is not permitted by Android; the single confirmation dialog is
> the platform limit. Granting "All files access" would not remove it.

## Building

Requires **JDK 17** and Android SDK **platform 35** + **build-tools 35.0.0**. Configure the SDK path
once (git-ignored):

```properties
# android/local.properties
sdk.dir=C\:\\path\\to\\android-sdk
```

The helper script finds a JDK 17+ (JAVA_HOME, then the usual JDK/Android Studio locations), checks the
SDK path, runs the Gradle tasks and copies the APK to `assets\android` (git-ignored):

```powershell
.\scripts\build-android-apk.ps1                     # debug APK
.\scripts\build-android-apk.ps1 -Test -Lint         # + JVM tests + Android lint
.\scripts\build-android-apk.ps1 -Install            # build, then `adb install -r`
.\scripts\build-android-apk.ps1 -Configuration Release
```

Equivalent manual commands:

```powershell
cd android
.\gradlew.bat :app:assembleDebug          # app\build\outputs\apk\debug\FamilyPhotoSync.apk
.\gradlew.bat :app:testDebugUnitTest      # JVM tests
.\gradlew.bat :app:lintDebug              # 0 errors required
adb install -r app\build\outputs\apk\debug\FamilyPhotoSync.apk
```

Gradle/AGP/Kotlin: Gradle 8.14 (wrapper), AGP 8.9.2, Kotlin 2.1.10, Compose BOM 2025.02.00.

## Onboarding payload

The QR encodes JSON produced by `AndroidDeviceService.BuildQrPayload`:

```json
{ "v": 1, "name": "LucaPhone", "url": "http://192.168.1.50:5080", "token": "…64 hex…", "retentionDays": 10, "targetNasRoot": "\\\\192.168.1.50\\FamilyPhotos\\Luca", "targetSubfolder": "LucaPhone" }
```

Unknown fields are ignored, `retentionDays` is optional (falls back to 14), a missing `token` or
`url` is rejected with *"This QR code is not a FamilyPhotoSync onboarding code."*. The `url` must be
reachable **from the phone** — a `localhost` URL in `Server:PublicBaseUrl` would break onboarding.
`targetNasRoot`/`targetSubfolder` are informational (the app pre-fills **Settings → NAS target path**);
they are not required.

## NAS target path from the phone

**Settings → NAS target path** edits the device's full archive root without touching the server PC:

| Field value | Effect |
| --- | --- |
| `\\NAS\Photos\Luca` | Files land in `\\NAS\Photos\Luca\{yyyy}\{MM}\{target folder}\` |
| Blank | Follows the NAS share configured in the server's **Settings** |

**Save NAS path** calls `POST /api/sync/settings`; **Use default** sends a blank value. Validation runs on
the server (UNC path, no mapped drive letters, no traversal) and a rejection shows the server message in
the snackbar. The value round-trips through `GET /api/sync/policy`, so a change made on the server's
**Devices → Edit** page appears on the phone after its next policy fetch.

## Diagnostics on the phone

| Signal | Where |
| --- | --- |
| Last run summary/error | Dashboard → *Last run* card |
| **Which files failed and why** | **Log** tab (per-file entries with HTTP status, size and attempt count) — or **Copy** and paste them |
| Work history | `adb shell dumpsys jobscheduler \| findstr familyphotosync` |
| App logs | `adb logcat --pid=$(adb shell pidof net.familyphotosync.app)` |
| Reset the app state | Settings → **Un-enrol** (keeps the archive), or clear app data |

## Known limitations

| Limitation | Reason / workaround |
| --- | --- |
| VPN/airplane mode breaks uploads | WorkManager waits for unmetered connectivity; use **Back up now** on Wi-Fi |
| Very large videos may take a while on 2.4 GHz | Uploads stream; keep the phone charging/on Wi-Fi |
| No background *continuous* upload | Scheduled batch by design (battery); use **Queue** or **Back up now** for extra passes |
| Automatic backups never start | Needs *both* switches (phone **Automatic backup** + server **Devices → Edit → Automatic backup**), Wi-Fi and non-low battery |
| Deletion needs a tap | Android platform restriction (see above) |
| Nothing is offered for deletion although the server retention passed | The phone keep window (default 60 days) or the keep prefix still protects the files — Settings → **On this phone** |
| Token is recoverable from the QR | Needed for re-onboarding; rotate it if a phone is lost ([security.md](./security.md)) |
| Traffic to the LAN server is plain HTTP | `res/xml/network_security_config.xml` permits cleartext (Android 9+ blocks it by default); an `https://` server address works unchanged because system CAs stay trusted. Builds before this fix fail with *CLEARTEXT communication … not permitted by network security policy* |
