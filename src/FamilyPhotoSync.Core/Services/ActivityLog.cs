using FamilyPhotoSync.Core.Data;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace FamilyPhotoSync.Core.Services;

public static class ActivityCategories
{
    public const string Staging = "Staging";
    public const string Android = "Android";
    public const string Nas = "Nas";
    public const string Digest = "Digest";
    public const string System = "System";
}

/// <summary>Writes entries to the <c>IngestLog</c> table shown in the Web Admin UI.</summary>
public interface IActivityLog
{
    Task WriteAsync(string level, string category, string message, string? detail = null, CancellationToken cancellationToken = default);

    Task InfoAsync(string category, string message, string? detail = null, CancellationToken cancellationToken = default);

    Task WarnAsync(string category, string message, string? detail = null, CancellationToken cancellationToken = default);

    Task ErrorAsync(string category, string message, string? detail = null, CancellationToken cancellationToken = default);
}

public sealed class ActivityLog(
    IServiceScopeFactory scopeFactory,
    TimeProvider timeProvider,
    ILogger<ActivityLog> logger) : IActivityLog
{
    public Task InfoAsync(string category, string message, string? detail = null, CancellationToken cancellationToken = default) =>
        WriteAsync("Information", category, message, detail, cancellationToken);

    public Task WarnAsync(string category, string message, string? detail = null, CancellationToken cancellationToken = default) =>
        WriteAsync("Warning", category, message, detail, cancellationToken);

    public Task ErrorAsync(string category, string message, string? detail = null, CancellationToken cancellationToken = default) =>
        WriteAsync("Error", category, message, detail, cancellationToken);

    public async Task WriteAsync(
        string level,
        string category,
        string message,
        string? detail = null,
        CancellationToken cancellationToken = default)
    {
        var logLevel = level switch
        {
            "Error" => LogLevel.Error,
            "Warning" => LogLevel.Warning,
            _ => LogLevel.Information
        };

        logger.Log(logLevel, "[{Category}] {Message} {Detail}", category, message, detail);

        try
        {
            using var scope = scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<FamilyPhotoSyncDbContext>();
            db.IngestLog.Add(new IngestLogEntry
            {
                TimestampUtc = timeProvider.GetUtcNow().UtcDateTime,
                Level = level,
                Category = category,
                Message = Truncate(message, 1000),
                Detail = detail is null ? null : Truncate(detail, 4000)
            });

            await db.SaveChangesAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Logging must never break the ingest pipeline.
            logger.LogWarning(ex, "Unable to persist activity log entry.");
        }
    }

    private static string Truncate(string value, int maxLength) =>
        value.Length <= maxLength ? value : value[..maxLength];
}
