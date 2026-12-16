using BankingApp.Domain;

namespace BankingApp.Services;

// ================ SOLID D applied here: business logic depends on contracts, not on PostgreSQL or HTTP ================
public sealed class TransferService(ITransferRepository repository, ITransferAuthorizer authorizer,
    IEnumerable<ITransferObserver> observers, ILogger<TransferService> logger) : ITransferService
{
    public async Task<TransferResult> TransferAsync(TransferRequest request, string actor)
    {
        if (request.FromAccountId == request.ToAccountId || request.FromAccountId <= 0 || request.ToAccountId <= 0)
            throw new BusinessException("Select two different accounts");
        if (request.Amount <= 0 || request.Amount != decimal.Round(request.Amount, 2) || request.Amount > 9999999999999.99m)
            throw new BusinessException("The amount must be positive and have at most two decimal places");
        // The external service only authorizes: it does NOT move money outside PostgreSQL.
        await authorizer.AuthorizeAsync(request);
        var id = await repository.ExecuteAsync(request);
        var transfer = new TransferEvent(id, request.FromAccountId, request.ToAccountId, request.Amount);
        var results = new List<string>();
        // ================ Observer and SOLID O applied here: observers are added without changing the flow ================
        // Published AFTER COMMIT: a notification failure does not revert or repeat the money movement.
        foreach (var observer in observers)
        {
            try { results.Add(await observer.OnConfirmedAsync(transfer)); }
            catch (Exception ex) { logger.LogError(ex, "Observer failed for confirmed transfer {Id}", id); results.Add("Warning: an observer failed; the transfer is already confirmed"); }
        }
        return new(id, "COMMIT", results);
    }
}

// ================ Proxy applied here: HTTP client -> TransferProxy -> real TransferService ================
public sealed class TransferProxy(TransferService realService, ILogger<TransferProxy> logger) : ITransferService
{
    public Task<TransferResult> TransferAsync(TransferRequest request, string actor)
    {
        if (string.IsNullOrWhiteSpace(actor) || actor.Length > 80) throw new BusinessException("The operator must be identified (1 to 80 characters)");
        logger.LogInformation("PROXY: operator {Actor}, date {Date}, account {Account}", actor, DateTimeOffset.UtcNow, request.FromAccountId);
        return realService.TransferAsync(request, actor);
    }
}

// ================ SOLID L applied here: both observers fulfil the same interchangeable contract ================
public sealed class AuditObserver(ILogger<AuditObserver> logger) : ITransferObserver
{
    public Task<string> OnConfirmedAsync(TransferEvent transfer)
    {
        logger.LogInformation("AUDIT OBSERVER: transfer {Id}, amount {Amount}", transfer.TransactionId, transfer.Amount);
        return Task.FromResult($"Audit: movement #{transfer.TransactionId} recorded in the logs");
    }
}
public sealed class NotificationObserver(ILogger<NotificationObserver> logger) : ITransferObserver
{
    public Task<string> OnConfirmedAsync(TransferEvent transfer)
    {
        logger.LogInformation("NOTIFICATION OBSERVER: account {Account} received {Amount}", transfer.ToAccountId, transfer.Amount);
        return Task.FromResult($"Notification: account {transfer.ToAccountId} received {transfer.Amount:0.00}");
    }
}
