using FamilyPhotoSync.Core.Email;
using FamilyPhotoSync.Core.Options;
using FamilyPhotoSync.Core.Security;
using FamilyPhotoSync.Core.Services;
using FamilyPhotoSync.Core.Smb;
using FamilyPhotoSync.Core.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace FamilyPhotoSync.Core;

public static class ServiceCollectionExtensions
{
    /// <summary>Registers the ingest pipeline, NAS session management, settings and workers' dependencies.</summary>
    public static IServiceCollection AddFamilyPhotoSyncCore(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<NasSmbPolicyOptions>(configuration.GetSection(NasSmbPolicyOptions.SectionName));
        services.Configure<StagingIngestOptions>(configuration.GetSection(StagingIngestOptions.SectionName));
        services.Configure<SmtpOptions>(configuration.GetSection(SmtpOptions.SectionName));
        services.Configure<DigestOptions>(configuration.GetSection(DigestOptions.SectionName));
        services.Configure<AndroidClientPolicyOptions>(configuration.GetSection(AndroidClientPolicyOptions.SectionName));
        services.Configure<ServerOptions>(configuration.GetSection(ServerOptions.SectionName));
        services.Configure<AssetStorageOptions>(configuration.GetSection(AssetStorageOptions.SectionName));
        services.Configure<GalleryOptions>(configuration.GetSection(GalleryOptions.SectionName));
        services.Configure<AdminAuthOptions>(configuration.GetSection(AdminAuthOptions.SectionName));

        services.AddSingleton(TimeProvider.System);

        services.AddSingleton<ISecretProtector, DataProtectionSecretProtector>();
        services.AddSingleton<IAppSettingsStore, AppSettingsStore>();
        services.AddSingleton<INasSettingsProvider, NasSettingsProvider>();
        services.AddSingleton<ISmtpSettingsProvider, SmtpSettingsProvider>();
        services.AddSingleton<IServerUrlSettingsProvider, ServerUrlSettingsProvider>();
        services.AddSingleton<IActivityLog, ActivityLog>();

        services.AddSingleton<IMediaDateResolver, MediaDateResolver>();
        services.AddSingleton<IAssetStorageService, AssetStorageService>();
        services.AddSingleton<IQrCodeRenderer, QrCodeRenderer>();
        services.AddSingleton<IAndroidDeviceService, AndroidDeviceService>();

        services.AddSingleton<NasStatusState>();
        services.AddSingleton<INasMonitorService, NasMonitorService>();
        services.AddSingleton<IStagingIngestRunner, StagingIngestRunner>();

        services.AddSingleton<IEmailSender, MailKitEmailSender>();
        services.AddSingleton<ISyncNotificationService, SyncNotificationService>();
        services.AddSingleton<IDigestService, DigestService>();

        if (OperatingSystem.IsWindows())
        {
            services.AddSingleton<ISmbSessionManager, WindowsSmbSessionManager>();
        }
        else
        {
            services.AddSingleton<ISmbSessionManager, MountedShareSmbSessionManager>();
        }

        return services;
    }
}
