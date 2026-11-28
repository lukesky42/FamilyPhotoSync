using System.Security.Cryptography;
using System.Text;
using FamilyPhotoSync.Core.Data;
using FamilyPhotoSync.Core.Storage;
using Microsoft.EntityFrameworkCore;

namespace FamilyPhotoSync.Tests;

public sealed class AssetStorageServiceTests
{
    private static readonly DateTime FallbackDate = new(2026, 11, 28, 14, 32, 10, DateTimeKind.Unspecified);

    [Fact]
    public async Task Stores_file_under_capture_date_and_label()
    {
        using var env = TestEnvironment.Create();

        var result = await env.Storage.IngestAsync(new IngestRequest
        {
            Content = env.Content("holiday-photo"),
            SourceLabel = "LucaPhone",
            TargetNasRoot = env.NasRoot,
            FileName = "20261128_143210.jpg",
            CapturedDateFallback = FallbackDate,
            Origin = IngestOrigin.AndroidUpload
        });

        Assert.Equal(IngestStatus.Stored, result.Status);
        Assert.Equal("2026/11/LucaPhone/20261128_143210.jpg", result.RelativePath);
        Assert.True(File.Exists(Path.Combine(env.NasRoot, "2026", "11", "LucaPhone", "20261128_143210.jpg")));

        using var db = env.CreateDbContext();
        var asset = await db.SyncedAssets.SingleAsync();
        Assert.Equal("LucaPhone", asset.SourceLabel);
        Assert.Equal(MediaKind.Photo, asset.MediaKind);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("holiday-photo"))), asset.Sha256Hash);
    }

    [Fact]
    public async Task Second_upload_of_same_bytes_is_a_duplicate()
    {
        using var env = TestEnvironment.Create();

        IngestRequest NewRequest() => new()
        {
            Content = env.Content("same-bytes"),
            SourceLabel = "LucaPhone",
            TargetNasRoot = env.NasRoot,
            FileName = "IMG_0001.jpg",
            CapturedDateFallback = FallbackDate
        };

        var first = await env.Storage.IngestAsync(NewRequest());
        var second = await env.Storage.IngestAsync(NewRequest());

        Assert.Equal(IngestStatus.Stored, first.Status);
        Assert.Equal(IngestStatus.Duplicate, second.Status);
        Assert.Equal(first.RelativePath, second.RelativePath);

        using var db = env.CreateDbContext();
        Assert.Equal(1, await db.SyncedAssets.CountAsync());
    }

    [Fact]
    public async Task Different_content_with_same_name_is_renamed_with_short_hash()
    {
        using var env = TestEnvironment.Create();

        var first = await env.Storage.IngestAsync(new IngestRequest
        {
            Content = env.Content("original"),
            SourceLabel = "LucaPhone",
            TargetNasRoot = env.NasRoot,
            FileName = "IMG_0002.jpg",
            CapturedDateFallback = FallbackDate
        });

        var second = await env.Storage.IngestAsync(new IngestRequest
        {
            Content = env.Content("different"),
            SourceLabel = "LucaPhone",
            TargetNasRoot = env.NasRoot,
            FileName = "IMG_0002.jpg",
            CapturedDateFallback = FallbackDate
        });

        Assert.Equal(IngestStatus.Stored, second.Status);
        Assert.True(second.RenamedForCollision);
        Assert.Equal($"IMG_0002_{second.Sha256![..6]}.jpg", second.StoredFileName);
        Assert.NotEqual(first.RelativePath, second.RelativePath);
        Assert.Equal(2, Directory.GetFiles(Path.Combine(env.NasRoot, "2026", "11", "LucaPhone")).Length);
    }

    [Fact]
    public async Task Hash_mismatch_rejects_the_upload_and_leaves_no_staging_file()
    {
        using var env = TestEnvironment.Create();

        var result = await env.Storage.IngestAsync(new IngestRequest
        {
            Content = env.Content("tampered"),
            SourceLabel = "LucaPhone",
            TargetNasRoot = env.NasRoot,
            FileName = "IMG_0003.jpg",
            ExpectedSha256 = new string('a', 64),
            CapturedDateFallback = FallbackDate
        });

        Assert.Equal(IngestStatus.HashMismatch, result.Status);
        Assert.Empty(Directory.GetFiles(Path.Combine(env.NasRoot, ".staging")));

        using var db = env.CreateDbContext();
        Assert.Equal(0, await db.SyncedAssets.CountAsync());
    }

    [Fact]
    public async Task Accepts_upload_when_expected_hash_matches()
    {
        using var env = TestEnvironment.Create();
        var bytes = Encoding.UTF8.GetBytes("verified-bytes");

        var result = await env.Storage.IngestAsync(new IngestRequest
        {
            Content = new MemoryStream(bytes),
            SourceLabel = "Realme-1",
            TargetNasRoot = env.NasRoot,
            FileName = "clip.mp4",
            ExpectedSha256 = Convert.ToHexStringLower(SHA256.HashData(bytes)),
            CapturedDateFallback = FallbackDate
        });

        Assert.Equal(IngestStatus.Stored, result.Status);

        using var db = env.CreateDbContext();
        var asset = await db.SyncedAssets.SingleAsync();
        Assert.Equal(MediaKind.Video, asset.MediaKind);
    }

    [Fact]
    public async Task Path_traversal_in_file_name_is_neutralised()
    {
        using var env = TestEnvironment.Create();

        var result = await env.Storage.IngestAsync(new IngestRequest
        {
            Content = env.Content("traversal"),
            SourceLabel = "LucaPhone",
            TargetNasRoot = env.NasRoot,
            FileName = "..\\..\\evil.jpg",
            CapturedDateFallback = FallbackDate
        });

        Assert.Equal(IngestStatus.Stored, result.Status);
        Assert.Equal("2026/11/LucaPhone/evil.jpg", result.RelativePath);
        Assert.False(File.Exists(Path.Combine(env.NasRoot, "evil.jpg")));
    }

    [Fact]
    public async Task Reupload_after_a_catalog_reset_recovers_the_rows_without_copying_files()
    {
        using var first = TestEnvironment.Create();
        var nasRoot = first.NasRoot;

        IngestRequest Request(TestEnvironment env, string content, string name) => new()
        {
            Content = env.Content(content),
            SourceLabel = "LucaPhone",
            TargetNasRoot = nasRoot,
            FileName = name,
            CapturedDateFallback = FallbackDate
        };

        // Two files that collide on the name: the second is stored as IMG_1_<hash6>.jpg.
        await first.Storage.IngestAsync(Request(first, "first-photo", "IMG_1.jpg"));
        var collision = await first.Storage.IngestAsync(Request(first, "second-photo", "IMG_1.jpg"));
        Assert.True(collision.RenamedForCollision);

        var filesAfterIngest = Directory.GetFiles(Path.Combine(nasRoot, "2026", "11", "LucaPhone")).Length;
        Assert.Equal(2, filesAfterIngest);

        // A wiped catalog: fresh database, same NAS folder (the phone is re-onboarded and re-uploads).
        using var second = TestEnvironment.Create(nasRootOverride: nasRoot);

        var recovered1 = await second.Storage.IngestAsync(Request(second, "first-photo", "IMG_1.jpg"));
        var recovered2 = await second.Storage.IngestAsync(Request(second, "second-photo", "IMG_1.jpg"));

        Assert.Equal(IngestStatus.Duplicate, recovered1.Status);
        Assert.Equal(IngestStatus.Duplicate, recovered2.Status);
        Assert.Equal(collision.RelativePath, recovered2.RelativePath);

        // No extra bytes on the NAS, but the catalog is whole again.
        Assert.Equal(filesAfterIngest, Directory.GetFiles(Path.Combine(nasRoot, "2026", "11", "LucaPhone")).Length);

        using var db = second.CreateDbContext();
        Assert.Equal(2, await db.SyncedAssets.CountAsync());
        Assert.Equal(2, db.SyncedAssets.Select(a => a.FullPath).Distinct().Count());
    }

    [Fact]
    public async Task Day_layout_and_custom_subfolders_are_honoured()
    {
        using var dayLayout = TestEnvironment.Create(layout: DateFolderLayout.Day);

        var dated = await dayLayout.Storage.IngestAsync(new IngestRequest
        {
            Content = dayLayout.Content("day-layout"),
            SourceLabel = "LucaPhone",
            TargetNasRoot = dayLayout.NasRoot,
            FileName = "IMG_1000.jpg",
            CapturedDateFallback = FallbackDate
        });

        Assert.Equal("2026/11/28/LucaPhone/IMG_1000.jpg", dated.RelativePath);

        using var custom = TestEnvironment.Create();

        var nested = await custom.Storage.IngestAsync(new IngestRequest
        {
            Content = custom.Content("nested"),
            SourceLabel = "LucaPhone",
            TargetSubfolder = "Family/Luca",
            TargetNasRoot = custom.NasRoot,
            FileName = "IMG_1001.jpg",
            CapturedDateFallback = FallbackDate
        });

        Assert.Equal("2026/11/Family/Luca/IMG_1001.jpg", nested.RelativePath);

        // Empty subfolder = files straight into the month folder.
        var root = await custom.Storage.IngestAsync(new IngestRequest
        {
            Content = custom.Content("root"),
            SourceLabel = "LucaPhone",
            TargetSubfolder = string.Empty,
            TargetNasRoot = custom.NasRoot,
            FileName = "IMG_1002.jpg",
            CapturedDateFallback = FallbackDate
        });

        Assert.Equal("2026/11/IMG_1002.jpg", root.RelativePath);
        Assert.True(File.Exists(Path.Combine(custom.NasRoot, "2026", "11", "IMG_1002.jpg")));
    }

    [Theory]
    [InlineData("..")]
    [InlineData("../escape")]
    [InlineData("C:\\Windows")]
    [InlineData("a/../../b")]
    public async Task Traversal_in_the_target_subfolder_is_rejected(string subfolder)
    {
        using var env = TestEnvironment.Create();

        var result = await env.Storage.IngestAsync(new IngestRequest
        {
            Content = env.Content("escape"),
            SourceLabel = "LucaPhone",
            TargetSubfolder = subfolder,
            TargetNasRoot = env.NasRoot,
            FileName = "IMG_1003.jpg",
            CapturedDateFallback = FallbackDate
        });

        Assert.Equal(IngestStatus.InvalidRequest, result.Status);
    }

    [Fact]
    public async Task Mapped_drive_target_is_rejected()
    {
        using var env = TestEnvironment.Create(allowLocalPaths: false);

        var result = await env.Storage.IngestAsync(new IngestRequest
        {
            Content = env.Content("mapped"),
            SourceLabel = "LucaPhone",
            TargetNasRoot = @"Z:\FamilyPhotos",
            FileName = "IMG_0004.jpg"
        });

        Assert.Equal(IngestStatus.InvalidRequest, result.Status);
        Assert.Contains("UNC", result.Message);
    }

    [Fact]
    public async Task Label_is_sanitised_for_invalid_path_characters()
    {
        using var env = TestEnvironment.Create();

        var result = await env.Storage.IngestAsync(new IngestRequest
        {
            Content = env.Content("label"),
            SourceLabel = "Luca/Phone",
            TargetNasRoot = env.NasRoot,
            FileName = "IMG_0005.jpg",
            CapturedDateFallback = FallbackDate
        });

        Assert.Equal(IngestStatus.Stored, result.Status);
        Assert.Equal("2026/11/Luca_Phone/IMG_0005.jpg", result.RelativePath);
    }
}

