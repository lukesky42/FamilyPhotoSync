namespace FamilyPhotoSync.Server.Infrastructure;

/// <summary>Filter button for the gallery: "Root" or a target subfolder such as <c>LucaPhone</c>.</summary>
public sealed record GalleryFolderOption(string Token, string Label)
{
    /// <summary>
    /// Builds the filter options (root first) from the distinct subfolder values of an archive scan,
    /// where the empty string represents files directly under the date folders.
    /// </summary>
    public static IReadOnlyList<GalleryFolderOption> From(IEnumerable<string> subfolders) =>
        subfolders
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(f => f.Length == 0 ? " " : f, StringComparer.OrdinalIgnoreCase)
            .Select(f => f.Length == 0
                ? new GalleryFolderOption(ArchiveBrowser.RootFolderToken, "Root")
                : new GalleryFolderOption(f, f))
            .ToList();
}
