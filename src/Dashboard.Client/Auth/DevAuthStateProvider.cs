using System.Security.Claims;
using Microsoft.AspNetCore.Components.Authorization;

namespace Dashboard.Client.Auth;

/// <summary>
/// Loopback-only local development <see cref="AuthenticationStateProvider"/> used when <see cref="GoogleAuthOptions.IsDevFallbackActive"/> is true.
/// Defaults to <see cref="DevIdentityMode.AuthorizedOwner"/> so local runs and new-tab <c>/tools/token-generator</c> launches work immediately.
/// </summary>
public sealed class DevAuthStateProvider : AuthenticationStateProvider
{
    public enum DevIdentityMode
    {
        Unauthenticated,
        AuthorizedOwner,
        UnauthorizedGuest
    }

    private DevIdentityMode _currentMode = DevIdentityMode.AuthorizedOwner;

    public DevIdentityMode CurrentMode => _currentMode;

    public override Task<AuthenticationState> GetAuthenticationStateAsync()
    {
        var principal = _currentMode switch
        {
            DevIdentityMode.AuthorizedOwner => new ClaimsPrincipal(
                new ClaimsIdentity(
                [
                    new Claim(ClaimTypes.Name, "Local Owner"),
                    new Claim(ClaimTypes.Email, "dev@localhost"),
                    new Claim("email", "dev@localhost"),
                    new Claim("email_verified", "true"),
                    new Claim(ClaimTypes.Role, GoogleAuthOptions.AllowedUserRole)
                ], authenticationType: "Google-DevFallback")),

            DevIdentityMode.UnauthorizedGuest => new ClaimsPrincipal(
                new ClaimsIdentity(
                [
                    new Claim(ClaimTypes.Name, "Guest User"),
                    new Claim(ClaimTypes.Email, "guest@example.com"),
                    new Claim("email", "guest@example.com"),
                    new Claim(ClaimTypes.Role, "viewer")
                ], authenticationType: "Google-DevFallback")),

            _ => new ClaimsPrincipal(new ClaimsIdentity())
        };

        return Task.FromResult(new AuthenticationState(principal));
    }

    public void SetIdentityMode(DevIdentityMode mode)
    {
        _currentMode = mode;
        NotifyAuthenticationStateChanged(GetAuthenticationStateAsync());
    }
}
