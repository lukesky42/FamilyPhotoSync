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

## Scheduling

| Trigger | Request |
| --- | --- |
| `Application.onCreate` (enrolled only) and after enrolment | `enqueueUniquePeriodicWork("family-photo-sync-periodic", UPDATE, 24 h)` with initial delay to the next `preferredSyncHour`, constraints `UNMETERED` + `batteryNotLow` |
| Dashboard **Queue** / Settings **Queue background pass** | `enqueueUniqueWork("family-photo-sync-now", KEEP)` with `NetworkType.CONNECTED` |
| Dashboard **Back up now** | Runs in the UI's `ViewModel` with live progress (uses any network, stops if the app is destroyed — use **Queue** for unattended runs) |
| Server reports a new `preferredSyncHour` | periodic work re-enqueued with `UPDATE` |

The worker calls `setForegroundAsync` with a `dataSync` foreground notification; the manifest declares
`androidx.work.impl.foreground.SystemForegroundService` with `foregroundServiceType="dataSync"`.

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
