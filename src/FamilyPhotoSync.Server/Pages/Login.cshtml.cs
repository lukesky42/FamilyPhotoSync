using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using FamilyPhotoSync.Core.Options;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Options;

namespace FamilyPhotoSync.Server.Pages;

public sealed class LoginModel(IOptionsMonitor<AdminAuthOptions> adminAuth) : PageModel
{
    [BindProperty]
    public string? Username { get; set; }

    [BindProperty]
    public string? Password { get; set; }

    public string? ReturnUrl { get; set; }

    public bool AuthConfigured => adminAuth.CurrentValue.IsConfigured;

    public bool UsesDefaultPassword => adminAuth.CurrentValue.UsesDefaultPassword;

    public string? StatusMessage { get; private set; }

    public IActionResult OnGet(string? returnUrl)
    {
        if (!AuthConfigured || User.Identity?.IsAuthenticated == true)
        {
            return RedirectToPage("/Index");
        }

        ReturnUrl = returnUrl;
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(string? returnUrl)
    {
        if (!AuthConfigured)
        {
            return RedirectToPage("/Index");
        }

        if (!CredentialsMatch(Username, Password))
        {
            ModelState.AddModelError(string.Empty, "Invalid user name or password.");
            ReturnUrl = returnUrl;
            return Page();
        }

        var identity = new ClaimsIdentity(
            [new Claim(ClaimTypes.Name, adminAuth.CurrentValue.Username)],
            authenticationType: "FamilyPhotoSync.Admin");

        await HttpContext.SignInAsync(
            CookieAuthenticationDefaults.AuthenticationScheme,
            new ClaimsPrincipal(identity));

        if (!string.IsNullOrEmpty(returnUrl) && Url.IsLocalUrl(returnUrl))
        {
            return LocalRedirect(returnUrl);
        }

        return RedirectToPage("/Index");
    }

    public async Task<IActionResult> OnPostLogoutAsync()
    {
        await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        StatusMessage = "Signed out.";
        return RedirectToPage("/Login");
    }

    private bool CredentialsMatch(string? username, string? password)
    {
        var configured = adminAuth.CurrentValue;

        return FixedTimeEquals(username?.Trim(), configured.Username) &&
            FixedTimeEquals(password, configured.Password);
    }

    private static bool FixedTimeEquals(string? provided, string expected)
    {
        if (provided is null)
        {
            return false;
        }

        var providedBytes = Encoding.UTF8.GetBytes(provided);
        var expectedBytes = Encoding.UTF8.GetBytes(expected);

        return providedBytes.Length == expectedBytes.Length &&
            CryptographicOperations.FixedTimeEquals(providedBytes, expectedBytes);
    }
}
