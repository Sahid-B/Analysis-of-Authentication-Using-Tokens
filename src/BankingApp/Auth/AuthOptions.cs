namespace BankingApp.Auth;

// Names of the authentication schemes registered in AuthenticationSetup.cs.
public static class Schemes
{
    public const string Smart = "Smart";         // Chooses one of the three schemes below for each request.
    public const string Session = "Session";     // Encrypted HttpOnly cookie plus server-side session.
    public const string LocalJwt = "LocalJwt";   // JWT issued by this application (HS256).
    public const string Auth0Jwt = "Auth0Jwt";   // Access token issued by Auth0 for this API (RS256).
    public const string Google = "Google";       // OpenID Connect login.
    public const string GitHub = "GitHub";       // OAuth 2.0 login.
    public const string Auth0 = "Auth0";         // OpenID Connect login.
}

// Permissions are also the names of the authorization policies that the endpoints require.
public static class Permissions
{
    public const string Read = "bank:read";
    public const string Write = "bank:write";
    public static readonly string[] All = [Read, Write];
}

public static class BankClaims
{
    public const string Permission = "permissions"; // Same claim name that Auth0 RBAC uses.
    public const string Provider = "provider";
    public const string SessionId = "bank_sid";
}

public sealed record OAuthClient(string ClientId, string ClientSecret)
{
    public bool IsConfigured => ClientId.Length > 0 && ClientSecret.Length > 0;
}

// Every value comes from environment variables (.env -> docker-compose.yml). Nothing is hard-coded.
public sealed class AuthOptions
{
    public required OAuthClient Google { get; init; }
    public required OAuthClient GitHub { get; init; }
    public required OAuthClient Auth0 { get; init; }
    public required string Auth0Domain { get; init; }
    public required string Auth0Audience { get; init; }
    public required string JwtSigningKey { get; init; }
    public required string JwtIssuer { get; init; }
    public required string JwtAudience { get; init; }
    public required IReadOnlySet<string> Operators { get; init; }

    public string Auth0Issuer => $"https://{Auth0Domain}/";
    public bool Auth0ApiConfigured => Auth0Domain.Length > 0 && Auth0Audience.Length > 0;
    public bool Auth0LoginConfigured => Auth0ApiConfigured && Auth0.IsConfigured;

    public static AuthOptions Load(IConfiguration configuration)
    {
        string Get(string key, string fallback = "")
        {
            var value = configuration[$"Auth:{key}"]?.Trim();
            return string.IsNullOrEmpty(value) ? fallback : value;
        }
        var options = new AuthOptions
        {
            Google = new(Get("Google:ClientId"), Get("Google:ClientSecret")),
            GitHub = new(Get("GitHub:ClientId"), Get("GitHub:ClientSecret")),
            Auth0 = new(Get("Auth0:ClientId"), Get("Auth0:ClientSecret")),
            Auth0Domain = Get("Auth0:Domain").Replace("https://", "", StringComparison.OrdinalIgnoreCase).TrimEnd('/'),
            Auth0Audience = Get("Auth0:Audience"),
            JwtSigningKey = Get("Jwt:SigningKey"),
            JwtIssuer = Get("Jwt:Issuer", "http://localhost:5080"),
            JwtAudience = Get("Jwt:Audience", "banking-api"),
            Operators = Get("Operators").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .ToHashSet(StringComparer.OrdinalIgnoreCase)
        };
        // HS256 needs a key of at least 256 bits. The application refuses to start with a weak key.
        if (System.Text.Encoding.UTF8.GetByteCount(options.JwtSigningKey) < 32)
            throw new InvalidOperationException("JWT_SIGNING_KEY is missing or shorter than 32 bytes. Run scripts/Preparar.ps1.");
        return options;
    }
}
