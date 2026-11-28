namespace FamilyPhotoSync.Core.Options;

/// <summary>
/// Single application password protecting the Web Admin UI, stored in clear text in
/// <c>appsettings.json</c> as requested. When <see cref="Username"/> or <see cref="Password"/> is
/// empty the admin UI is open (useful only for a trusted machine / tests).
/// </summary>
public sealed class AdminAuthOptions
{
    public const string SectionName = "AdminAuth";

    public const string DefaultPassword = "CHANGE_ME_ADMIN";

    public string Username { get; set; } = string.Empty;

    public string Password { get; set; } = string.Empty;

    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(Username) && !string.IsNullOrWhiteSpace(Password);

    public bool UsesDefaultPassword =>
        string.Equals(Password, DefaultPassword, StringComparison.Ordinal);
}
