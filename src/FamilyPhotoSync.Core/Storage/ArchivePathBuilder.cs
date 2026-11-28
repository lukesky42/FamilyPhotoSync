using System.Text;

namespace FamilyPhotoSync.Core.Storage;

/// <summary>How subfolders are grouped under the archive root.</summary>
public enum DateFolderLayout
{
    /// <summary><c>{root}/{yyyy}/{MM}/…</c></summary>
    Month = 0,

    /// <summary><c>{root}/{yyyy}/{MM}/{dd}/…</c></summary>
    Day = 1
}

/// <summary>
/// Builds and validates the archive layout:
/// <c>{root}/{yyyy}/{MM}[/{dd}]/{subfolder}/{file}</c>.
/// </summary>
public static class ArchivePathBuilder
{
    public const int MaxSubfolderLength = 200;
    private const int MaxDepth = 8;

    /// <summary>
    /// Relative directory for a capture date, using forward slashes. <paramref name="subfolder"/> may be
    /// empty (folders straight under the month/day) or nested (<c>Family/Luca</c>).
    /// </summary>
    public static string BuildRelativeDirectory(
        DateTime capturedLocal,
        DateFolderLayout layout,
        string? subfolder)
    {
        var builder = new StringBuilder(capturedLocal.ToString("yyyy"));
        builder.Append('/').Append(capturedLocal.ToString("MM"));

        if (layout == DateFolderLayout.Day)
        {
            builder.Append('/').Append(capturedLocal.ToString("dd"));
        }

        if (!string.IsNullOrEmpty(subfolder))
        {
            builder.Append('/').Append(subfolder);
        }

        return builder.ToString();
    }

    /// <summary>
    /// Normalises a device/source subfolder. Returns <c>""</c> for the archive root and
    /// <c>null</c> when the value cannot be used (traversal, invalid characters, too deep).
    /// </summary>
    public static string? NormalizeSubfolder(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        var segments = raw.Trim()
            .Replace('\\', '/')
            .Split('/', StringSplitOptions.RemoveEmptyEntries);

        if (segments.Length > MaxDepth)
        {
            return null;
        }

        var cleaned = new List<string>(segments.Length);

        foreach (var segment in segments)
        {
            var value = new string(segment.Trim()
                .Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)
                .ToArray())
                .Trim()
                .Trim('.');

            if (value.Length == 0 || value is "." or ".." || segment.Contains(':'))
            {
                return null;
            }

            cleaned.Add(value.Length > 96 ? value[..96] : value);
        }

        var result = string.Join('/', cleaned);
        return result.Length > MaxSubfolderLength ? null : result;
    }

    /// <summary>True when the subfolder is a plain (already normalised) relative path.</summary>
    public static bool IsNormalizedSubfolder(string? value) =>
        value is not null && NormalizeSubfolder(value) == value;
}
