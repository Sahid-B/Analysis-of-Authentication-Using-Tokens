using System.Security.Claims;
using BankingApp.Auth;
using BankingApp.Data;
using BankingApp.Domain;
using BankingApp.Services;
using Npgsql;

var builder = WebApplication.CreateBuilder(args);
// ================ Authentication: Google, GitHub, Auth0 and JWT (see the Auth folder) ================
builder.Services.AddBankingAuthentication(AuthOptions.Load(builder.Configuration));
// ================ Dependency Inversion applied here through contract injection ================
builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(builder.Configuration.GetConnectionString("Banking")
    ?? throw new InvalidOperationException("ConnectionStrings__Banking is missing")));
builder.Services.AddSingleton<BankRepository>();
builder.Services.AddSingleton<ICustomerRepository>(sp => sp.GetRequiredService<BankRepository>());
builder.Services.AddSingleton<IBankQueries>(sp => sp.GetRequiredService<BankRepository>());
builder.Services.AddSingleton<ITransferRepository>(sp => sp.GetRequiredService<BankRepository>());
builder.Services.AddSingleton<CircuitBreaker>();
builder.Services.AddHttpClient("provider", client =>
{
    client.BaseAddress = new Uri(builder.Configuration["ExternalServiceUrl"] ?? "http://external-service:8080/");
    client.Timeout = TimeSpan.FromSeconds(3);
});
builder.Services.AddSingleton<ITransferAuthorizer, ProviderAdapter>();
builder.Services.AddSingleton<ITransferObserver, AuditObserver>();
builder.Services.AddSingleton<ITransferObserver, NotificationObserver>();
builder.Services.AddSingleton<TransferService>();
builder.Services.AddSingleton<ITransferService, TransferProxy>();
var app = builder.Build();
// ================ Controlled error handling that does not expose credentials ================
app.Use(async (context, next) =>
{
    try { await next(context); }
    catch (Exception ex)
    {
        var (status, message) = ex switch
        {
            BusinessException => (400, ex.Message),
            DependencyException => (503, ex.Message),
            PostgresException pg when pg.SqlState == "23505" => (409, "A record with that email or identifier already exists"),
            PostgresException pg when pg.SqlState is "23503" or "23514" or "22001" or "22003" => (400, "The data violates a relationship, constraint or allowed length"),
            BadHttpRequestException => (400, "Check the format of the submitted data"),
            _ => (500, "The operation could not be completed. Check the server logs")
        };
        context.Response.StatusCode = status;
        app.Logger.LogWarning("Operation rejected: {Type}", ex.GetType().Name);
        if (status == 500) app.Logger.LogError(ex, "Unexpected error");
        await context.Response.WriteAsJsonAsync(new { error = message });
    }
});
// ================ Security headers for the web interface ================
app.Use(async (context, next) =>
{
    var headers = context.Response.Headers;
    headers.ContentSecurityPolicy = "default-src 'self'; img-src 'self' https: data:; object-src 'none'; base-uri 'self'; frame-ancestors 'none'";
    headers.XContentTypeOptions = "nosniff";
    headers["Referrer-Policy"] = "no-referrer";
    await next(context);
});
app.UseDefaultFiles(); app.UseStaticFiles();
// ================ Who is the user? (401) and what may the user do? (403) ================
app.UseAuthentication();
app.UseAuthorization();
app.MapAuthEndpoints();
// Every banking endpoint belongs to one of these two groups, so none is left unprotected by mistake.
var read = app.MapGroup("/api").RequireAuthorization(Permissions.Read);
var write = app.MapGroup("/api").RequireAuthorization(Permissions.Write);
app.MapGet("/health", async (NpgsqlDataSource source) => { await using var cmd = source.CreateCommand("SELECT 1"); await cmd.ExecuteScalarAsync(); return Results.Ok(new { status = "ok" }); });
read.MapGet("/dashboard", (IBankQueries queries) => queries.DashboardAsync());
read.MapGet("/customers", (ICustomerRepository repository) => repository.ListAsync());
write.MapPost("/customers", async (CustomerInput input, ICustomerRepository repository) =>
{ ValidateCustomer(input); var id = await repository.CreateAsync(input); return Results.Created($"/api/customers/{id}", new { id }); });
write.MapPut("/customers/{id:int}", async (int id, CustomerInput input, ICustomerRepository repository) =>
{ ValidateCustomer(input); await repository.UpdateAsync(id, input); return Results.Ok(new { message = "Customer updated" }); });
write.MapDelete("/customers/{id:int}", async (int id, ICustomerRepository repository) =>
{ await repository.DeleteAsync(id); return Results.Ok(new { message = "Customer logically deleted; history preserved" }); });
read.MapGet("/accounts", (IBankQueries queries) => queries.AccountsAsync());
read.MapGet("/transactions", (IBankQueries queries) => queries.TransactionsAsync());
read.MapGet("/loans", (IBankQueries queries) => queries.LoansAsync());
write.MapPost("/transfers", (TransferRequest request, ClaimsPrincipal user, ITransferService service) =>
    service.TransferAsync(request, AuthEndpoints.Actor(user)));
read.MapGet("/circuit", (CircuitBreaker circuit) => circuit.Snapshot());
read.MapGet("/provider", async (IHttpClientFactory clients) =>
{ using var response = await clients.CreateClient("provider").GetAsync("status"); response.EnsureSuccessStatusCode(); return Results.Content(await response.Content.ReadAsStringAsync(), "application/json"); });
write.MapPost("/provider/{failing:bool}", async (bool failing, IHttpClientFactory clients) =>
{ using var response = await clients.CreateClient("provider").PostAsync($"mode/{failing.ToString().ToLowerInvariant()}", null); response.EnsureSuccessStatusCode(); return Results.Ok(new { failing }); });

// ================ Concurrency demonstration: two connections compete for the same balance ================
write.MapPost("/demo/concurrency", async (NpgsqlDataSource source, ITransferService service) =>
{
    await using var connection = await source.OpenConnectionAsync();
    await using var setup = await connection.BeginTransactionAsync();
    await using var customer = new NpgsqlCommand("INSERT INTO customer(first_name,last_name,email,city) VALUES('Demo','Concurrency',$1,'Quito') RETURNING customer_id", connection, setup);
    customer.Parameters.AddWithValue($"demo-{Guid.NewGuid():N}@example.com");
    var customerId = (int)(await customer.ExecuteScalarAsync())!;
    var ids = new List<int>();
    for (var i = 0; i < 3; i++)
    {
        await using var cmd = new NpgsqlCommand("INSERT INTO account(account_number,customer_id,branch_id,account_type,opening_balance,balance,status,opened_date) VALUES($1,$2,1,'Savings',$3,$3,'Active',CURRENT_DATE) RETURNING account_id", connection, setup);
        cmd.Parameters.AddWithValue($"DEMO-{Guid.NewGuid():N}"[..30]); cmd.Parameters.AddWithValue(customerId); cmd.Parameters.AddWithValue(i == 0 ? 100m : 0m);
        ids.Add((int)(await cmd.ExecuteScalarAsync())!);
    }
    await setup.CommitAsync();
    var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    async Task<object> Attempt(int destination)
    {
        await start.Task;
        try { var result = await service.TransferAsync(new(ids[0], destination, 80m), "Concurrent demo"); return new { destination, success = true, message = result.Status }; }
        catch (Exception ex) when (ex is BusinessException or DependencyException) { return new { destination, success = false, message = ex.Message }; }
    }
    var first = Attempt(ids[1]); var second = Attempt(ids[2]); start.SetResult();
    var attempts = await Task.WhenAll(first, second);
    var repository = new BankRepository(source, app.Services.GetRequiredService<ILogger<BankRepository>>());
    return Results.Ok(new { initialBalance = 100, amountEach = 80, accounts = ids,
        attempts, balances = await repository.QueryAsync("SELECT account_id,balance FROM account WHERE customer_id=$1 ORDER BY account_id", customerId),
        explanation = "FOR UPDATE serializes access to the balance: there must be one COMMIT and one rejection due to insufficient funds; final source balance 20. If the provider is failing, restore it before trying again." });
});
app.Run();

static void ValidateCustomer(CustomerInput input)
{
    if (string.IsNullOrWhiteSpace(input.FirstName) || input.FirstName.Trim().Length > 50 ||
        string.IsNullOrWhiteSpace(input.LastName) || input.LastName.Trim().Length > 50 ||
        string.IsNullOrWhiteSpace(input.Email) || input.Email.Length > 120 || !System.Net.Mail.MailAddress.TryCreate(input.Email, out _) ||
        string.IsNullOrWhiteSpace(input.City) || input.City.Trim().Length > 60)
        throw new BusinessException("First and last name: 1-50 characters; valid email: up to 120; city: 1-60");
}
