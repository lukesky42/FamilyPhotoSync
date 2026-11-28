using System.Text.RegularExpressions;

namespace FamilyPhotoSync.Core.Storage;

/// <summary>
/// Validation helpers for NAS paths. Mapped drive letters are forbidden: every target
/// must be a UNC path (<c>\\Host\Share\...</c>) per spec §3.1.
/// </summary>
public static partial class NasPath
{
    public static string BuildShareRoot(string host, string shareName)
    {
        var cleanHost = (host ?? string.Empty).Trim().Trim('\\');
        var cleanShare = (shareName ?? string.Empty).Trim().Trim('\\');
        return $@"\\{cleanHost}\{cleanShare}";
    }

    public static bool IsUncPath(string? path, bool allowLocalPaths = false)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        var trimmed = path.Trim();
        if (trimmed.StartsWith(@"\\", StringComparison.Ordinal))
        {
            return true;
        }

        return allowLocalPaths && Path.IsPathFullyQualified(trimmed);
    }

    /// <summary>
    /// Returns <c>null</c> when <paramref name="path"/> is an acceptable target root,
    /// otherwise a human readable reason.
    /// </summary>
    public static string? GetValidationError(string? path, bool allowLocalPaths = false)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return "The target path is empty.";
        }

        var trimmed = path.Trim();
        var isUnc = trimmed.StartsWith(@"\\", StringComparison.Ordinal);

        if (!isUnc)
        {
            if (allowLocalPaths && Path.IsPathFullyQualified(trimmed))
            {
                return null;
            }

            return DriveLetterPattern().IsMatch(trimmed)
                ? "Mapped drive letters are not allowed. Use a UNC path such as \\\\192.168.1.50\\FamilyPhotos."
                : "The target path must be a UNC path such as \\\\192.168.1.50\\FamilyPhotos.";
        }

        var segments = trimmed.TrimStart('\\')
            .Split('\\', StringSplitOptions.RemoveEmptyEntries);

        if (segments.Length < 2)
        {
            return "A UNC path must contain a host and a share name.";
        }

        if (segments.Any(s => s is "." or ".."))
        {
            return "The target path must not contain relative segments.";
        }

        if (segments[0].Contains(':'))
        {
            return "The NAS host must be an IP address or hostname — a drive letter or port cannot appear in a UNC path.";
        }

        if (segments[1].Contains(':'))
        {
            return "The share name is not valid.";
        }

        return null;
    }

    /// <summary>True when <paramref name="path"/> is the share root or below it.</summary>
    public static bool IsUnderShare(string path, string shareRoot)
    {
        if (string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(shareRoot))
        {
            return false;
        }

        var normalizedRoot = shareRoot.TrimEnd('\\') + @"\";
        var normalizedPath = path.TrimEnd('\\') + @"\";
        return normalizedPath.StartsWith(normalizedRoot, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Converts a native path into the forward-slash form stored in the catalog.</summary>
    public static string ToRelativeSlashPath(string path) => path.Replace('\\', '/').TrimStart('/');

    [GeneratedRegex(@"^[A-Za-z]:")]
    private static partial Regex DriveLetterPattern();
}
