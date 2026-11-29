# Storage pipeline

What happens to a file byte-for-byte, from the phone or a desktop folder to its final name on the
NAS. Implemented in [`AssetStorageService`](../src/FamilyPhotoSync.Core/Storage/AssetStorageService.cs),
[`ArchivePathBuilder`](../src/FamilyPhotoSync.Core/Storage/ArchivePathBuilder.cs),
[`MediaDateResolver`](../src/FamilyPhotoSync.Core/Storage/MediaDateResolver.cs) and
[`NasPath`](../src/FamilyPhotoSync.Core/Storage/NasPath.cs).

## Destination layout

```
{TargetNasRoot}\{yyyy}\{MM}\{TargetSubfolder}\{OriginalFileName}          (AssetStorage:DateFolderLayout = Month, default)
{TargetNasRoot}\{yyyy}\{MM}\{dd}\{TargetSubfolder}\{OriginalFileName}     (AssetStorage:DateFolderLayout = Day)
```

```
\\192.168.1.50\FamilyPhotos\2026\11\LucaPhone\20261128_143210.jpg
\\192.168.1.50\FamilyPhotos\2026\11\Family\Luca\IMG_4821.HEIC
\\192.168.1.50\FamilyPhotos\2026\11\IMG_4821.HEIC            (device with an empty target folder)
```

| Part | Source |
| --- | --- |
| `{TargetNasRoot}` | `NasSmbPolicy` share root (or `NasSmb.LocalMountPath`) for Android uploads; `StagingMapping.TargetNasRoot` for desktop folders |
| `{yyyy}/{MM}` | capture date (see below), **wall clock**, zero padded — one folder per month |
| `{dd}` | only with `AssetStorage:DateFolderLayout = Day` |
| `{TargetSubfolder}` | `AndroidDevice.TargetSubfolder` for uploads; `StagingMapping.TargetSubfolder` for staging, falling back to `TargetDeviceLabel`. Empty = files sit directly in the date folder; nesting such as `Family/Luca` is allowed |
| `{OriginalFileName}` | client file name (upload) or source file name (staging), sanitised |

The name is preserved. Only a collision changes it.

### Layout options

| Setting / field | Default | Effect |
| --- | --- | --- |
| `AssetStorage:DateFolderLayout` | `Month` | `Month` → `{yyyy}/{MM}`; `Day` → the previous `{yyyy}/{MM}/{dd}` layout. Existing folders are never reorganised — changing it only affects new files |
| `AndroidDevice.TargetSubfolder` (UI: **Devices → Edit → Target folder**) | device name at creation | Relative folder under `{yyyy}/{MM}`. Blank/`/` = month root, `Family/Luca` = nested, up to 8 levels and 200 characters. Invalid characters are normalised, and values containing `..`, `:` or an empty segment are rejected in the UI |
| `StagingMapping.TargetSubfolder` (UI: **Mappings → Custom archive folder**) | target label | Optional relative path under the date folder; blank uses the label, and the direct-date-folder option omits it |

For mappings set to `DeleteSource`, `SourceKeepDays` (UI: **Keep source files for at least (days)**)
delays deletion until the file's last-write time is old enough. The runner only deletes files whose
successful ingest is already in its ledger, including files that become old enough on a later pass.

**Delete only** (UI: **Mappings → Delete only**) runs that cleanup on demand and never uploads:
files past the keep window are deleted only when the ledger knows them or their SHA-256 matches a
`SyncedAssets` row for the mapping's label; unverified files are left alone. The action requires
`DeleteSource`, so `KeepSource` mappings keep their sources.

A device that keeps the default `LucaPhone` target therefore stores
`…\2026\11\LucaPhone\<file>`, while a device whose target is cleared stores `…\2026\11\<file>`.
Two devices pointing at the same folder simply share it; duplicate detection is still per label.

## Step-by-step commit

1. **Validate the target root** — must be a UNC path (`\\host\share…`). Mapped drive letters,
   relative roots, `..` segments and a `:` in the host or share are rejected with
   `IngestStatus.InvalidRequest`.
2. **Sanitise the label** — invalid file-name characters and `\`/`/` become `_`, leading/trailing dots
   and spaces are trimmed, maximum 96 characters. Empty → rejected.
3. **Sanitise the file name** — take the leaf after the last `/` or `\` (blocks traversal such as
   `..\..\evil.jpg`), replace invalid/control characters, trim dots, prefix Windows device names
   (`CON`, `NUL`, `COM1`…) with `_`, cap at 180 characters keeping the extension.
4. **Enter the commit lock** — a single in-process semaphore; see
   [architecture.md](./architecture.md#design-decisions).
5. **Stream to staging** — `{TargetNasRoot}\.staging\{guid:N}.tmp`, `FileMode.CreateNew`,
   `FileShare.None`, 128 KB pooled buffer, `IncrementalHash(SHA-256)` fed on the fly, then
   `Flush(flushToDisk: true)`. Nothing is buffered in memory.
6. **Verify the client hash** — when `X-Sha256` was supplied, compare case-insensitively. On mismatch:
   delete the `.tmp`, log a warning, return `HashMismatch` (`422`).
7. **Catalog duplication** — if `SyncedAssets` already contains `(SourceLabel, Sha256Hash)`, delete the
   `.tmp` and return `Duplicate` with the existing relative path.
8. **Resolve the capture date** (see next section) and create
   `{root}\{yyyy}\{MM}[\{dd}][\{subfolder}]`.
9. **Resolve the destination name**:
   - path free → use `{OriginalFileName}`;
   - path exists and its **content hash equals** the uploaded hash → the exact file is already there:
     delete the `.tmp`, **record the missing catalog row** ("Recovered existing file …") and return
     `Duplicate`;
   - path exists with different content → `{stem}_{hash6}{ext}`, then `{stem}_{hash6}-{n}{ext}`
     (`n` = 2…999), each candidate also content-compared before use, then a GUID suffix as a last
     resort. The client is told via `"renamedForCollision": true`.
10. **Atomic commit** — `File.Move(tmp, destination, overwrite: false)` with up to 4 attempts
    (150/300/450 ms) for transient SMB errors.
11. **Record** — insert `SyncedAsset` (hash, names, relative path, full path, size, media kind, capture
    date + source, origin, device/mapping id, `SyncedAtUtc`) and an `IngestLog` row in one
    `SaveChanges`.

The `.tmp` file is deleted in every failure path (`finally`).

### Statuses

| `IngestStatus` | HTTP | Meaning |
| --- | --- | --- |
| `Stored` | 201 | New file committed |
| `Duplicate` | 200 | Same `(label, hash)` known, or identical bytes already at the destination |
| `HashMismatch` | 422 | `X-Sha256` did not match the received bytes |
| `InvalidRequest` | 400 | Target root, label or file name unusable |
| `Failed` | 500 | IO/DB error; `.tmp` removed |

## Capture date resolution

Used only for the date folders (`{yyyy}/{MM}` or `{yyyy}/{MM}/{dd}`). Order:

| Priority | Source | `CaptureDateSource` |
| --- | --- | --- |
| 1 | EXIF `DateTimeOriginal` (stills) | `Exif` |
| 2 | EXIF `DateTimeDigitized` | `Exif` |
| 3 | QuickTime movie-header created / metadata creation date (videos) | `Exif` |
| 4 | Client-provided timestamp (`X-Captured-Utc`, staging file creation time) | `ClientProvided` |
| 5 | File creation time on the filesystem | `FileCreated` |
| 6 | File last-write time | `FileModified` |
| 7 | Service clock (`DateTime.Now`) | `Unknown` |

A candidate is only used when plausible: year ≥ 1990 and not more than one day in the future.
Values are treated as **wall clock** (no time-zone conversion) so a photo taken at 23:50 lands in the
month it was taken, regardless of the NAS or server time zone.

The phone sends `X-Captured-Utc` as `yyyy-MM-dd'T'HH:mm:ss` in its own local time; the server parses
it as a wall-clock value and keeps the digits.

## Media classification

`MediaKind.Photo` unless the extension is one of
`.mp4 .mov .3gp .mkv .avi .m4v .webm` → `MediaKind.Video`.

Staging extensions are filtered by `StagingIngest:AllowedExtensions` (default: jpg, jpeg, png, heic,
heif, dng, raw, mp4, mov, 3gp, mkv, avi, webp). Android uploads are not extension-filtered — the
client is trusted for its own media.

## Path rules

`NasPath` enforces the "UNC only" policy from the spec:

| Input | Result |
| --- | --- |
| `\\192.168.1.50\FamilyPhotos` | ✅ |
| `\\nas\photos\sub\folder` | ✅ |
| `Z:\FamilyPhotos` | ❌ *Mapped drive letters are not allowed…* |
| `FamilyPhotos\2026` | ❌ *The target path must be a UNC path…* |
| `\\nas\photos\..\other` | ❌ relative segment |
| `\\Z:\FamilyPhotos`, `\\nas:445\photos` | ❌ drive letter/port in the host |
| `C:\Photos` | ❌ in production; ✅ only with `AssetStorage:AllowNonUncTargets = true` (Development) |

> A mapping may point at any UNC root, not necessarily under the configured
> `\\Host\ShareName`: containment is not enforced, because a household may archive to a second
> share. Use roots on the same share so the service account can write them.

## Worked examples

| Situation | Result |
| --- | --- |
| `IMG_0001.jpg` (hash `a1…`) uploaded twice | second is `Duplicate`, no new row, no new file |
| `IMG_0002.jpg` uploaded, then different bytes with the same name | `IMG_0002_83481d.jpg`, both rows, `renamedForCollision = true` |
| Same bytes uploaded under a new name (`copy.jpg`) | `Duplicate` (catalog is keyed by label + hash) |
| Same bytes from a *different* label | stored (labels are independent archives) |
| Catalog wiped, same NAS, phones re-run | each file is `Duplicate`, no new bytes on the NAS, and the catalog rows are recreated |
| File with no EXIF and no client date, created 2026‑03‑05 | `2026/03/LucaPhone/…`, `FileCreated` |
| Photo taken 2026‑11‑28 23:50, uploaded 2026‑11‑29 | `2026/11/…` (month layout) or `2026/11/28/…` (`Day` layout) |
| Device target folder cleared to `/` | files land in `2026/11/<file>` next to the device folders |
| Device target folder `Family/Luca` | `2026/11/Family/Luca/<file>` |
| `..\..\evil.jpg` in `X-File-Name` | sanitised to `evil.jpg` inside the device folder |
| Upload interrupted at 60 % | `.tmp` removed by the request; if the process died, swept after 6 h |

## Staging-specific behaviour

| Concern | Behaviour |
| --- | --- |
| Partial copies | files modified within `FileSettleDelaySeconds` are *deferred*, not ingested |
| Re-processing with `KeepSource` | prevented by the ledger fingerprint `(path, size, last-write ms)`, retained 180 days |
| `KeepSource` vs `DeleteSource` | source deleted only after `Stored` **or** `Duplicate` |
| Locked source file | skipped for this pass, retried next poll |
| Per-pass cap | `MaxFilesPerPass` limits processed files per mapping per pass (`0` = unlimited) |
| Invalid mapping | `LastError` set, shown in the UI and the digest; other mappings continue |

## Operational notes

- The `.staging` folder lives in the share root, so large uploads occupy NAS space until the commit.
  Abandoned `*.tmp` files older than 6 hours are deleted by `StagingIngestWorker`.
- The catalog is append-only: the pipeline never deletes or overwrites an archived file. Deleting
  files on the NAS by hand leaves orphan catalog rows.
- `SyncedAssets.FullPath` is unique, which also protects against two labels racing onto the same path.
