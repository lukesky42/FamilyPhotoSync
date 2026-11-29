using System.Security.Cryptography;
using System.Text;
using SkiaSharp;

namespace FamilyPhotoSync.Server.Infrastructure;

/// <summary>A cached JPEG preview plus the validator that changes when the source file changes.</summary>
public sealed record ThumbnailImage(byte[] Bytes, string ETag);

/// <summary>
/// Generates small JPEG previews of archived photos and caches them on the local disk (never on the
/// NAS). Video and unsupported formats are reported as "no thumbnail".
/// </summary>
public interface IThumbnailService
{
    /// <summary>Thumbnail bytes, or <c>null</c> when the file cannot be previewed.</summary>
    Task<ThumbnailImage?> GetThumbnailAsync(string fullPath, CancellationToken cancellationToken = default);
}

public sealed class ThumbnailService(
    AppPaths paths,
    ILogger<ThumbnailService> logger) : IThumbnailService
{
    private const int MaxDimension = 480;
    private const int JpegQuality = 78;

    private static readonly string[] SupportedExtensions =
        [".jpg", ".jpeg", ".png", ".webp", ".bmp", ".gif"];

    private static readonly SemaphoreSlim Gate = new(2, 2);

    public async Task<ThumbnailImage?> GetThumbnailAsync(string fullPath, CancellationToken cancellationToken = default)
    {
        if (!SupportedExtensions.Contains(Path.GetExtension(fullPath), StringComparer.OrdinalIgnoreCase))
        {
            return null;
        }

        var key = CacheKey(fullPath);
        if (key is null)
        {
            return null;
        }

        var cacheDirectory = Path.Combine(paths.DataDirectory, "thumbnails");
        var cachePath = Path.Combine(cacheDirectory, key + ".jpg");

        // A file that cannot be decoded is remembered too: re-attempting it on every page view
        // would read the same bytes from the NAS again and again.
        var missPath = Path.Combine(cacheDirectory, key + ".none");

        var cached = await TryReadAsync(cachePath, key, cancellationToken).ConfigureAwait(false);
        if (cached is not null)
        {
            return cached;
        }

        if (File.Exists(missPath))
        {
            return null;
        }

        await Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            cached = await TryReadAsync(cachePath, key, cancellationToken).ConfigureAwait(false);
            if (cached is not null)
            {
                return cached;
            }

            if (File.Exists(missPath))
            {
                return null;
            }

            var bytes = await Task.Run(() => Render(fullPath), cancellationToken).ConfigureAwait(false);
            Directory.CreateDirectory(cacheDirectory);

            if (bytes is null)
            {
                await File.WriteAllBytesAsync(missPath, [], cancellationToken).ConfigureAwait(false);
                return null;
            }

            var tempPath = cachePath + ".tmp";
            await File.WriteAllBytesAsync(tempPath, bytes, cancellationToken).ConfigureAwait(false);
            File.Move(tempPath, cachePath, overwrite: true);

            return new ThumbnailImage(bytes, key);
        }
        finally
        {
            Gate.Release();
        }
    }

    private static async Task<ThumbnailImage?> TryReadAsync(string cachePath, string key, CancellationToken cancellationToken)
    {
        if (!File.Exists(cachePath))
        {
            return null;
        }

        try
        {
            return new ThumbnailImage(await File.ReadAllBytesAsync(cachePath, cancellationToken).ConfigureAwait(false), key);
        }
        catch (IOException)
        {
            // Regenerate below.
            return null;
        }
    }

    private byte[]? Render(string fullPath)
    {
        try
        {
            using var codec = SKCodec.Create(fullPath);
            if (codec is null)
            {
                // HEIC/RAW and corrupt files land here: nothing a browser could show either.
                logger.LogDebug("No image codec for {Path}.", fullPath);
                return null;
            }

            var source = codec.Info;
            if (source.Width <= 0 || source.Height <= 0)
            {
                return null;
            }

            using var bitmap = Decode(codec, source);
            if (bitmap is null)
            {
                logger.LogWarning(
                    "The preview of {Path} ({Width}x{Height}) could not be decoded.",
                    fullPath,
                    source.Width,
                    source.Height);
                return null;
            }

            using var oriented = ResizeOriented(bitmap, codec.EncodedOrigin, MaxDimension);
            if (oriented is null)
            {
                return null;
            }

            using var image = SKImage.FromBitmap(oriented);
            using var data = image.Encode(SKEncodedImageFormat.Jpeg, JpegQuality);

            return data?.ToArray();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Corrupt or unsupported file (HEIC/RAW need extra codecs).
            logger.LogDebug(ex, "Cannot render a thumbnail for {Path}.", fullPath);
            return null;
        }
    }

    /// <summary>
    /// Decodes at a size the codec supports. Skia only accepts dimensions reachable from
    /// <see cref="SKCodec.GetScaledDimensions"/> — asking for an arbitrary size makes
    /// <see cref="SKBitmap.Decode(SKCodec, SKImageInfo)"/> return <c>null</c> (which used to turn
    /// every phone photo into a 415). Large codecs are decoded as "1/2, 1/4, …" and resized after.
    /// </summary>
    private static SKBitmap? Decode(SKCodec codec, SKImageInfo source)
    {
        var longest = Math.Max(source.Width, source.Height);

        if (longest > MaxDimension)
        {
            var scaled = codec.GetScaledDimensions((float)MaxDimension / longest);
            if (scaled.Width > 0 && scaled.Height > 0)
            {
                var bitmap = SKBitmap.Decode(
                    codec,
                    new SKImageInfo(scaled.Width, scaled.Height, SKColorType.Rgba8888, SKAlphaType.Premul));
                if (bitmap is not null)
                {
                    return bitmap;
                }
            }
        }

        // PNG/WebP/… report no useful scaled size; they are also small enough to decode whole.
        return SKBitmap.Decode(codec);
    }

    /// <summary>Applies the EXIF orientation and scales the image down to fit <paramref name="maxDimension"/>.</summary>
    private static SKBitmap? ResizeOriented(SKBitmap source, SKEncodedOrigin origin, int maxDimension)
    {
        var swap = origin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop
            or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;

        var orientedWidth = swap ? source.Height : source.Width;
        var orientedHeight = swap ? source.Width : source.Height;
        if (orientedWidth <= 0 || orientedHeight <= 0)
        {
            return null;
        }

        var scale = Math.Min((float)maxDimension / orientedWidth, (float)maxDimension / orientedHeight);
        scale = Math.Min(scale, 1f);

        var width = Math.Max(1, (int)Math.Round(orientedWidth * scale));
        var height = Math.Max(1, (int)Math.Round(orientedHeight * scale));

        var result = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul));
        using var canvas = new SKCanvas(result);
        canvas.Clear(SKColors.Black);

        canvas.Translate(width / 2f, height / 2f);
        canvas.Scale(scale, scale);

        switch (origin)
        {
            case SKEncodedOrigin.TopRight:
                canvas.Scale(-1, 1);
                break;
            case SKEncodedOrigin.BottomRight:
                canvas.RotateDegrees(180);
                break;
            case SKEncodedOrigin.BottomLeft:
                canvas.Scale(1, -1);
                break;
            case SKEncodedOrigin.LeftTop:
                canvas.RotateDegrees(90);
                canvas.Scale(1, -1);
                break;
            case SKEncodedOrigin.RightTop:
                canvas.RotateDegrees(90);
                break;
            case SKEncodedOrigin.RightBottom:
                canvas.RotateDegrees(-90);
                canvas.Scale(1, -1);
                break;
            case SKEncodedOrigin.LeftBottom:
                canvas.RotateDegrees(-90);
                break;
        }

        canvas.Translate(-source.Width / 2f, -source.Height / 2f);
        canvas.DrawBitmap(source, 0, 0, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
        canvas.Flush();

        return result;
    }

    private static string? CacheKey(string fullPath)
    {
        try
        {
            var info = new FileInfo(fullPath);
            var stamp = $"{info.FullName}|{info.Length}|{info.LastWriteTimeUtc.Ticks}";
            return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(stamp)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The file vanished between the path check and the cache lookup.
            return null;
        }
    }
}
