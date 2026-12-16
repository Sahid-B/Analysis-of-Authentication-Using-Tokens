using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.Extensions.Caching.Memory;

namespace BankingApp.Auth;

// Server-side session storage. The browser cookie only holds an encrypted session id, so the
// provider tokens never reach the browser and logout really ends the session on the server.
public sealed class SessionStore(IMemoryCache cache) : ITicketStore
{
    private static string CacheKey(string id) => $"session:{id}";

    public bool IsActive(string? id) => !string.IsNullOrEmpty(id) && cache.TryGetValue(CacheKey(id), out _);

    public async Task<string> StoreAsync(AuthenticationTicket ticket)
    {
        // The bank_sid claim is created in IdentityMapper; it links local JWTs to this session.
        var id = ticket.Principal.FindFirst(BankClaims.SessionId)?.Value
            ?? throw new InvalidOperationException("The session has no identifier");
        await RenewAsync(id, ticket);
        return id;
    }

    public Task RenewAsync(string key, AuthenticationTicket ticket)
    {
        cache.Set(CacheKey(key), ticket, ticket.Properties.ExpiresUtc ?? DateTimeOffset.UtcNow.AddMinutes(30));
        return Task.CompletedTask;
    }

    public Task<AuthenticationTicket?> RetrieveAsync(string key) =>
        Task.FromResult(cache.Get<AuthenticationTicket>(CacheKey(key)));

    public Task RemoveAsync(string key)
    {
        cache.Remove(CacheKey(key));
        return Task.CompletedTask;
    }
}
