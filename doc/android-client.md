# Android client

Native Kotlin app in [`android/`](../android) — one instance on each family phone. It schedules
itself, uploads original-quality media over Wi-Fi, remembers what the server confirmed, and offers to
free space once the retention window has passed.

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
    A -->|"Remove local copies"| E["MediaStore.createDeleteRequest"]
    F["Onboarding"] -->|"QR scan / manual"| G["ServerConfig saved + scheduled"]
    H["Settings"] -->|"Queue / Un-enrol"| G
```

| Tab | Contents |
| --- | --- |
| **Dashboard** | Server + device name, confirmed-item count, permission banner, **Back up now**, **Queue**, live progress (phase, current file, n/total, uploaded/failed), cleanup card, last-run summary and error |
| **Onboarding** | QR scanner (camera permission on demand), manual entry (URL, device name, token, retention) |
| **Settings** | Effective policy (device, server, retention, confirmed count, next automatic run), **Queue background pass**, **Un-enrol**, About |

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
3. `GET /api/sync/policy` → retention days; if the server's `preferredSyncHour` differs from the stored
   one it is persisted and the periodic work is rescheduled.
4. Query `MediaStore` (images + videos, `IS_PENDING = 0`), oldest capture first.
5. Skip ledger entries already known as verified.
6. For each remaining item:
   - SHA-256 of the original stream;
   - `GET /api/sync/verify` → if present, mark verified (no upload);
   - else `POST /api/sync/upload` with `X-File-Name`, `X-Sha256`, `X-Captured-Utc`;
   - `stored`/`duplicate` → mark verified; `401` → abort the pass and ask for a new QR.
7. Persist summary (`lastRunSummary`, `lastRunAtMs`, `lastError`).
8. Return the verified items older than the retention horizon as *deletable*.

Progress is reported at most every 8 MB or 2 s during an upload to keep the notification cheap.

## Local state

`SharedPreferences` file `family_photo_sync`:

| Key | Content |
| --- | --- |
| `config` | JSON `ServerConfig` (`deviceName`, `serverUrl`, `token`, `retentionDays`, `preferredSyncHour`) |
| `verified_keys` | JSON set of `"<mediaId>:<dateTakenMs>"` confirmed by the server |
| `verified_at` | JSON map key→epoch millis |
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

## Scheduling

| Trigger | Request |
| --- | --- |
| `Application.onCreate` (enrolled only) and after enrolment | `enqueueUniquePeriodicWork("family-photo-sync-periodic", UPDATE, 24 h)` with initial delay to the next `preferredSyncHour`, constraints `UNMETERED` + `batteryNotLow` |
| Dashboard **Queue** / Settings **Queue background pass** | `enqueueUniqueWork("family-photo-sync-now", KEEP)` with `NetworkType.CONNECTED` |
| Dashboard **Back up now** | Runs in the UI's `ViewModel` with live progress (uses any network, stops if the app is destroyed — use **Queue** for unattended runs) |
| Server reports a new `preferredSyncHour` | periodic work re-enqueued with `UPDATE` |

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

1. The worker collects verified items whose capture date is older than `retentionDays`
   (`0` disables this) and posts a notification with the count.
2. **Remove local copies** asks `MediaDeleter`:
   - Android 11+ → one `MediaStore.createDeleteRequest` dialog for the whole batch, launched through
     `ActivityResultContracts.StartIntentSenderForResult`; on `RESULT_OK` the ledger keys are dropped.
   - Android 8–10 → direct `ContentResolver.delete`, failures are ignored.
3. Files that were never confirmed are never offered.

> Silent deletion of other apps' media is not permitted by Android; the single confirmation dialog is
> the platform limit. Granting "All files access" would not remove it.

## Building

Requires **JDK 17** and Android SDK **platform 35** + **build-tools 35.0.0**. Configure the SDK path
once (git-ignored):

```properties
# android/local.properties
sdk.dir=C\:\\path\\to\\android-sdk
```

```powershell
cd android
.\gradlew.bat :app:assembleDebug          # app\build\outputs\apk\debug\app-debug.apk
.\gradlew.bat :app:testDebugUnitTest      # 9 JVM tests
.\gradlew.bat :app:lintDebug              # 0 errors required
adb install -r app\build\outputs\apk\debug\app-debug.apk
```

Gradle/AGP/Kotlin: Gradle 8.14 (wrapper), AGP 8.9.2, Kotlin 2.1.10, Compose BOM 2025.02.00.

## Onboarding payload

The QR encodes JSON produced by `AndroidDeviceService.BuildQrPayload`:

```json
{ "v": 1, "name": "LucaPhone", "url": "http://192.168.1.50:5080", "token": "…64 hex…", "retentionDays": 10 }
```

Unknown fields are ignored, `retentionDays` is optional (falls back to 14), a missing `token` or
`url` is rejected with *"This QR code is not a FamilyPhotoSync onboarding code."*. The `url` must be
reachable **from the phone** — a `localhost` URL in `Server:PublicBaseUrl` would break onboarding.

## Diagnostics on the phone

| Signal | Where |
| --- | --- |
| Last run summary/error | Dashboard → *Last run* card |
| Per-file failures | progress line (`n failed`), details only on the server's Activity page |
| Work history | `adb shell dumpsys jobscheduler \| findstr familyphotosync` |
| App logs | `adb logcat --pid=$(adb shell pidof net.familyphotosync.app)` |
| Reset the app state | Settings → **Un-enrol** (keeps the archive), or clear app data |

## Known limitations

| Limitation | Reason / workaround |
| --- | --- |
| VPN/airplane mode breaks uploads | WorkManager waits for unmetered connectivity; use **Back up now** on Wi-Fi |
| Very large videos may take a while on 2.4 GHz | Uploads stream; keep the phone charging/on Wi-Fi |
| No background *continuous* upload | Daily batch by design (battery); use **Queue** for extra passes |
| Deletion needs a tap | Android platform restriction (see above) |
| Token is recoverable from the QR | Needed for re-onboarding; rotate it if a phone is lost ([security.md](./security.md)) |
| Traffic to the LAN server is plain HTTP | `res/xml/network_security_config.xml` permits cleartext (Android 9+ blocks it by default); an `https://` server address works unchanged because system CAs stay trusted. Builds before this fix fail with *CLEARTEXT communication … not permitted by network security policy* |
