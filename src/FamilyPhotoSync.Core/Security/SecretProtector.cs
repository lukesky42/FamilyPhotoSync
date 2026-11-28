using Microsoft.AspNetCore.DataProtection;

namespace FamilyPhotoSync.Core.Security;

/// <summary>Encrypts secrets at rest with ASP.NET Core Data Protection (spec §2.1).</summary>
public interface ISecretProtector
{
    string Protect(string plaintext);

    bool TryUnprotect(string ciphertext, out string plaintext);
}

public sealed class DataProtectionSecretProtector : ISecretProtector
{
    private const string ProtectorPurpose = "FamilyPhotoSync.Secrets.v1";

    private readonly IDataProtector _protector;

    public DataProtectionSecretProtector(IDataProtectionProvider provider)
    {
        _protector = provider.CreateProtector(ProtectorPurpose);
    }

    public string Protect(string plaintext) => _protector.Protect(plaintext);

    public bool TryUnprotect(string ciphertext, out string plaintext)
    {
        try
        {
            plaintext = _protector.Unprotect(ciphertext);
            return true;
        }
        catch (Exception ex) when (ex is System.Security.Cryptography.CryptographicException or ArgumentException or FormatException)
        {
            plaintext = string.Empty;
            return false;
        }
    }
}

public static class SecretMask
{
    public const string Masked = "••••••••";

    /// <summary>Never render a secret in the UI/API responses (spec §3.1).</summary>
    public static string ForDisplay(bool hasValue) => hasValue ? Masked : string.Empty;
}
