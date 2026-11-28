using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using FamilyPhotoSync.Core.Storage;
using Microsoft.Extensions.Logging;

namespace FamilyPhotoSync.Core.Smb;

/// <summary>
/// Effective credentials for the NAS share. <see cref="ToString"/> deliberately omits the
/// password so it can never leak into logs, exceptions or reports (spec §3.1).
/// </summary>
public sealed record SmbConnectionSettings(
    string Host,
    string ShareName,
    string? Domain,
    string Username,
    string? Password,
    bool ReconnectOnFailure = true,
    string? LocalMountPath = null)
{
    public string ShareRoot => string.IsNullOrWhiteSpace(LocalMountPath)
        ? NasPath.BuildShareRoot(Host, ShareName)
        : LocalMountPath.Trim().TrimEnd('\\');

    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(Host) && !string.IsNullOrWhiteSpace(ShareName);

    public bool HasPassword => !string.IsNullOrEmpty(Password);

    public string QualifiedUserName => string.IsNullOrWhiteSpace(Domain)
        ? Username
        : $"{Domain!.Trim()}\\{Username}";

    public override string ToString() =>
        $"SMB {{ Host={Host}, Share={ShareName}, Domain={Domain ?? "-"}, User={Username}, Password={(HasPassword ? "***" : "-")}, LocalMount={(string.IsNullOrWhiteSpace(LocalMountPath) ? "-" : LocalMountPath)} }}";
}

public sealed record SmbConnectionResult(bool Connected, string? Error = null, bool Reauthenticated = false)
{
    public static SmbConnectionResult Ok(bool reauthenticated = false) => new(true, null, reauthenticated);

    public static SmbConnectionResult Fail(string error) => new(false, error);
}

/// <summary>
/// Owns the SMB session for the NAS share. All NAS access goes through this service so a
/// stale or credential-conflicted session is torn down and re-established automatically.
/// </summary>
public interface ISmbSessionManager
{
    /// <summary>True when the platform can bind credentials (Windows <c>WNetAddConnection2</c>).</summary>
    bool SupportsCredentialBinding { get; }

    Task<SmbConnectionResult> EnsureConnectedAsync(SmbConnectionSettings settings, CancellationToken cancellationToken = default);

    Task<SmbConnectionResult> VerifyWriteAccessAsync(SmbConnectionSettings settings, CancellationToken cancellationToken = default);

    Task DisconnectAsync(SmbConnectionSettings settings, CancellationToken cancellationToken = default);
}

/// <summary>
/// Windows implementation using <c>mpr.dll</c> so the credentials are bound to the Windows
/// Service logon session (spec §3.1).
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsSmbSessionManager(ILogger<WindowsSmbSessionManager> logger) : ISmbSessionManager
{
    private const int ResourceTypeDisk = 0x00000001;
    private const int ErrorAlreadyAssigned = 85;
    private const int ErrorSessionCredentialConflict = 1219;
    private const int ErrorAlreadyConnected = 1202;

    // Session state is serialised: WNet* calls target one logon session.
    private readonly SemaphoreSlim _gate = new(1, 1);
    private string? _connectedShareRoot;

    public bool SupportsCredentialBinding => true;

    public async Task<SmbConnectionResult> EnsureConnectedAsync(SmbConnectionSettings settings, CancellationToken cancellationToken = default)
    {
        if (!settings.IsConfigured)
        {
            return SmbConnectionResult.Fail("The NAS share is not configured (Host/ShareName missing).");
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var writeResult = await ProbeWriteAccessAsync(settings, cancellationToken).ConfigureAwait(false);
            if (writeResult.Connected)
            {
                _connectedShareRoot = settings.ShareRoot;
                return writeResult;
            }

            if (!settings.ReconnectOnFailure)
            {
                return writeResult;
            }

            logger.LogInformation("Re-establishing SMB session to {ShareRoot}.", settings.ShareRoot);
            DisconnectCore(settings);

            var connectResult = ConnectCore(settings, out var connectError);
            if (!connectResult)
            {
                logger.LogWarning("SMB authentication to {ShareRoot} failed: {Error}", settings.ShareRoot, connectError);
                return SmbConnectionResult.Fail(connectError ?? "SMB authentication failed.");
            }

            _connectedShareRoot = settings.ShareRoot;

            var verification = await ProbeWriteAccessAsync(settings, cancellationToken).ConfigureAwait(false);
            return verification.Connected
                ? verification with { Reauthenticated = true }
                : verification;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<SmbConnectionResult> VerifyWriteAccessAsync(SmbConnectionSettings settings, CancellationToken cancellationToken = default)
    {
        if (!settings.IsConfigured)
        {
            return SmbConnectionResult.Fail("The NAS share is not configured (Host/ShareName missing).");
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await ProbeWriteAccessAsync(settings, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task DisconnectAsync(SmbConnectionSettings settings, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            DisconnectCore(settings);
            _connectedShareRoot = null;
        }
        finally
        {
            _gate.Release();
        }
    }

    private static async Task<SmbConnectionResult> ProbeWriteAccessAsync(SmbConnectionSettings settings, CancellationToken cancellationToken)
    {
        var probePath = Path.Combine(settings.ShareRoot, $".fps-write-probe-{Guid.NewGuid():N}.tmp");

        try
        {
            await using (var probe = new FileStream(probePath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 16, FileOptions.Asynchronous))
            {
                await probe.WriteAsync("probe"u8.ToArray(), cancellationToken).ConfigureAwait(false);
            }

            return SmbConnectionResult.Ok();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return SmbConnectionResult.Fail(DescribeFailure(ex));
        }
        finally
        {
            try
            {
                if (File.Exists(probePath))
                {
                    File.Delete(probePath);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Nothing actionable: a stale probe file is harmless.
            }
        }
    }

    private static string DescribeFailure(Exception ex)
    {
        var message = new StringBuilder(ex.Message);

        var native = ex is IOException ioException ? ioException.HResult & 0xFFFF : 0;
        if (native != 0)
        {
            message.Append($" (native error {native})");
        }

        return message.ToString();
    }

    private bool ConnectCore(SmbConnectionSettings settings, out string? error)
    {
        error = null;
        var result = TryAddConnection(settings, out var hresult);

        if (result)
        {
            return true;
        }

        if (hresult is ErrorSessionCredentialConflict or ErrorAlreadyAssigned or ErrorAlreadyConnected)
        {
            // A stale handle from a previous identity exists: tear it down and retry.
            TryCancelConnection(settings.ShareRoot);
            if (TryAddConnection(settings, out hresult))
            {
                return true;
            }
        }

        error = hresult switch
        {
            ErrorAlreadyConnected or ErrorAlreadyAssigned => "The share is already connected with different credentials; automatic recovery failed.",
            1326 => "Logon failure: the NAS rejected the configured username or password.",
            53 => "The NAS host was not found on the network.",
            5 => "Access denied by the NAS for the configured account.",
            67 => "The share name was not found on the NAS.",
            1219 => "A credential conflict exists for this NAS host.",
            _ => $"WNetAddConnection2 failed with Win32 error {hresult}."
        };

        return false;
    }

    private static bool TryAddConnection(SmbConnectionSettings settings, out int hresult)
    {
        var resource = new NativeMethods.NetResource
        {
            dwType = ResourceTypeDisk,
            lpRemoteName = settings.ShareRoot,
            lpProvider = null,
            lpLocalName = null,
            lpComment = null
        };

        hresult = NativeMethods.WNetAddConnection2(
            ref resource,
            settings.HasPassword ? settings.Password : null,
            string.IsNullOrWhiteSpace(settings.Username) ? null : settings.QualifiedUserName,
            0);

        return hresult == 0;
    }

    private static void TryCancelConnection(string shareRoot)
    {
        try
        {
            NativeMethods.WNetCancelConnection2(shareRoot, 0, true);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            // mpr.dll is always present on Windows; ignore for safety in tests.
        }
    }

    private void DisconnectCore(SmbConnectionSettings settings)
    {
        if (!settings.IsConfigured)
        {
            return;
        }

        TryCancelConnection(_connectedShareRoot ?? settings.ShareRoot);
    }

    private static class NativeMethods
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        internal struct NetResource
        {
            public int dwScope;
            public int dwType;
            public int dwDisplayType;
            public int dwUsage;
            public string? lpLocalName;
            public string? lpRemoteName;
            public string? lpComment;
            public string? lpProvider;
        }

        [DllImport("mpr.dll", CharSet = CharSet.Unicode, SetLastError = false)]
        internal static extern int WNetAddConnection2(ref NetResource netResource, string? password, string? username, int flags);

        [DllImport("mpr.dll", CharSet = CharSet.Unicode, SetLastError = false)]
        internal static extern int WNetCancelConnection2(string name, int flags, bool force);
    }
}
