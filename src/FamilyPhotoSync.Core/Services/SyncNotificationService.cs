using System.Net;
using System.Text;
using FamilyPhotoSync.Core.Email;
using FamilyPhotoSync.Core.Options;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FamilyPhotoSync.Core.Services;

/// <summary>Outcome of one sync pass, turned into the report email.</summary>
public sealed record SyncReport(
    string Kind,
    string SourceLabel,
    int Scanned,
    int NewFiles,
    int AlreadyKnown,
    int Failed,
    string? Message,
    DateTime CompletedUtc,
    IReadOnlyList<string>? Details = null);

public static class SyncReports
{
    public const string Backup = "Backup";
    public const string Staging = "Staging";

    /// <summary>Combines one staging pass into a single report, so one pass sends one email.</summary>
    public static SyncReport ForStaging(IReadOnlyList<StagingIngestSummary> summaries, DateTime completedUtc)
    {
        var active = summaries
            .Where(s => s.Stored > 0 || s.Failed > 0 || !string.IsNullOrWhiteSpace(s.Error))
            .ToList();

        var label = active.Count switch
        {
            0 => summaries.Count == 1 ? summaries[0].MappingName : "Staging folders",
            1 => active[0].MappingName,
            _ => $"Staging folders ({active.Count})"
        };

        var details = active
            .Select(s =>
                $"{s.MappingName}: {s.Stored} new, {s.Duplicates} already known, {s.Failed} failed" +
                (string.IsNullOrWhiteSpace(s.Error) ? string.Empty : $" - {s.Error}"))
            .ToList();

        var message = string.Join(
            " ",
            active
                .Where(s => !string.IsNullOrWhiteSpace(s.Error))
                .Select(s => $"{s.MappingName}: {s.Error}"));

        return new SyncReport(
            Staging,
            label,
            summaries.Sum(s => s.FilesScanned),
            summaries.Sum(s => s.Stored),
            summaries.Sum(s => s.Duplicates),
            summaries.Sum(s => s.Failed),
            message.Length == 0 ? null : message,
            completedUtc,
            details.Count == 0 ? null : details);
    }
}

/// <summary>Sends the "sync report" email after a phone backup pass or a staging ingest pass.</summary>
public interface ISyncNotificationService
{
    /// <summary>
    /// Emails <paramref name="report"/>. Returns <c>false</c> when notifications are disabled, SMTP is
    /// not configured or delivery failed — a mail problem never breaks the sync that triggered it.
    /// </summary>
    Task<bool> NotifyAsync(SyncReport report, CancellationToken cancellationToken = default);
}

public sealed class SyncNotificationService(
    ISmtpSettingsProvider smtpSettings,
    IEmailSender emailSender,
    IOptionsMonitor<DigestOptions> digestOptions,
    ILogger<SyncNotificationService> logger) : ISyncNotificationService
{
    public async Task<bool> NotifyAsync(SyncReport report, CancellationToken cancellationToken = default)
    {
        var options = digestOptions.CurrentValue;
        if (!options.NotifyOnSync)
        {
            logger.LogDebug("Sync report mail skipped: Digest:NotifyOnSync is disabled.");
            return false;
        }

        var smtp = await smtpSettings.GetOptionsAsync(cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(smtp.Host) || smtp.ToAddresses.Count == 0)
        {
            logger.LogInformation(
                "Sync report mail skipped for {Source}: SMTP or recipients are not configured.",
                report.SourceLabel);
            return false;
        }

        var subject = BuildSubject(options.SubjectPrefix, report);

        try
        {
            await emailSender
                .SendAsync(smtp, subject, RenderHtml(report), RenderText(report), cancellationToken)
                .ConfigureAwait(false);

            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Sync report mail for {Source} could not be sent.", report.SourceLabel);
            return false;
        }
    }

    private static string BuildSubject(string prefix, SyncReport report)
    {
        var outcome = report.Failed > 0
            ? $"{report.NewFiles} new, {report.Failed} failed"
            : report.NewFiles > 0
                ? $"{report.NewFiles} new"
                : report.AlreadyKnown > 0
                    ? "nothing new"
                    : "no media";

        return $"{prefix} {report.SourceLabel} sync report — {outcome}";
    }

    private static string RenderHtml(SyncReport report)
    {
        var builder = new StringBuilder();
        builder.Append("""
            <html><body style="font-family:Segoe UI,Helvetica,Arial,sans-serif;color:#1f2937;">
            """);
        builder.Append($"<h2 style=\"margin:0 0 4px 0;\">FamilyPhotoSync {WebUtility.HtmlEncode(report.Kind.ToLowerInvariant())} sync report</h2>");
        builder.Append($"<p style=\"margin:0 0 16px 0;color:#6b7280;\">{WebUtility.HtmlEncode(report.SourceLabel)} &middot; completed {WebUtility.HtmlEncode(report.CompletedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm"))}</p>");

        builder.Append("<table cellpadding=\"6\" cellspacing=\"0\" style=\"border-collapse:collapse;font-size:14px;\">");
        AppendHtmlRow(builder, "Scanned", report.Scanned.ToString());
        AppendHtmlRow(builder, "New files", report.NewFiles.ToString());
        AppendHtmlRow(builder, "Already archived", report.AlreadyKnown.ToString());
        AppendHtmlRow(builder, "Failed", report.Failed.ToString(), report.Failed > 0 ? "#b91c1c" : null);
        builder.Append("</table>");

        if (!string.IsNullOrWhiteSpace(report.Message))
        {
            builder.Append($"<p style=\"color:#b91c1c;\"><strong>Error:</strong> {WebUtility.HtmlEncode(report.Message)}</p>");
        }

        if (report.Details is { Count: > 0 })
        {
            builder.Append("<ul style=\"font-size:13px;\">");
            foreach (var detail in report.Details)
            {
                builder.Append($"<li>{WebUtility.HtmlEncode(detail)}</li>");
            }

            builder.Append("</ul>");
        }

        builder.Append("<p style=\"color:#9ca3af;font-size:12px;\">Sent automatically by FamilyPhotoSync after every sync.</p></body></html>");
        return builder.ToString();
    }

    private static void AppendHtmlRow(StringBuilder builder, string label, string value, string? color = null)
    {
        var style = color is null ? string.Empty : $" style=\"color:{color};\"";
        builder.Append($"<tr><td>{WebUtility.HtmlEncode(label)}</td><td{style}>{WebUtility.HtmlEncode(value)}</td></tr>");
    }

    private static string RenderText(SyncReport report)
    {
        var builder = new StringBuilder();
        builder.AppendLine($"FamilyPhotoSync {report.Kind.ToLowerInvariant()} sync report");
        builder.AppendLine($"Source: {report.SourceLabel}");
        builder.AppendLine($"Completed: {report.CompletedUtc.ToLocalTime():yyyy-MM-dd HH:mm}");
        builder.AppendLine($"Scanned: {report.Scanned}");
        builder.AppendLine($"New files: {report.NewFiles}");
        builder.AppendLine($"Already archived: {report.AlreadyKnown}");
        builder.AppendLine($"Failed: {report.Failed}");

        if (!string.IsNullOrWhiteSpace(report.Message))
        {
            builder.AppendLine();
            builder.AppendLine($"Error: {report.Message}");
        }

        if (report.Details is { Count: > 0 })
        {
            builder.AppendLine();
            foreach (var detail in report.Details)
            {
                builder.AppendLine($"  - {detail}");
            }
        }

        return builder.ToString();
    }
}
