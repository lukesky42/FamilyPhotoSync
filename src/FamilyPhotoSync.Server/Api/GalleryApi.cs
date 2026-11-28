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
        CancellationToken cancellationToken)
    {
        var fullPath = await browser.ResolveExistingFileAsync(path, cancellationToken);
        if (fullPath is null)
        {
            return Results.NotFound();
        }

        var bytes = await thumbnails.GetThumbnailAsync(fullPath, cancellationToken);
        if (bytes is null)
        {
            return Results.StatusCode(StatusCodes.Status415UnsupportedMediaType);
        }

        return Results.File(bytes, "image/jpeg", enableRangeProcessing: false);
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
