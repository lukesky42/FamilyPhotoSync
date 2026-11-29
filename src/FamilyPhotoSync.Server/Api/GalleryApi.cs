using FamilyPhotoSync.Server.Infrastructure;

namespace FamilyPhotoSync.Server.Api;

/// <summary>
/// Public (anonymous) endpoints used by the gallery: thumbnails and the original file.
/// They only serve files that live inside the archive root.
/// </summary>
public static class GalleryApi
{
    public static IEndpointRouteBuilder MapGalleryApi(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/gallery").AllowAnonymous();

        group.MapGet("/thumb", GetThumbnailAsync);
        group.MapGet("/download", DownloadAsync);

        return app;
    }

    private static async Task<IResult> GetThumbnailAsync(
        string? path,
        IArchiveBrowser browser,
        IThumbnailService thumbnails,
        HttpContext http,
        CancellationToken cancellationToken)
    {
        var fullPath = await browser.ResolveExistingFileAsync(path, cancellationToken);
        if (fullPath is null)
        {
            return Results.NotFound();
        }

        var thumbnail = await thumbnails.GetThumbnailAsync(fullPath, cancellationToken);
        if (thumbnail is null)
        {
            return Results.StatusCode(StatusCodes.Status415UnsupportedMediaType);
        }

        // The ETag is derived from the source size and timestamp, so a browser can keep the image
        // and only re-fetch it when the file behind the path actually changes.
        var etag = "\"" + thumbnail.ETag + "\"";
        http.Response.Headers.ETag = etag;
        http.Response.Headers.CacheControl = "public, max-age=86400";

        if (IsNotModified(http.Request, etag))
        {
            return Results.StatusCode(StatusCodes.Status304NotModified);
        }

        return Results.File(thumbnail.Bytes, "image/jpeg", enableRangeProcessing: false);
    }

    private static bool IsNotModified(HttpRequest request, string etag)
    {
        var values = request.Headers.IfNoneMatch;
        if (values.Count == 0)
        {
            return false;
        }

        foreach (var value in values.ToString().Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (string.Equals(value, etag, StringComparison.Ordinal) || value == "*")
            {
                return true;
            }
        }

        return false;
    }

    private static async Task<IResult> DownloadAsync(
        string? path,
        IArchiveBrowser browser,
        CancellationToken cancellationToken,
        bool inline = false)
    {
        var file = await browser.OpenAsync(path, cancellationToken);
        if (file is null)
        {
            return Results.NotFound();
        }

        return inline
            ? Results.File(file.Content, file.ContentType, enableRangeProcessing: true)
            : Results.File(file.Content, file.ContentType, file.FileName, enableRangeProcessing: true);
    }
}
