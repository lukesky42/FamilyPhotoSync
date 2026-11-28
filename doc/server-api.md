# Server API reference

Base URL: `http://{host}:5080`. Everything except `/healthz` requires a device token.

| Endpoint | Method | Purpose |
| --- | --- | --- |
| `/api/sync/upload` | POST | Upload one media file (raw body) |
| `/api/sync/verify?sha256=…` | GET | Is this asset already archived for this device? |
| `/api/sync/policy` | GET | Retention, sync hour, limits, allowed extensions |
| `/api/sync/heartbeat` | POST | Touch last-seen, returns the same policy values |
| `/healthz` | GET | NAS writability probe for monitoring |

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
| `X-Device-Token` | yes | Device identity; also becomes the `{Label}` folder |
| `X-File-Name` | yes | Percent-encode non-ASCII (`My%20Photo.jpg`). A leading path is stripped |
| `X-Sha256` | when `AndroidClientPolicy:RequireSha256Header` (default `true`) | Lower/upper-case hex of the file's SHA-256 |
| `X-Captured-Utc` | no | `yyyy-MM-dd'T'HH:mm:ss` wall-clock capture time, used when the file has no EXIF date |
| `Content-Length` | recommended | Checked against `MaxUploadBytes` before reading |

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
  "relativePath": "2026/11/28/LucaPhone/20261128_143210.jpg",
  "storedFileName": "20261128_143210.jpg",
  "capturedAtLocal": "2026-11-28T14:32:10",
  "renamedForCollision": false
}
```

`200 OK` — duplicate (already in the catalog, or identical bytes at the destination):

```json
{ "status": "duplicate", "message": "The asset is already present in the catalog.", "relativePath": "2026/11/28/LucaPhone/20261128_143210.jpg" }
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
{ "exists": true, "relativePath": "2026/11/28/LucaPhone/20261128_143210.jpg", "sizeBytes": 4137211 }
```

The lookup is scoped to the calling device's label: two phones with the same photo each get their own
copy. `exists: false` means "upload it".

---

## GET /api/sync/policy

```json
{
  "deviceName": "LucaPhone",
  "retentionDays": 14,
  "preferredSyncHour": 2,
  "maxUploadBytes": 8589934592,
  "requireSha256": true,
  "allowedExtensions": [".jpg", ".jpeg", ".png", ".heic", ".heif", ".dng", ".raw",
                       ".mp4", ".mov", ".3gp", ".mkv", ".avi", ".webp"],
  "serverTimeUtc": "2026-11-28T16:05:00.1234567+00:00"
}
```

`retentionDays` already includes a per-device override. The phone uses `preferredSyncHour` for its
WorkManager schedule and `retentionDays` to decide what may be deleted locally.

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
| Size limit | `AndroidClientPolicy:MaxUploadBytes` (Kestrel + explicit check) |
| Concurrency | Ingest is serialized inside the process; parallel uploads queue at the commit lock |
| Retries | Safe to retry any request: identical bytes become a `200 duplicate` |
| Timeouts | Uploads can take minutes for large videos; no server-side request timeout is configured |
| CORS / HTTPS | Not enabled; the API is intended for the LAN. Terminate TLS at a reverse proxy if needed |
| Versioning | No version segment yet; `OnboardingPayload.v` in the QR carries the client contract version |
