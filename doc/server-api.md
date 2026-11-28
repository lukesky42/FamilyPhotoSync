# Server API reference

Base URL: `http://{host}:5080`. The `/api/sync/*` endpoints require a device token; `/healthz` and
the public gallery (`/gallery/*`) are anonymous.

| Endpoint | Method | Purpose |
| --- | --- | --- |
| `/api/sync/upload` | POST | Upload one media file (raw body) |
| `/api/sync/verify?sha256=…` | GET | Is this asset already archived for this device? |
| `/api/sync/policy` | GET | Retention, schedule, limits, allowed extensions |
| `/api/sync/heartbeat` | POST | Touch last-seen, returns the same policy values |
| `/gallery/thumb?path=…` | GET | JPEG thumbnail (480 px) of an archived file |
| `/gallery/download?path=…` | GET | Original file, `inline=true` to display instead of download |
| `/healthz` | GET | NAS writability probe for monitoring |

The Razor Pages admin UI under `/` is protected by the application password (`AdminAuth`); see
[security.md](./security.md#web-admin-ui).

## Authentication

```
X-Device-Token: <64 hex characters>
```

Tokens are created on the **Devices** page (32 random bytes, hex). They are stored encrypted
(Data Protection) and compared in constant time. A missing, unknown or disabled token yields
`401` with a ProblemDetails body:

```json
{
  "type": "https://tools.ietf.org/html/rfc9110#section-15.5.2",
  "title": "Unauthorized",
  "status": 401,
  "detail": "Unknown or disabled device token."
}
```

Recovering a phone after **Rotate token**: scan the new QR code; the old token stops working
immediately.

---

## POST /api/sync/upload

Streams one file into the atomic staging writer. The body is the raw file, never multipart.

### Headers

| Header | Required | Notes |
| --- | --- | --- |
| `X-Device-Token` | yes | Device identity; also selects the device's target folder |
| `X-File-Name` | yes | Percent-encode non-ASCII (`My%20Photo.jpg`). A leading path is stripped |
| `X-Sha256` | when `AndroidClientPolicy:RequireSha256Header` (default `true`) | Lower/upper-case hex of the file's SHA-256 |
| `X-Captured-Utc` | no | `yyyy-MM-dd'T'HH:mm:ss` wall-clock capture time, used when the file has no EXIF date |
| `Content-Length` | recommended | Checked against `MaxUploadBytes` before reading. A chunked body (no length) is accepted: the Android client falls back to it when the provider reports a stale file size, and Kestrel still enforces `MaxRequestBodySize` |

### Behaviour

1. Authenticate the device.
2. Reject missing headers (`400`) or oversized bodies (`413`).
3. Probe the NAS if the cached status is older than 2 minutes; `503` when it is not writable.
4. Stream to `{share}\.staging\{guid}.tmp` while hashing, verify, dedup, place, record.
   See [storage-pipeline.md](./storage-pipeline.md).

### Responses

`201 Created` — stored:

```json
{
  "status": "stored",
  "message": null,
  "sha256": "9f2c…",
  "sizeBytes": 4137211,
  "relativePath": "2026/11/LucaPhone/20261128_143210.jpg",
  "storedFileName": "20261128_143210.jpg",
  "capturedAtLocal": "2026-11-28T14:32:10",
  "renamedForCollision": false
}
```

`200 OK` — duplicate (already in the catalog, or identical bytes at the destination):

```json
{ "status": "duplicate", "message": "The asset is already present in the catalog.", "relativePath": "2026/11/LucaPhone/20261128_143210.jpg" }
```

`422 Unprocessable Entity` — hash mismatch (the `.tmp` is deleted):

```json
{ "status": "hashMismatch", "message": "The computed SHA-256 does not match X-Sha256.", "sha256": "3b71…" }
```

| Status | `status` value | When |
| --- | --- | --- |
| `400` | `invalidRequest` | Missing `X-File-Name`, unusable label/name, invalid target root |
| `401` | — | Unknown/disabled token (ProblemDetails) |
| `413` | — | `Content-Length` above `MaxUploadBytes` |
| `422` | `hashMismatch` | Received bytes do not match `X-Sha256` |
| `500` | `failed` | IO/DB error (message is the exception text) |
| `503` | `nasUnavailable` | Share not writable; retry later |

```json
{ "status": "nasUnavailable", "message": "The share \\\\192.168.1.50\\FamilyPhotos is not writable. …" }
```

### Example

```bash
sha=$(sha256sum IMG_0001.jpg | cut -d' ' -f1)
curl -X POST http://192.168.1.50:5080/api/sync/upload \
  -H "X-Device-Token: $TOKEN" \
  -H "X-File-Name: IMG_0001.jpg" \
  -H "X-Sha256: $sha" \
  -H "X-Captured-Utc: 2026-11-28T14:32:10" \
  -H "Content-Type: application/octet-stream" \
  --data-binary @IMG_0001.jpg
```

```powershell
curl.exe -X POST http://192.168.1.50:5080/api/sync/upload `
  -H "X-Device-Token: $env:FPS_TOKEN" `
  -H "X-File-Name: IMG_0001.jpg" `
  -H "X-Sha256: $(Get-FileHash IMG_0001.jpg -Algorithm SHA256 | ForEach-Object Hash)" `
  --data-binary "@IMG_0001.jpg"
```

---

## GET /api/sync/verify

| Query | Required | Notes |
| --- | --- | --- |
| `sha256` | yes | Exactly 64 hex characters, otherwise `400` |

```json
{ "exists": true, "relativePath": "2026/11/LucaPhone/20261128_143210.jpg", "sizeBytes": 4137211 }
```

The lookup is scoped to the calling device's label: two phones with the same photo each get their own
copy. `exists: false` means "upload it".

---

## GET /api/sync/policy

```json
{
  "deviceName": "LucaPhone",
  "retentionDays": 14,
  "maxUploadBytes": 8589934592,
  "requireSha256": true,
  "allowedExtensions": [".jpg", ".jpeg", ".png", ".heic", ".heif", ".dng", ".raw",
                       ".mp4", ".mov", ".3gp", ".mkv", ".avi", ".webp"],
  "schedule": {
    "enabled": true,
    "frequency": "Daily",
    "hour": 2,
    "minute": 30,
    "dayOfWeek": 0
  },
  "serverTimeUtc": "2026-11-28T16:05:00.1234567+00:00"
}
```

| Field | Notes |
| --- | --- |
| `retentionDays` | already includes the per-device override; `0` disables local deletion |
| `schedule.enabled` | per-device switch from **Devices → Edit**; `false` = manual only |
| `schedule.frequency` | `Daily` (every 24 h) or `Weekly` (every 7 days); mirrors `ScheduleFrequency` |
| `schedule.hour` / `minute` | local time on the phone (the phone computes the next run itself) |
| `schedule.dayOfWeek` | `0` = Sunday … `6` = Saturday, used only by `Weekly` |

The phone stores the schedule, re-enqueues its `PeriodicWorkRequest` when the values change, and runs
only when **both** its own "Automatic backup" switch and `schedule.enabled` are on. Manual
"Back up now" and "Delete verified copies" ignore both. `retentionDays` still drives the background
cleanup reminder.

## POST /api/sync/heartbeat

Empty body. Updates `LastSeenUtc` and returns:

```json
{
  "deviceName": "LucaPhone",
  "enabled": true,
  "retentionDays": 14,
  "serverTimeUtc": "2026-11-28T16:05:00.1234567+00:00"
}
```

`retentionDays` is an `int` here (the phone never needs a `null` override marker).

---

## GET /gallery/thumb and /gallery/download

Anonymous, read-only access to the archive, used by the public gallery pages. Both take a path
relative to the share root, exactly as stored in `SyncedAssets.RelativePath`
(`2026/11/LucaPhone/20261128_143210.jpg`).

| Endpoint | Query | Behaviour |
| --- | --- | --- |
| `/gallery/thumb` | `path` | `image/jpeg`, longest side 480 px, cached under `{DataDirectory}/thumbnails`. `415` for formats SkiaSharp cannot decode (HEIC, RAW), `404` for anything outside the archive |
| `/gallery/download` | `path`, `inline` (optional) | Original bytes with range support. Without `inline` a `Content-Disposition: attachment` is added. Videos and large photos are streamed from the NAS |

```bash
curl -o thumb.jpg "http://192.168.1.50:5080/gallery/thumb?path=2026%2F11%2FLucaPhone%2F20261128_143210.jpg"
curl -OJ "http://192.168.1.50:5080/gallery/download?path=2026%2F11%2FLucaPhone%2F20261128_143210.jpg"
```

`404` is returned for traversal attempts (`..`), absolute paths, `:` segments, dot-directories,
non-media extensions and anything that resolves outside the share root. Because the pages are
public, treat the whole gallery as "household LAN only" — see
[security.md](./security.md#public-gallery).

---

## GET /healthz

No authentication (read-only status, no secrets).

`200 OK` when the share is writable and the last probe succeeded:

```json
{ "status": "ok", "nas": "\\\\192.168.1.50\\FamilyPhotos", "checkedAtUtc": "2026-11-28T16:00:00Z" }
```

`503 Service Unavailable` otherwise:

```json
{
  "status": "degraded",
  "nas": "\\\\192.168.1.50\\FamilyPhotos",
  "error": "The share \\\\192.168.1.50\\FamilyPhotos is not writable. …",
  "checkedAtUtc": "2026-11-28T16:00:00Z"
}
```

The probe result is refreshed by `NasHealthCheckWorker` every configured interval; the endpoint never
blocks on a network call.

---

## Conventions

| Topic | Rule |
| --- | --- |
| Content type | Responses are `application/json` (errors: `application/problem+json`); uploads accept any `Content-Type` |
| Size limit | `AndroidClientPolicy:MaxUploadBytes` (Kestrel + explicit check when `Content-Length` is present) |
| Chunked uploads | A body without `Content-Length` is valid (`Transfer-Encoding: chunked`); the hash check still protects against truncation |
| Concurrency | Ingest is serialized inside the process; parallel uploads queue at the commit lock |
| Retries | Safe to retry any request: identical bytes become a `200 duplicate` |
| Auth | `/api/sync/*` = device token; `/gallery/*` + `/healthz` = anonymous; admin UI = cookie from `/Login` |
| Timeouts | Uploads can take minutes for large videos; no server-side request timeout is configured |
| CORS / HTTPS | Not enabled; the API is intended for the LAN. Terminate TLS at a reverse proxy if needed |
| Versioning | No version segment yet; `OnboardingPayload.v` in the QR carries the client contract version |
