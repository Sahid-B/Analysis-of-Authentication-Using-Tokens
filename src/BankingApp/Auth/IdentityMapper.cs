using System.Security.Claims;

namespace BankingApp.Auth;

// Converts the profile returned by each provider into one common identity for the application.
public static class IdentityMapper
{
    public static ClaimsPrincipal Map(ClaimsPrincipal external, string provider, AuthOptions options)
    {
        string? Value(string type) => external.FindFirst(type)?.Value;
        var subject = Value("sub") ?? throw new InvalidOperationException("The provider did not return a subject");
        var email = Value("email");
        var emailVerified = string.Equals(Value("email_verified"), "true", StringComparison.OrdinalIgnoreCase);
        var login = Value("login");

        // The subject is prefixed because two providers could use the same identifier.
        var claims = new List<Claim>
        {
            new("sub", $"{provider.ToLowerInvariant()}|{subject}"),
            new("name", Value("name") ?? login ?? email ?? subject),
            new("email_verified", emailVerified ? "true" : "false"),
            new(BankClaims.Provider, provider),
            new(BankClaims.SessionId, Guid.NewGuid().ToString("N"))
        };
        if (email is not null) claims.Add(new("email", email));
        if (login is not null) claims.Add(new("login", login));
        if (Value("picture") is { } picture) claims.Add(new("picture", picture));

        // Least privilege: every signed-in user can read; only listed operators can write.
        // An email is trusted only if the provider verified it. GitHub accounts may use github:<login>.
        claims.Add(new(BankClaims.Permission, Permissions.Read));
        var isOperator = (emailVerified && email is not null && options.Operators.Contains(email))
            || (provider == Schemes.GitHub && login is not null && options.Operators.Contains($"github:{login}"));
        if (isOperator) claims.Add(new(BankClaims.Permission, Permissions.Write));

        return new ClaimsPrincipal(new ClaimsIdentity(claims, provider, "name", "role"));
    }
}
