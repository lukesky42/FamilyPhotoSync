using FamilyPhotoSync.Core.Data;
using MetadataExtractor;
using MetadataExtractor.Formats.Exif;
using MetadataExtractor.Formats.QuickTime;
using Microsoft.Extensions.Logging;

namespace FamilyPhotoSync.Core.Storage;

public readonly record struct CaptureDateResult(DateTime LocalDate, CaptureDateSource Source);

public interface IMediaDateResolver
{
    /// <summary>
    /// Resolves the date used for the <c>{YYYY}/{MM}/{DD}</c> folder layout:
    /// EXIF <c>DateTimeOriginal</c> first, then the caller supplied fallback,
    /// then the file creation / modification timestamps (spec §3.2).
    /// </summary>
    CaptureDateResult Resolve(string filePath, DateTime? fallbackLocalDate);
}

public sealed class MediaDateResolver(ILogger<MediaDateResolver> logger) : IMediaDateResolver
{
    private static readonly DateTime MinimumPlausibleDate = new(1990, 1, 1);

    public CaptureDateResult Resolve(string filePath, DateTime? fallbackLocalDate)
    {
        var exifDate = TryReadEmbeddedDate(filePath);
        if (exifDate is { } fromMetadata && IsPlausible(fromMetadata))
        {
            return new CaptureDateResult(DateTime.SpecifyKind(fromMetadata, DateTimeKind.Unspecified), CaptureDateSource.Exif);
        }

        if (fallbackLocalDate is { } fallback && IsPlausible(fallback))
        {
            return new CaptureDateResult(DateTime.SpecifyKind(fallback, DateTimeKind.Unspecified), CaptureDateSource.ClientProvided);
        }

        try
        {
            var created = File.GetCreationTime(filePath);
            var modified = File.GetLastWriteTime(filePath);

            if (IsPlausible(created))
            {
                return new CaptureDateResult(created, CaptureDateSource.FileCreated);
            }

            if (IsPlausible(modified))
            {
                return new CaptureDateResult(modified, CaptureDateSource.FileModified);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogDebug(ex, "Unable to read file timestamps for {File}", filePath);
        }

        return new CaptureDateResult(DateTime.Now, CaptureDateSource.Unknown);
    }

    private DateTime? TryReadEmbeddedDate(string filePath)
    {
        try
        {
            var directories = ImageMetadataReader.ReadMetadata(filePath);

            foreach (var directory in directories)
            {
                if (directory is ExifDirectoryBase && directory.TryGetDateTime(ExifDirectoryBase.TagDateTimeOriginal, out var original))
                {
                    return original;
                }
            }

            foreach (var directory in directories)
            {
                if (directory is ExifDirectoryBase && directory.TryGetDateTime(ExifDirectoryBase.TagDateTimeDigitized, out var digitized))
                {
                    return digitized;
                }
            }

            foreach (var directory in directories)
            {
                if (directory is QuickTimeMovieHeaderDirectory &&
                    directory.TryGetDateTime(QuickTimeMovieHeaderDirectory.TagCreated, out var created))
                {
                    return created;
                }
            }

            foreach (var directory in directories)
            {
                if (directory is QuickTimeMetadataHeaderDirectory &&
                    directory.TryGetDateTime(QuickTimeMetadataHeaderDirectory.TagCreationDate, out var metadataCreated))
                {
                    return metadataCreated;
                }
            }
        }
        catch (ImageProcessingException ex)
        {
            logger.LogDebug(ex, "No readable metadata in {File}", filePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogDebug(ex, "Unable to read metadata for {File}", filePath);
        }

        return null;
    }

    private static bool IsPlausible(DateTime value) =>
        value.Year >= MinimumPlausibleDate.Year && value <= DateTime.Now.AddDays(1);
}
