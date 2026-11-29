using FamilyPhotoSync.Server.Infrastructure;

namespace FamilyPhotoSync.Tests;

/// <summary>Gallery folder filter helpers (no NAS needed).</summary>
public sealed class ArchiveBrowserFolderTests
{
    [Theory]
    [InlineData("2026/11", "")]
    [InlineData("2026/11/LucaPhone", "LucaPhone")]
    [InlineData("2026/11/28", "")]
    [InlineData("2026/11/28/LucaPhone", "LucaPhone")]
    [InlineData("2026/11/28/Family/Luca", "Family/Luca")]
    public void The_date_prefix_is_stripped_from_the_subfolder(string directory, string expected)
    {
        Assert.Equal(expected, ArchiveBrowser.ExtractSubfolder(directory));
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData("  ", null)]
    [InlineData("(root)", "")]
    [InlineData("(ROOT)", "")]
    [InlineData("LucaPhone", "LucaPhone")]
    [InlineData("/LucaPhone/", "LucaPhone")]
    public void Query_values_map_to_a_folder_filter(string? folder, string? expected)
    {
        Assert.Equal(expected, ArchiveBrowser.NormalizeFolderFilter(folder));
    }

    [Theory]
    [InlineData("LucaPhone", "LucaPhone")]
    [InlineData(" LucaPhone ", "LucaPhone")]
    [InlineData("\\LucaPhone\\", "LucaPhone")]
    [InlineData("2015/12/LucaPhone", "LucaPhone")]
    [InlineData("2015\\12\\LucaPhone", "LucaPhone")]
    [InlineData("2015/12/25/LucaPhone", "LucaPhone")]
    [InlineData("Family/Luca", "Family/Luca")]
    public void Excluded_folders_are_normalised_like_gallery_tokens(string? folder, string expected)
    {
        Assert.Equal(expected, ArchiveBrowser.NormalizeExcludedFolder(folder));
    }
}
