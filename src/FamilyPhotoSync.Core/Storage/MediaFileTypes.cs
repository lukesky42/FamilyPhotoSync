using FamilyPhotoSync.Core.Data;

namespace FamilyPhotoSync.Core.Storage;

/// <summary>Extension classification for ingested media.</summary>
public static class MediaFileTypes
{
    private static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".mov", ".3gp", ".mkv", ".avi", ".m4v", ".webm"
    };

    private static readonly HashSet<string> PhotoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".heic", ".heif", ".dng", ".raw", ".webp", ".gif", ".bmp", ".tif", ".tiff", ".cr2", ".nef", ".arw"
    };

    public static MediaKind Classify(string fileNameOrExtension) =>
        VideoExtensions.Contains(Normalize(fileNameOrExtension)) ? MediaKind.Video : MediaKind.Photo;

    public static bool IsKnownMedia(string fileNameOrExtension)
    {
        var ext = Normalize(fileNameOrExtension);
        return VideoExtensions.Contains(ext) || PhotoExtensions.Contains(ext);
    }

    public static bool IsAllowed(string fileName, IEnumerable<string> allowedExtensions)
    {
        var ext = Normalize(fileName);
        foreach (var allowed in allowedExtensions)
        {
            if (string.Equals(Normalize(allowed), ext, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static string Normalize(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var trimmed = value.Trim();

        // Accept either a raw extension or a full file name.
        var candidate = trimmed.IndexOf('.') > 0
            ? Path.GetExtension(trimmed)
            : trimmed;

        if (!candidate.StartsWith('.'))
        {
            candidate = "." + candidate;
        }

        return candidate.ToLowerInvariant();
    }
}
