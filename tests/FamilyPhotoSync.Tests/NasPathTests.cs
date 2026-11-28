using FamilyPhotoSync.Core.Storage;

namespace FamilyPhotoSync.Tests;

public sealed class NasPathTests
{
    [Theory]
    [InlineData(@"\\192.168.1.50\FamilyPhotos")]
    [InlineData(@"\\nas\photos\sub")]
    [InlineData(@"\\192.168.1.50\FamilyPhotos\2026\11\28")]
    public void Unc_paths_are_accepted(string path)
    {
        Assert.Null(NasPath.GetValidationError(path));
    }

    [Fact]
    public void Mapped_drive_letters_are_rejected()
    {
        var error = NasPath.GetValidationError(@"Z:\FamilyPhotos");

        Assert.NotNull(error);
        Assert.Contains("UNC", error);
    }

    [Theory]
    [InlineData("FamilyPhotos")]
    [InlineData(@"..\photos")]
    [InlineData("")]
    [InlineData(null)]
    public void Non_unc_paths_are_rejected(string? path)
    {
        Assert.NotNull(NasPath.GetValidationError(path));
    }

    [Fact]
    public void Relative_segments_are_rejected()
    {
        Assert.NotNull(NasPath.GetValidationError(@"\\nas\photos\..\other"));
    }

    [Theory]
    [InlineData(@"\\Z:\FamilyPhotos")]
    [InlineData(@"\\nas:445\photos")]
    public void Host_containing_a_drive_letter_or_port_is_rejected(string path)
    {
        Assert.NotNull(NasPath.GetValidationError(path));
    }

    [Fact]
    public void Local_paths_are_allowed_only_for_development()
    {
        var local = Path.Combine(Path.GetTempPath(), "fps-local-root");

        Assert.NotNull(NasPath.GetValidationError(local));
        Assert.Null(NasPath.GetValidationError(local, allowLocalPaths: true));
    }

    [Theory]
    [InlineData(@"\\nas\photos", @"\\nas\photos\2026", true)]
    [InlineData(@"\\nas\photos", @"\\NAS\PHOTOS\2026\11", true)]
    [InlineData(@"\\nas\photos", @"\\nas\photos2\2026", false)]
    [InlineData(@"\\nas\photos", @"\\nas\other\2026", false)]
    public void Share_containment_is_case_insensitive(string shareRoot, string candidate, bool expected)
    {
        Assert.Equal(expected, NasPath.IsUnderShare(candidate, shareRoot));
    }

    [Fact]
    public void Share_root_is_built_from_host_and_share()
    {
        Assert.Equal(@"\\192.168.1.50\FamilyPhotos", NasPath.BuildShareRoot("192.168.1.50", "FamilyPhotos"));
        Assert.Equal(@"\\nas\photos", NasPath.BuildShareRoot(@"\\nas\", @"\photos\"));
    }

    [Theory]
    [InlineData("photo.jpg", ".jpg", true)]
    [InlineData("PHOTO.JPG", ".jpg", true)]
    [InlineData("photo.jpg", "jpg", true)]
    [InlineData("clip.mp4", ".jpg", false)]
    public void Allowed_extension_matching_ignores_case_and_dots(string fileName, string allowed, bool expected)
    {
        Assert.Equal(expected, MediaFileTypes.IsAllowed(fileName, [allowed]));
    }

    [Theory]
    [InlineData("clip.mp4", FamilyPhotoSync.Core.Data.MediaKind.Video)]
    [InlineData("clip.MOV", FamilyPhotoSync.Core.Data.MediaKind.Video)]
    [InlineData("photo.heic", FamilyPhotoSync.Core.Data.MediaKind.Photo)]
    [InlineData("photo.jpg", FamilyPhotoSync.Core.Data.MediaKind.Photo)]
    public void Media_kind_follows_the_extension(string fileName, FamilyPhotoSync.Core.Data.MediaKind expected)
    {
        Assert.Equal(expected, MediaFileTypes.Classify(fileName));
    }
}
