using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace FamilyPhotoSync.Server.Infrastructure;

/// <summary>
/// Suggests the URLs a phone on the same LAN can actually reach. Used by the Devices page when the
/// QR code would otherwise encode a loopback address.
/// </summary>
public static class LocalNetwork
{
    public static IReadOnlyList<string> GetLanBaseUrls(int port)
    {
        var results = new List<string>();

        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up)
                {
                    continue;
                }

                if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                {
                    continue;
                }

                foreach (var unicast in nic.GetIPProperties().UnicastAddresses)
                {
                    if (unicast.Address.AddressFamily != AddressFamily.InterNetwork)
                    {
                        continue;
                    }

                    // Skip loopback and automatic link-local (169.254.x.x) addresses.
                    if (IPAddress.IsLoopback(unicast.Address) ||
                        unicast.Address.ToString().StartsWith("169.254.", StringComparison.Ordinal))
                    {
                        continue;
                    }

                    results.Add($"http://{unicast.Address}:{port}");
                }
            }
        }
        catch (NetworkInformationException)
        {
            // Enumeration is advisory only.
        }

        return results.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static bool IsLoopback(string baseUrl) =>
        Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri) &&
        (uri.IsLoopback || string.Equals(uri.Host, "localhost", StringComparison.OrdinalIgnoreCase));
}
