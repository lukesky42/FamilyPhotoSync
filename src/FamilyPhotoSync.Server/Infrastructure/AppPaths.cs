using FamilyPhotoSync.Core.Options;
using Microsoft.Extensions.Options;

namespace FamilyPhotoSync.Server.Infrastructure;

/// <summary>
/// Resolves local storage locations at first use so configuration supplied by tests or by the
/// host (command line, environment) is always honoured. The catalog must live on local storage,
/// never on the SMB share (spec §2.1).
/// </summary>
public sealed class AppPaths
{
    public required string DataDirectory { get; init; }

    public required string KeyDirectory { get; init; }

    public static AppPaths Resolve(IServiceProvider services)
    {
        var environment = services.GetRequiredService<IHostEnvironment>();
        var options = services.GetRequiredService<IOptionsMonitor<ServerOptions>>().CurrentValue;

        return new AppPaths
        {
            DataDirectory = ResolveDirectory(environment.ContentRootPath, options.DatabaseDirectory, "data"),
            KeyDirectory = ResolveDirectory(environment.ContentRootPath, options.DataProtectionKeyDirectory, "keys")
        };
    }

    private static string ResolveDirectory(string contentRoot, string? configured, string fallbackName)
    {
        string path;

        if (!string.IsNullOrWhiteSpace(configured))
        {
            path = configured;
        }
        else
        {
            var commonData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            path = string.IsNullOrWhiteSpace(commonData)
                ? Path.Combine(contentRoot, fallbackName)
                : Path.Combine(commonData, "FamilyPhotoSync", fallbackName);
        }

        return Path.GetFullPath(Path.IsPathRooted(path) ? path : Path.Combine(contentRoot, path));
    }
}
