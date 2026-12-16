# Functional tests of the original application, now executed with a Bearer token.
# The token must belong to an operator (bank:write): sign in, open Security and press "Copy token".
param([string]$BaseUrl = 'http://localhost:5080', [string]$Token = '')
$ErrorActionPreference = 'Stop'
if (-not $Token) { $Token = Read-Host 'Paste an operator access token' }
$headers = @{ Authorization = "Bearer $($Token.Trim())" }
function Api([string]$Path, [string]$Method = 'GET', $Body = $null) {
    $argsApi = @{ Uri = "$BaseUrl/api/$Path"; Method = $Method; Headers = $headers; ContentType = 'application/json' }
    if ($null -ne $Body) { $argsApi.Body = ConvertTo-Json $Body -Depth 8 }
    # Invoke-RestMethod may send an array to the pipeline as a single object.
    foreach ($item in (Invoke-RestMethod @argsApi)) { $item }
}
function Assert($Condition, [string]$Message) { if (-not $Condition) { throw "FAILED: $Message" }; Write-Host "OK: $Message" }
function ExpectFailure([scriptblock]$Action, [string]$Pattern) {
    try { & $Action | Out-Null } catch {
        $detail = "$($_.ErrorDetails.Message)"
        # Windows PowerShell 5.1 sometimes leaves ErrorDetails empty: read the response body.
        if (-not $detail -and $_.Exception.Response) {
            try {
                $stream = $_.Exception.Response.GetResponseStream()
                if ($stream.CanSeek) { $stream.Position = 0 }
                $detail = (New-Object System.IO.StreamReader($stream)).ReadToEnd()
            } catch { }
        }
        if ($detail -match $Pattern -or $_.Exception.Message -match $Pattern) { return }
        throw
    }
    throw "An error was expected: $Pattern"
}
Write-Host 'These tests create demonstration customers, accounts and movements.'
Api 'provider/false' 'POST' | Out-Null
# Each run starts with the provider available. Wait in case the circuit was left OPEN by a demonstration.
Start-Sleep -Seconds 11
$inputCustomer = @{ firstName = 'Test'; lastName = 'CRUD'; email = "test-$([Guid]::NewGuid().ToString('N'))@example.com"; city = 'Quito' }
$created = Api 'customers' 'POST' $inputCustomer
Assert ($created.id -gt 0) 'Create customer'
$inputCustomer.city = 'Guayaquil'
Api "customers/$($created.id)" 'PUT' $inputCustomer | Out-Null
$updated = @(Api 'customers') | Where-Object customer_id -eq $created.id
Assert ($updated.city -eq 'Guayaquil') 'Edit and query customer'
Api "customers/$($created.id)" 'DELETE' | Out-Null
Assert (-not (@(Api 'customers') | Where-Object customer_id -eq $created.id)) 'Logical deletion'
$demo = Api 'demo/concurrency' 'POST'
Assert (@($demo.attempts | Where-Object success).Count -eq 1) 'Concurrency: exactly one COMMIT'
Assert (@($demo.attempts | Where-Object { -not $_.success }).Count -eq 1) 'Concurrency: one rejection'
Assert ($demo.balances[0].balance -eq 20) 'Isolation: source balance 20'
Assert (($demo.balances | Measure-Object balance -Sum).Sum -eq 100) 'Consistency: total preserved'
$source = [int]$demo.accounts[0]; $destination = [int]$demo.accounts[1]
$request = @{ fromAccountId = $source; toAccountId = $destination; amount = 1; simulateError = $true }
$before = @(Api 'accounts') | Where-Object account_id -in $demo.accounts
$beforeStats = (Api 'dashboard')[0]
ExpectFailure { Api 'transfers' 'POST' $request } 'ROLLBACK'
$after = @(Api 'accounts') | Where-Object account_id -in $demo.accounts
Assert ((ConvertTo-Json $before -Compress) -eq (ConvertTo-Json $after -Compress)) 'Atomicity: the error does not change balances'
Assert (((Api 'dashboard')[0]).transactions -eq $beforeStats.transactions) 'Atomicity: no partial movement'
$request.simulateError = $false
$transfer = Api 'transfers' 'POST' $request
Assert ($transfer.status -eq 'COMMIT' -and $transfer.observers.Count -eq 2) 'COMMIT and two observers'
$savedHeaders = $headers; $headers = @{}
ExpectFailure { Api 'transfers' 'POST' $request } 'Authentication is required'
$headers = $savedHeaders
Write-Host 'OK: transfers without a token are rejected'
Api 'provider/true' 'POST' | Out-Null
1..3 | ForEach-Object { ExpectFailure { Api 'transfers' 'POST' $request } 'External provider' }
Assert ((Api 'circuit').state -eq 'OPEN') 'Circuit Breaker OPEN after three failures'
$callsBefore = (Api 'provider').calls
ExpectFailure { Api 'transfers' 'POST' $request } 'OPEN'
Assert ((Api 'provider').calls -eq $callsBefore) 'OPEN prevents a call to the provider'
Start-Sleep -Seconds 11
ExpectFailure { Api 'transfers' 'POST' $request } 'External provider'
Assert ((Api 'circuit').state -eq 'OPEN') 'HALF-OPEN returns to OPEN if the provider keeps failing'
Api 'provider/false' 'POST' | Out-Null
Start-Sleep -Seconds 11
$recovered = Api 'transfers' 'POST' $request
$circuit = Api 'circuit'
Assert ($circuit.state -eq 'CLOSED') 'Recovery HALF-OPEN -> CLOSED'
Assert (($circuit.history -join ' ') -match 'HALF-OPEN') 'The history records HALF-OPEN'
Write-Host "ALL TESTS PASSED. Movement to verify durability: $($recovered.transactionId)"
