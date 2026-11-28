# Security

Scope: a single-household deployment on a private LAN. This page states what is protected, what is
not, and the controls available to you.

## Threat model

| Attacker | Capability | Mitigation status |
| --- | --- | --- |
| Someone on the same Wi-Fi | Can reach `:5080`, sniff unencrypted HTTP | ⚠️ LAN trust assumed (see [Hardening checklist](#hardening-checklist)) |
| Malicious app on a family phone | Has the device token stored in app prefs | Token is per-device, token can be rotated/deleted server-side |
| Thief with the phone | Full app data | Rotate token; app has no archive access |
| Someone with read access to the PC's disk | Can copy the DB/keys | Keys are DPAPI-protected per account (Windows); tokens/secrets are recoverable by design (see below) |
| Compromised NAS account | Can read/overwrite the archive | Use a dedicated account limited to the share; the app never deletes archived files |
| Network attacker in a routed path | MITM of the HTTP API | ⚠️ No TLS; use a reverse proxy if the LAN is not trusted |

Out of scope: multi-tenant isolation, internet exposure, regulatory compliance.

## Secrets inventory

| Secret | At rest | In transit | Displayed |
| --- | --- | --- | --- |
| NAS SMB password | Data Protection ciphertext in `AppSettings` (`NasSmb.PasswordProtected`) | Never sent over the network by the app (used locally by `WNetAddConnection2`) | Mask `••••••••` |
| SMTP password | Data Protection (`Smtp.PasswordProtected`) | Sent to the SMTP server over TLS when configured | Mask |
| Android device tokens | Data Protection (`AndroidDevices.ProtectedToken`) | `X-Device-Token` header (plaintext on the LAN) | Inside the onboarding QR only |
| Data Protection key ring | Files under `Server:DataProtectionKeyDirectory`; **DPAPI-protected on Windows** | n/a | Never |

Guarantees implemented in code:

- `SmbConnectionSettings.ToString()` masks the password, so it cannot appear in logs, exceptions or
  diagnostics even if a settings object is logged.
- Exception messages from SMB are Win32 error codes plus the share path — never credentials.
- `IngestLog.Detail` stores paths and error text; password fields never reach it.
- Settings pages re-render the mask, not the value; an empty password field means "unchanged".

### Recovery by design

Both secrets **and** device tokens must be decryptable (the QR has to show a token, the SMB session
must present a password), so they are encrypted, not hashed. Consequences:

- The catalog alone is useless without the key ring.
- Whoever holds **both** the database and the key ring can read the tokens. Protect the PC and the
  service account.
- Losing the key ring is not a data-loss event for media, but secrets must be re-entered and every
  phone re-onboarded.

## Device authentication

```text
X-Device-Token: 64 hex chars (32 random bytes from RandomNumberGenerator)
```

- Stored encrypted, compared with `CryptographicOperations.FixedTimeEquals` against enabled devices.
- Disabled or unknown device → `401`, no information about which check failed.
- Tokens are **not** per-request signed and there is **no replay protection**; the risk is bounded by
  the LAN assumption and the fact that an attacker could only upload (never browse the archive).
- `Rotate token` invalidates the old value immediately; `Delete` removes the device and its token.

## Archive protection

- **UNC only.** `NasPath` rejects drive letters, relative roots and `..` segments, so a misconfigured
  client cannot redirect writes to `C:\Windows` or a hidden share.
- **No traversal in names.** `X-File-Name` is reduced to its leaf name and sanitised (Windows reserved
  names included), so a hostile client cannot escape `{Label}`.
- **Hash verification.** A corrupted or truncated upload is rejected (`422`) and the `.tmp` removed.
- **Append-only.** Neither the API nor the UI can delete or overwrite an archived file; a collision
  creates a new name instead.
- The NAS account needs write access only to the share; the app never touches other shares unless a
  mapping is configured for one.

## Web Admin UI

**There is no authentication or authorisation** (deliberate decision for a trusted LAN). Anyone who can
reach port 5080 can:

- read catalog metadata and activity (no passwords, no tokens, but file names and paths),
- change NAS/SMTP settings and mappings,
- enrol/disable devices and **read onboarding QR codes** (which contain a working token).

Mitigations that are in place: antiforgery tokens on every POST form, no secrets rendered, no file
download endpoints, exception handlers that do not echo stack traces in Production.

If that is not acceptable:

1. Bind Kestrel to `127.0.0.1` (`Kestrel:Endpoints:Http:Url`) and expose it through a reverse proxy
   with authentication and TLS (IIS, nginx, Caddy, Traefik).
2. Keep the LAN network for phones separate from guest Wi-Fi (client isolation).
3. Optionally add ASP.NET Core Identity / certificate auth to `Program.cs` — see
   [development.md](./development.md#add-a-web-admin-page).

## Transport

- HTTP only by default (`http://0.0.0.0:5080`). No HSTS, no HTTPS redirection (the redirect would break
  the plain-HTTP phone flow).
- Device tokens and the video/photo payloads are therefore visible to anyone who can observe the LAN.
  On WPA2/WPA3 with a trusted household this is normally acceptable; otherwise terminate TLS at a
  reverse proxy and point `Server:PublicBaseUrl` at `https://…` so the QR codes carry the TLS URL.
- Mail is sent with STARTTLS (587) or implicit TLS (465) as configured; unauthenticated, unencrypted
  relays are possible but discouraged.

## Data protection key management

- Keys are written to `Server:DataProtectionKeyDirectory`, app name `FamilyPhotoSync`, purpose string
  `FamilyPhotoSync.Secrets.v1`.
- On Windows the key ring is DPAPI-protected for the service account; on Linux restrict the directory
  permissions to the service user.
- Rotating keys (deleting the key ring) is a breaking operation: re-enter NAS/SMTP passwords and
  re-onboard every phone.
- Back up the key ring with the database — restoring only one of them is useless.

## Logging and privacy

Recorded: file names, relative paths, sizes, hashes, device/mapping names, error text.
Not recorded: passwords, tokens, e-mail bodies, image content.

Hashes and file names are personal data in a broad sense; the Activity page and digest stay inside the
household (LAN + the mailbox you configure).

## Hardening checklist

- [ ] Dedicated NAS account, rights limited to the photo share.
- [ ] `sc.exe config … obj=` dedicated service account (least privilege), password rotated.
- [ ] Remove the plain `NasSmbPolicy:Password` / `Smtp:Password` from `appsettings*.json` after the
      first boot.
- [ ] Firewall: port 5080 allowed only on the private profile / household subnet.
- [ ] Guest Wi-Fi isolated from the LAN service.
- [ ] Reverse proxy with auth + TLS if the UI is reachable beyond the household.
- [ ] Delete disabled devices; rotate tokens for lost phones.
- [ ] Back up catalog **and** key ring to offline media.
- [ ] Keep the host OS patched; the app has no remote-update channel by design.

## Reporting a concern

This is a personal project without a security response process. If you publish a fork, document your
own threat model — the LAN-trust assumption above is the single most important thing to review.
