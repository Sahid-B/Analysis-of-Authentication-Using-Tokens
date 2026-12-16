using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;

namespace BankingApp.Auth;

public sealed record TokenRequest(int? LifetimeSeconds, string[]? Permissions, string? Simulate);

public static class AuthEndpoints
{
    public static void MapAuthEndpoints(this WebApplication app)
    {
        // Only the cookie session may request tokens or close the session; a Bearer token cannot renew itself.
        var sessionOnly = new AuthorizeAttribute { AuthenticationSchemes = Schemes.Session };

        app.MapGet("/api/auth/providers", (AuthOptions options) => new
        {
            google = options.Google.IsConfigured,
            github = options.GitHub.IsConfigured,
            auth0 = options.Auth0LoginConfigured
        });

        // Starts the authorization code flow. The return address is fixed to avoid open redirects.
        app.MapGet("/auth/login/{provider}", async (string provider, HttpContext context, AuthOptions options) =>
        {
            var scheme = provider.ToLowerInvariant() switch
            {
                "google" when options.Google.IsConfigured => Schemes.Google,
                "github" when options.GitHub.IsConfigured => Schemes.GitHub,
                "auth0" when options.Auth0LoginConfigured => Schemes.Auth0,
                _ => null
            };
            if (scheme is null) return Results.NotFound(new { error = "This identity provider is not configured" });
            await context.SignOutAsync(Schemes.Session); // A new login never reuses the previous session.
            return Results.Challenge(new AuthenticationProperties { RedirectUri = "/#security" }, [scheme]);
        });

        app.MapPost("/auth/logout", async (HttpContext context, AuthOptions options) =>
        {
            var provider = context.User.FindFirst(BankClaims.Provider)?.Value;
            await context.SignOutAsync(Schemes.Session); // Deletes the cookie and the server-side session.
            app.Logger.LogInformation("LOGOUT completed for a {Provider} session", provider);
            // Auth0 keeps its own session, so the browser must also visit the Auth0 logout address.
            var home = $"{context.Request.Scheme}://{context.Request.Host}/";
            var redirect = provider == Schemes.Auth0
                ? $"{options.Auth0Issuer}v2/logout?client_id={Uri.EscapeDataString(options.Auth0.ClientId)}&returnTo={Uri.EscapeDataString(home)}"
                : "/#security";
            return Results.Ok(new { message = "Session closed", redirect });
        }).RequireAuthorization(sessionOnly);

        // Profile and tokens of the current session. Token values are never included here.
        app.MapGet("/api/auth/session", async (HttpContext context) =>
        {
            var ticket = await context.AuthenticateAsync(Schemes.Session);
            var tokens = ticket.Properties!.GetTokens()
                .Where(token => token.Name is "access_token" or "id_token")
                .Select(token => new { token.Name, format = token.Value.Split('.').Length == 3 ? "JWT" : "opaque", length = token.Value.Length });
            return Results.Ok(new { profile = Profile(context.User), expiresAt = ticket.Properties!.ExpiresUtc, providerTokens = tokens });
        }).RequireAuthorization(sessionOnly);

        // Issues a local JWT. Short lifetimes and fewer permissions are allowed to test 401 and 403.
        app.MapPost("/api/auth/token", (TokenRequest request, HttpContext context, LocalJwtService jwt) =>
        {
            var lifetime = request.LifetimeSeconds ?? LocalJwtService.DefaultLifetimeSeconds;
            if (lifetime is < 1 or > LocalJwtService.DefaultLifetimeSeconds)
                return Results.BadRequest(new { error = $"The lifetime must be between 1 and {LocalJwtService.DefaultLifetimeSeconds} seconds" });
            context.Response.Headers.CacheControl = "no-store";
            return Results.Ok(jwt.Issue(context.User, lifetime, request.Permissions ?? Permissions.All, request.Simulate));
        }).RequireAuthorization(sessionOnly);

        // Returns the Auth0 access token to its own user, to call the protected API with it.
        app.MapGet("/api/auth/auth0-token", async (HttpContext context) =>
        {
            if (context.User.FindFirst(BankClaims.Provider)?.Value != Schemes.Auth0)
                return Results.BadRequest(new { error = "Sign in with Auth0 to obtain an Auth0 access token" });
            context.Response.Headers.CacheControl = "no-store";
            return Results.Ok(new { accessToken = await context.GetTokenAsync(Schemes.Session, "access_token"), tokenType = "Bearer" });
        }).RequireAuthorization(sessionOnly);

        // Calls the GitHub API again with the access token stored in the session.
        app.MapGet("/api/auth/github-profile", async (HttpContext context, IHttpClientFactory clients) =>
        {
            if (context.User.FindFirst(BankClaims.Provider)?.Value != Schemes.GitHub)
                return Results.BadRequest(new { error = "Sign in with GitHub to query the GitHub API" });
            var token = await context.GetTokenAsync(Schemes.Session, "access_token");
            var user = await AuthenticationSetup.GetGitHubAsync(clients.CreateClient(), "https://api.github.com/user", token!, context.RequestAborted);
            return Results.Ok(new
            {
                source = "GET https://api.github.com/user",
                id = user.GetProperty("id").GetInt64(),
                login = user.GetProperty("login").GetString(),
                name = user.GetProperty("name").GetString(),
                avatarUrl = user.GetProperty("avatar_url").GetString(),
                publicRepositories = user.GetProperty("public_repos").GetInt32()
            });
        }).RequireAuthorization(sessionOnly);

        // Protected resource: shows the identity exactly as the backend validated it.
        app.MapGet("/api/secure/identity", (ClaimsPrincipal user) => Results.Ok(new
        {
            message = "Access granted: the credentials were validated by the backend",
            issuer = user.FindFirst("iss")?.Value ?? "application session",
            audience = user.FindFirst("aud")?.Value,
            identity = Profile(user)
        })).RequireAuthorization(Permissions.Read);

        // Protected resource: needs the write permission and changes nothing, so 403 is easy to test.
        app.MapGet("/api/secure/operator", (ClaimsPrincipal user) => Results.Ok(new
        {
            message = "Access granted: this identity may modify banking data",
            actor = Actor(user)
        })).RequireAuthorization(Permissions.Write);
    }

    // The operator of a transfer comes from the validated identity, not from a header sent by the client.
    public static string Actor(ClaimsPrincipal user)
    {
        var actor = user.FindFirst("name")?.Value ?? user.FindFirst("sub")?.Value ?? "";
        return actor.Length > 80 ? actor[..80] : actor;
    }

    private static object Profile(ClaimsPrincipal user) => new
    {
        subject = user.FindFirst("sub")?.Value,
        name = user.FindFirst("name")?.Value,
        email = user.FindFirst("email")?.Value,
        emailVerified = user.FindFirst("email_verified")?.Value,
        picture = user.FindFirst("picture")?.Value,
        provider = user.FindFirst(BankClaims.Provider)?.Value,
        permissions = user.FindAll(BankClaims.Permission).Select(claim => claim.Value)
    };
}
