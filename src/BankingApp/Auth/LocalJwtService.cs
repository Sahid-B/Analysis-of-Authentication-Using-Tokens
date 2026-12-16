using System.Security.Claims;
using System.Text;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace BankingApp.Auth;

public sealed record IssuedToken(string AccessToken, string TokenType, int ExpiresIn, string[] Permissions);

// Issues the JWTs of this application and defines the rules used to validate them.
public sealed class LocalJwtService(AuthOptions options)
{
    public const int DefaultLifetimeSeconds = 900;
    private const string KeyId = "banking-local-1";

    private static SymmetricSecurityKey CreateKey(AuthOptions options) =>
        new(Encoding.UTF8.GetBytes(options.JwtSigningKey)) { KeyId = KeyId };

    // "simulate" creates a correctly signed token with a wrong iss or aud, only to prove that it is rejected.
    public IssuedToken Issue(ClaimsPrincipal user, int lifetimeSeconds, string[] requestedPermissions, string? simulate = null)
    {
        // A token can never carry more permissions than the session that requests it.
        var granted = user.FindAll(BankClaims.Permission).Select(claim => claim.Value)
            .Intersect(requestedPermissions).ToArray();
        var now = DateTime.UtcNow;
        var claims = new Dictionary<string, object>
        {
            ["sub"] = user.FindFirst("sub")!.Value,
            ["name"] = user.FindFirst("name")!.Value,
            ["jti"] = Guid.NewGuid().ToString("N"),
            [BankClaims.Provider] = user.FindFirst(BankClaims.Provider)!.Value,
            [BankClaims.SessionId] = user.FindFirst(BankClaims.SessionId)!.Value,
            [BankClaims.Permission] = granted
        };
        var token = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = simulate == "wrong-issuer" ? "https://untrusted-issuer.example" : options.JwtIssuer,
            Audience = simulate == "wrong-audience" ? "another-api" : options.JwtAudience,
            IssuedAt = now,
            NotBefore = now,
            Expires = now.AddSeconds(lifetimeSeconds),
            Claims = claims,
            SigningCredentials = new SigningCredentials(CreateKey(options), SecurityAlgorithms.HmacSha256)
        });
        return new(token, "Bearer", lifetimeSeconds, granted);
    }

    public static TokenValidationParameters ValidationRules(AuthOptions options) => new()
    {
        ValidateIssuerSigningKey = true,
        IssuerSigningKey = CreateKey(options),
        ValidAlgorithms = [SecurityAlgorithms.HmacSha256], // Rejects "none" and any other algorithm.
        ValidateIssuer = true,
        ValidIssuer = options.JwtIssuer,
        ValidateAudience = true,
        ValidAudience = options.JwtAudience,
        ValidateLifetime = true,
        RequireExpirationTime = true,
        RequireSignedTokens = true,
        ClockSkew = TimeSpan.Zero, // Same machine issues and validates, so no tolerance is needed.
        NameClaimType = "name"
    };
}
