namespace FamilyPhotoSync.Core.Services;

/// <summary>
/// Base URL advertised to phones in the onboarding QR code. Stored in the catalog so it can be
/// changed from the Web Admin UI without editing <c>appsettings.json</c> or restarting.
/// </summary>
public interface IServerUrlSettingsProvider
{
    /// <summary>Configured URL, or <c>null</c> to derive it from the incoming request.</summary>
    Task<string?> GetPublicBaseUrlAsync(CancellationToken cancellationToken = default);

    Task SavePublicBaseUrlAsync(string? baseUrl, CancellationToken cancellationToken = default);
}

public sealed class ServerUrlSettingsProvider(IAppSettingsStore store) : IServerUrlSettingsProvider
{
    public async Task<string?> GetPublicBaseUrlAsync(CancellationToken cancellationToken = default)
    {
        var value = await store.GetAsync(SettingKeys.ServerPublicBaseUrl, cancellationToken).ConfigureAwait(false);
        return Normalize(value);
    }

    public Task SavePublicBaseUrlAsync(string? baseUrl, CancellationToken cancellationToken = default) =>
        store.SetManyAsync(
            new Dictionary<string, string?> { [SettingKeys.ServerPublicBaseUrl] = Normalize(baseUrl) },
            cancellationToken);

    /// <summary>Trims whitespace and the trailing slash so <c>url + "/api/sync/…"</c> stays well formed.</summary>
    public static string? Normalize(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim().TrimEnd('/');
}
