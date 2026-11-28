using System.Security.Cryptography;
using System.Text;
using SkiaSharp;

namespace FamilyPhotoSync.Server.Infrastructure;

/// <summary>
/// Generates small JPEG previews of archived photos and caches them on the local disk (never on the
/// NAS). Video and unsupported formats are reported as "no thumbnail".
/// </summary>
public interface IThumbnailService
{
    /// <summary>Thumbnail bytes, or <c>null</c> when the file cannot be previewed.</summary>
    Task<byte[]?> GetThumbnailAsync(string fullPath, CancellationToken cancellationToken = default);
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

    public async Task<byte[]?> GetThumbnailAsync(string fullPath, CancellationToken cancellationToken = default)
    {
        if (!SupportedExtensions.Contains(Path.GetExtension(fullPath), StringComparer.OrdinalIgnoreCase))
        {
            return null;
        }

        var cacheDirectory = Path.Combine(paths.DataDirectory, "thumbnails");
        var cachePath = Path.Combine(cacheDirectory, CacheKey(fullPath) + ".jpg");

        if (File.Exists(cachePath))
        {
            try
            {
                return await File.ReadAllBytesAsync(cachePath, cancellationToken).ConfigureAwait(false);
            }
            catch (IOException)
            {
                // Regenerate below.
            }
        }

        await Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (File.Exists(cachePath))
            {
                return await File.ReadAllBytesAsync(cachePath, cancellationToken).ConfigureAwait(false);
            }

            var bytes = await Task.Run(() => Render(fullPath), cancellationToken).ConfigureAwait(false);
            if (bytes is null)
            {
                return null;
            }

            Directory.CreateDirectory(cacheDirectory);
            var tempPath = cachePath + ".tmp";
            await File.WriteAllBytesAsync(tempPath, bytes, cancellationToken).ConfigureAwait(false);
            File.Move(tempPath, cachePath, overwrite: true);

            return bytes;
        }
        finally
        {
            Gate.Release();
        }
    }

    private byte[]? Render(string fullPath)
    {
        try
        {
            using var codec = SKCodec.Create(fullPath);
            if (codec is null)
            {
                return null;
            }

            var source = codec.Info;
            if (source.Width <= 0 || source.Height <= 0)
            {
                return null;
            }

            var scale = Math.Min((float)MaxDimension / source.Width, (float)MaxDimension / source.Height);
            var width = scale >= 1f ? source.Width : Math.Max(1, (int)(source.Width * scale));
            var height = scale >= 1f ? source.Height : Math.Max(1, (int)(source.Height * scale));

            var targetInfo = new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul);
            using var bitmap = SKBitmap.Decode(codec, targetInfo);
            if (bitmap is null)
            {
                return null;
            }

            using var oriented = ApplyOrigin(bitmap, codec.EncodedOrigin);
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

    /// <summary>Honours the EXIF orientation so portrait photos are not shown sideways.</summary>
    private static SKBitmap ApplyOrigin(SKBitmap source, SKEncodedOrigin origin)
    {
        var swap = origin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop
            or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;

        var width = swap ? source.Height : source.Width;
        var height = swap ? source.Width : source.Height;

        var result = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul));
        using var canvas = new SKCanvas(result);
        canvas.Clear(SKColors.Black);

        canvas.Translate(width / 2f, height / 2f);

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
        canvas.DrawBitmap(source, 0, 0, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None));
        canvas.Flush();

        return result;
    }

    private static string CacheKey(string fullPath)
    {
        var info = new FileInfo(fullPath);
        var stamp = $"{info.FullName}|{info.Length}|{info.LastWriteTimeUtc.Ticks}";
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(stamp)));
    }
}
