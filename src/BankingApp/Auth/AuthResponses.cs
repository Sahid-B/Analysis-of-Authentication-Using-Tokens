using Microsoft.IdentityModel.Tokens;

namespace BankingApp.Auth;

// Uniform JSON bodies for 401 (who are you?) and 403 (you may not do this).
public static class AuthResponses
{
    public static Task UnauthorizedAsync(HttpContext context, string code, string message)
    {
        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        context.Response.Headers.WWWAuthenticate = code == "missing_credentials"
            ? "Bearer" : "Bearer error=\"invalid_token\"";
        return context.Response.WriteAsJsonAsync(new { status = 401, code, error = message });
    }

    public static Task ForbiddenAsync(HttpContext context)
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        return context.Response.WriteAsJsonAsync(new
        {
            status = 403,
            code = "insufficient_permissions",
            error = "The identity is valid, but it does not have the permission required by this resource"
        });
    }

    // Explains which validation rule failed without returning internal details.
    public static (string Code, string Message) Describe(Exception? failure) => failure switch
    {
        null => ("missing_credentials", "Authentication is required: sign in or send a Bearer token"),
        SecurityTokenExpiredException => ("token_expired", "The token has expired (exp)"),
        SecurityTokenInvalidSignatureException => ("invalid_signature", "The token signature is not valid"),
        SecurityTokenInvalidIssuerException => ("invalid_issuer", "The token issuer (iss) is not trusted"),
        SecurityTokenInvalidAudienceException => ("invalid_audience", "The token was not issued for this API (aud)"),
        SecurityTokenInvalidAlgorithmException => ("invalid_algorithm", "The signing algorithm is not accepted"),
        SessionEndedException => ("session_ended", "The session that issued this token was closed"),
        _ => ("invalid_token", "The token is malformed or could not be validated")
    };
}

public sealed class SessionEndedException() : Exception("The session was closed");
