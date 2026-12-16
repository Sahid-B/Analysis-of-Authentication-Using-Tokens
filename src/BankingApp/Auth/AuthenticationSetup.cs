using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authentication.OAuth;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

namespace BankingApp.Auth;

// Registers every authentication scheme and the authorization policies.
public static class AuthenticationSetup
{
    public static IServiceCollection AddBankingAuthentication(this IServiceCollection services, AuthOptions options)
    {
        services.AddSingleton(options);
        services.AddSingleton<LocalJwtService>();
        services.AddMemoryCache();
        services.AddSingleton<SessionStore>();
        services.AddOptions<CookieAuthenticationOptions>(Schemes.Session)
            .Configure<SessionStore>((cookie, store) => cookie.SessionStore = store);

        var auth = services.AddAuthentication(Schemes.Smart);

        // A request with "Authorization: Bearer" is always judged by its token, even if it also has a
        // cookie. The issuer read here is NOT trusted yet: it only selects which validator must run.
        auth.AddPolicyScheme(Schemes.Smart, null, smart => smart.ForwardDefaultSelector = context =>
        {
            var header = context.Request.Headers.Authorization.ToString();
            if (!header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) return Schemes.Session;
            return options.Auth0ApiConfigured && ReadIssuer(header["Bearer ".Length..].Trim()) == options.Auth0Issuer
                ? Schemes.Auth0Jwt : Schemes.LocalJwt;
        });

        auth.AddCookie(Schemes.Session, cookie =>
        {
            cookie.Cookie.Name = "banking.session";
            cookie.Cookie.HttpOnly = true;                 // Not readable from JavaScript (XSS).
            cookie.Cookie.SameSite = SameSiteMode.Lax;     // Not sent on cross-site POST requests (CSRF).
            cookie.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest; // Secure when served over HTTPS.
            cookie.ExpireTimeSpan = TimeSpan.FromMinutes(30);
            cookie.SlidingExpiration = true;
            // This is an API: answer 401/403 instead of redirecting to an HTML login page.
            cookie.Events.OnRedirectToLogin = context =>
            {
                var (code, message) = AuthResponses.Describe(null);
                return AuthResponses.UnauthorizedAsync(context.HttpContext, code, message);
            };
            cookie.Events.OnRedirectToAccessDenied = context => AuthResponses.ForbiddenAsync(context.HttpContext);
        });

        auth.AddJwtBearer(Schemes.LocalJwt, jwt =>
        {
            jwt.MapInboundClaims = false;
            jwt.TokenValidationParameters = LocalJwtService.ValidationRules(options);
            jwt.Events = CreateJwtEvents();
            // Signature and lifetime are already valid here. Logout must also revoke the local token.
            jwt.Events.OnTokenValidated = context =>
            {
                var sessions = context.HttpContext.RequestServices.GetRequiredService<SessionStore>();
                if (!sessions.IsActive(context.Principal?.FindFirst(BankClaims.SessionId)?.Value))
                    context.Fail(new SessionEndedException());
                return Task.CompletedTask;
            };
        });

        if (options.Google.IsConfigured) AddGoogle(auth, options);
        if (options.GitHub.IsConfigured) AddGitHub(auth, options);
        if (options.Auth0ApiConfigured) AddAuth0Api(auth, options);
        if (options.Auth0LoginConfigured) AddAuth0Login(auth, options);

        // One policy per permission. The check runs on the server for every request.
        services.AddAuthorization(authorization =>
        {
            foreach (var permission in Permissions.All)
                authorization.AddPolicy(permission, policy => policy
                    .RequireAuthenticatedUser().RequireClaim(BankClaims.Permission, permission));
        });
        return services;
    }

    // ---------- Google: OAuth 2.0 authorization code flow + OpenID Connect ID Token ----------
    private static void AddGoogle(AuthenticationBuilder auth, AuthOptions options) =>
        auth.AddOpenIdConnect(Schemes.Google, oidc =>
        {
            oidc.Authority = "https://accounts.google.com";
            oidc.ClientId = options.Google.ClientId;
            oidc.ClientSecret = options.Google.ClientSecret;
            oidc.CallbackPath = "/signin-google";
            ConfigureOidc(oidc, Schemes.Google, options);
        });

    // ---------- Auth0: login through the external identity service ----------
    private static void AddAuth0Login(AuthenticationBuilder auth, AuthOptions options) =>
        auth.AddOpenIdConnect(Schemes.Auth0, oidc =>
        {
            oidc.Authority = options.Auth0Issuer;
            oidc.ClientId = options.Auth0.ClientId;
            oidc.ClientSecret = options.Auth0.ClientSecret;
            oidc.CallbackPath = "/signin-auth0";
            ConfigureOidc(oidc, Schemes.Auth0, options);
            // The audience makes Auth0 return a JWT access token intended for this API.
            oidc.Events.OnRedirectToIdentityProvider = context =>
            {
                context.ProtocolMessage.SetParameter("audience", options.Auth0Audience);
                return Task.CompletedTask;
            };
        });

    private static void ConfigureOidc(OpenIdConnectOptions oidc, string provider, AuthOptions options)
    {
        oidc.SignInScheme = Schemes.Session;
        oidc.ResponseType = OpenIdConnectResponseType.Code;
        oidc.ResponseMode = OpenIdConnectResponseMode.Query;
        oidc.UsePkce = true;
        oidc.SaveTokens = true; // Saved in the server-side session, not in the browser.
        oidc.MapInboundClaims = false;
        oidc.Scope.Clear();
        foreach (var scope in new[] { "openid", "profile", "email" }) oidc.Scope.Add(scope);
        // The callback is a top-level GET navigation, so Lax works and allows http://localhost.
        oidc.CorrelationCookie.SameSite = SameSiteMode.Lax;
        oidc.NonceCookie.SameSite = SameSiteMode.Lax;
        oidc.Events.OnTicketReceived = context => CompleteLogin(context, provider, options);
        oidc.Events.OnRemoteFailure = HandleRemoteFailure;
    }

    // ---------- GitHub: OAuth 2.0 only. There is no ID Token, so the profile comes from the API ----------
    private static void AddGitHub(AuthenticationBuilder auth, AuthOptions options) =>
        auth.AddOAuth(Schemes.GitHub, oauth =>
        {
            oauth.SignInScheme = Schemes.Session;
            oauth.ClientId = options.GitHub.ClientId;
            oauth.ClientSecret = options.GitHub.ClientSecret;
            oauth.CallbackPath = "/signin-github";
            oauth.AuthorizationEndpoint = "https://github.com/login/oauth/authorize";
            oauth.TokenEndpoint = "https://github.com/login/oauth/access_token";
            oauth.UserInformationEndpoint = "https://api.github.com/user";
            oauth.UsePkce = true;
            oauth.SaveTokens = true;
            oauth.Scope.Add("read:user");
            oauth.Scope.Add("user:email");
            oauth.CorrelationCookie.SameSite = SameSiteMode.Lax;
            oauth.Events = new OAuthEvents
            {
                // The code was already exchanged for an access token; now it is used to read the profile.
                OnCreatingTicket = async context =>
                {
                    var user = await GetGitHubAsync(context.Backchannel, "https://api.github.com/user",
                        context.AccessToken!, context.HttpContext.RequestAborted);
                    var identity = context.Identity!;
                    identity.AddClaim(new Claim("sub", user.GetProperty("id").GetRawText()));
                    identity.AddClaim(new Claim("login", user.GetProperty("login").GetString()!));
                    if (user.GetProperty("name").GetString() is { Length: > 0 } name) identity.AddClaim(new Claim("name", name));
                    if (user.GetProperty("avatar_url").GetString() is { Length: > 0 } avatar) identity.AddClaim(new Claim("picture", avatar));
                    var emails = await GetGitHubAsync(context.Backchannel, "https://api.github.com/user/emails",
                        context.AccessToken!, context.HttpContext.RequestAborted);
                    foreach (var item in emails.EnumerateArray().Where(item => item.GetProperty("primary").GetBoolean()))
                    {
                        identity.AddClaim(new Claim("email", item.GetProperty("email").GetString()!));
                        identity.AddClaim(new Claim("email_verified", item.GetProperty("verified").GetBoolean() ? "true" : "false"));
                    }
                },
                OnTicketReceived = context => CompleteLogin(context, Schemes.GitHub, options),
                OnRemoteFailure = HandleRemoteFailure
            };
        });

    public static async Task<JsonElement> GetGitHubAsync(HttpClient client, string url, string accessToken, CancellationToken cancellation)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        request.Headers.UserAgent.ParseAdd("Banking-U2"); // Required by the GitHub API.
        using var response = await client.SendAsync(request, cancellation);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<JsonElement>(cancellation);
    }

    // ---------- Auth0 access tokens: signature checked with the public keys (JWKS) of the tenant ----------
    private static void AddAuth0Api(AuthenticationBuilder auth, AuthOptions options) =>
        auth.AddJwtBearer(Schemes.Auth0Jwt, jwt =>
        {
            jwt.Authority = options.Auth0Issuer; // Downloads /.well-known/openid-configuration and the JWKS.
            jwt.Audience = options.Auth0Audience;
            jwt.MapInboundClaims = false;
            jwt.TokenValidationParameters = new TokenValidationParameters
            {
                ValidateIssuerSigningKey = true,
                ValidAlgorithms = [SecurityAlgorithms.RsaSha256],
                ValidateIssuer = true,
                ValidIssuer = options.Auth0Issuer,
                ValidateAudience = true,
                ValidAudience = options.Auth0Audience,
                ValidateLifetime = true,
                RequireExpirationTime = true,
                ClockSkew = TimeSpan.FromSeconds(30),
                NameClaimType = "name"
            };
            jwt.Events = CreateJwtEvents();
        });

    private static JwtBearerEvents CreateJwtEvents() => new()
    {
        OnAuthenticationFailed = context =>
        {
            // Log only the type of failure, never the token.
            Log(context.HttpContext).LogWarning("Token rejected by {Scheme}: {Reason}", context.Scheme.Name, context.Exception.GetType().Name);
            return Task.CompletedTask;
        },
        OnChallenge = context =>
        {
            context.HandleResponse();
            var (code, message) = AuthResponses.Describe(context.AuthenticateFailure);
            return AuthResponses.UnauthorizedAsync(context.HttpContext, code, message);
        },
        OnForbidden = context => AuthResponses.ForbiddenAsync(context.HttpContext)
    };

    private static Task CompleteLogin(TicketReceivedContext context, string provider, AuthOptions options)
    {
        context.Principal = IdentityMapper.Map(context.Principal!, provider, options);
        Log(context.HttpContext).LogInformation("LOGIN completed with {Provider}", provider);
        return Task.CompletedTask;
    }

    private static Task HandleRemoteFailure(RemoteFailureContext context)
    {
        // Cancelled consent, invalid state, wrong secret, etc. The detail stays in the server log.
        Log(context.HttpContext).LogWarning("External login with {Scheme} failed: {Reason}", context.Scheme.Name, context.Failure?.Message);
        context.Response.Redirect("/?login=failed#security");
        context.HandleResponse();
        return Task.CompletedTask;
    }

    private static ILogger Log(HttpContext context) =>
        context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("BankingApp.Auth");

    private static string? ReadIssuer(string token)
    {
        try { return new JsonWebToken(token).Issuer; }
        catch (Exception) { return null; } // Malformed token: LocalJwt rejects it with 401.
    }
}
