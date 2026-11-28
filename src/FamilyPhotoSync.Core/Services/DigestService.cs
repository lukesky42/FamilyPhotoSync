using System.Net;
using System.Text;
using FamilyPhotoSync.Core.Data;
using FamilyPhotoSync.Core.Email;
using FamilyPhotoSync.Core.Options;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FamilyPhotoSync.Core.Services;

public sealed record DigestGroup(string Label, int Count, long Bytes);

public sealed record DigestData(
    DateTime SinceUtc,
    DateTime GeneratedUtc,
    int TotalAssets,
    long TotalBytes,
    IReadOnlyList<DigestGroup> Groups,
    IReadOnlyList<SyncedAsset> RecentAssets,
    IReadOnlyList<string> RecentErrors,
    NasStatusSnapshot Nas,
    IReadOnlyList<StagingMapping> Mappings);

/// <summary>Builds and sends the daily email report (spec §1).</summary>
public interface IDigestService
{
    Task<DigestData> BuildAsync(CancellationToken cancellationToken = default);

    /// <summary>Sends the daily digest; returns <c>false</c> when disabled or not configured.</summary>
    Task<bool> SendDailyAsync(CancellationToken cancellationToken = default);

    Task SendTestAsync(CancellationToken cancellationToken = default);

    string RenderHtml(DigestData data);

    string RenderText(DigestData data);
}

public sealed class DigestService(
    IServiceScopeFactory scopeFactory,
    ISmtpSettingsProvider smtpSettings,
    IEmailSender emailSender,
    NasStatusState nasState,
    IOptionsMonitor<DigestOptions> digestOptions,
    TimeProvider timeProvider,
    ILogger<DigestService> logger) : IDigestService
{
    private const int RecentAssetCount = 10;
    private const int RecentErrorCount = 10;

    public async Task<DigestData> BuildAsync(CancellationToken cancellationToken = default)
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;
        var since = now.AddHours(-24);

        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FamilyPhotoSyncDbContext>();

        var window = await db.SyncedAssets
            .AsNoTracking()
            .Where(a => a.SyncedAtUtc >= since)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var groups = window
            .GroupBy(a => a.SourceLabel)
            .Select(g => new DigestGroup(g.Key, g.Count(), g.Sum(a => a.SizeBytes)))
            .OrderByDescending(g => g.Count)
            .ToList();

        var recent = await db.SyncedAssets
            .AsNoTracking()
            .OrderByDescending(a => a.SyncedAtUtc)
            .Take(RecentAssetCount)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var errors = await db.IngestLog
            .AsNoTracking()
            .Where(l => l.Level == "Error" && l.TimestampUtc >= since)
            .OrderByDescending(l => l.TimestampUtc)
            .Take(RecentErrorCount)
            .Select(l => $"{l.TimestampUtc:yyyy-MM-dd HH:mm}Z [{l.Category}] {l.Message}")
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var mappings = await db.StagingMappings
            .AsNoTracking()
            .OrderBy(m => m.Name)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return new DigestData(
            since,
            now,
            window.Count,
            window.Sum(a => a.SizeBytes),
            groups,
            recent,
            errors,
            nasState.Current,
            mappings);
    }

    public async Task<bool> SendDailyAsync(CancellationToken cancellationToken = default)
    {
        var options = digestOptions.CurrentValue;
        if (!options.Enabled)
        {
            return false;
        }

        var smtp = await smtpSettings.GetOptionsAsync(cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(smtp.Host) || smtp.ToAddresses.Count == 0)
        {
            logger.LogInformation("Daily digest skipped: SMTP or recipients are not configured.");
            return false;
        }

        var data = await BuildAsync(cancellationToken).ConfigureAwait(false);
        var subject = $"{options.SubjectPrefix} Daily backup report {data.GeneratedUtc.ToLocalTime():yyyy-MM-dd}";

        await emailSender
            .SendAsync(smtp, subject, RenderHtml(data), RenderText(data), cancellationToken)
            .ConfigureAwait(false);

        return true;
    }

    public async Task SendTestAsync(CancellationToken cancellationToken = default)
    {
        var smtp = await smtpSettings.GetOptionsAsync(cancellationToken).ConfigureAwait(false);
        var data = await BuildAsync(cancellationToken).ConfigureAwait(false);
        var subject = $"{digestOptions.CurrentValue.SubjectPrefix} Test message";

        await emailSender
            .SendAsync(smtp, subject, RenderHtml(data), RenderText(data), cancellationToken)
            .ConfigureAwait(false);
    }

    public string RenderHtml(DigestData data)
    {
        var builder = new StringBuilder();
        builder.Append("""
            <html><body style="font-family:Segoe UI,Helvetica,Arial,sans-serif;color:#1f2937;">
            <h2 style="margin:0 0 4px 0;">FamilyPhotoSync daily report</h2>
            """);
        builder.Append($"<p style=\"margin:0 0 16px 0;color:#6b7280;\">Generated {WebUtility.HtmlEncode(data.GeneratedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm"))} &middot; window since {WebUtility.HtmlEncode(data.SinceUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm"))}</p>");
        builder.Append("<p>");
        builder.Append(data.Nas.Connected
            ? $"<span style=\"color:#047857;\">&#10003; NAS reachable</span> ({WebUtility.HtmlEncode(data.Nas.ShareRoot)})"
            : $"<span style=\"color:#b91c1c;\">&#10007; NAS unavailable</span> {WebUtility.HtmlEncode(data.Nas.Error ?? string.Empty)}");
        builder.Append("</p>");
        builder.Append($"<p><strong>{data.TotalAssets}</strong> file(s), <strong>{FormatBytes(data.TotalBytes)}</strong> ingested in the last 24 hours.</p>");

        if (data.Groups.Count > 0)
        {
            builder.Append("<table cellpadding=\"6\" cellspacing=\"0\" style=\"border-collapse:collapse;font-size:14px;\">");
            builder.Append("<tr style=\"background:#f3f4f6;text-align:left;\"><th>Source</th><th>Files</th><th>Size</th></tr>");
            foreach (var group in data.Groups)
            {
                builder.Append($"<tr><td>{WebUtility.HtmlEncode(group.Label)}</td><td>{group.Count}</td><td>{FormatBytes(group.Bytes)}</td></tr>");
            }

            builder.Append("</table>");
        }

        if (data.Mappings.Count > 0)
        {
            builder.Append("<h3>Staging mappings</h3><ul style=\"font-size:14px;\">");
            foreach (var mapping in data.Mappings)
            {
                var status = mapping.LastError is null
                    ? $"ok &middot; last run {mapping.LastRunUtc?.ToLocalTime():yyyy-MM-dd HH:mm}"
                    : $"<span style=\"color:#b91c1c;\">{WebUtility.HtmlEncode(mapping.LastError)}</span>";
                builder.Append($"<li><strong>{WebUtility.HtmlEncode(mapping.Name)}</strong> &mdash; {status}</li>");
            }

            builder.Append("</ul>");
        }

        if (data.RecentErrors.Count > 0)
        {
            builder.Append("<h3 style=\"color:#b91c1c;\">Errors (last 24h)</h3><ul style=\"font-size:13px;\">");
            foreach (var error in data.RecentErrors)
            {
                builder.Append($"<li>{WebUtility.HtmlEncode(error)}</li>");
            }

            builder.Append("</ul>");
        }

        if (digestOptions.CurrentValue.IncludeRecentAssets && data.RecentAssets.Count > 0)
        {
            builder.Append("<h3>Latest files</h3><ul style=\"font-size:13px;\">");
            foreach (var asset in data.RecentAssets)
            {
                builder.Append($"<li>{WebUtility.HtmlEncode(asset.SourceLabel)} &middot; {WebUtility.HtmlEncode(asset.RelativePath)} &middot; {FormatBytes(asset.SizeBytes)}</li>");
            }

            builder.Append("</ul>");
        }

        builder.Append("<p style=\"color:#9ca3af;font-size:12px;\">Sent automatically by FamilyPhotoSync.</p></body></html>");
        return builder.ToString();
    }

    public string RenderText(DigestData data)
    {
        var builder = new StringBuilder();
        builder.AppendLine("FamilyPhotoSync daily report");
        builder.AppendLine($"Generated: {data.GeneratedUtc.ToLocalTime():yyyy-MM-dd HH:mm}");
        builder.AppendLine($"NAS: {(data.Nas.Connected ? "reachable" : "unavailable")} {data.Nas.ShareRoot} {data.Nas.Error}");
        builder.AppendLine($"Ingested (24h): {data.TotalAssets} file(s), {FormatBytes(data.TotalBytes)}");

        foreach (var group in data.Groups)
        {
            builder.AppendLine($"  - {group.Label}: {group.Count} file(s), {FormatBytes(group.Bytes)}");
        }

        foreach (var mapping in data.Mappings.Where(m => m.LastError is not null))
        {
            builder.AppendLine($"  ! {mapping.Name}: {mapping.LastError}");
        }

        if (data.RecentErrors.Count > 0)
        {
            builder.AppendLine();
            builder.AppendLine("Errors:");
            foreach (var error in data.RecentErrors)
            {
                builder.AppendLine($"  * {error}");
            }
        }

        return builder.ToString();
    }

    private static string FormatBytes(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = bytes;
        var unit = 0;

        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return $"{value:0.#} {units[unit]}";
    }
}
