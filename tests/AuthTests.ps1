# Security tests for the protected API. Tokens are never printed.
# Usage: sign in at http://localhost:5080, open Security, generate a token, press "Copy token" and paste it here.
param([string]$BaseUrl = 'http://localhost:5080', [string]$Token = '')
$ErrorActionPreference = 'Stop'
if (-not $Token) { $Token = Read-Host 'Paste an access token (press Enter to run only the tests without login)' }

function ConvertTo-Base64Url([string]$Text) {
    [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($Text)).TrimEnd('=').Replace('+', '-').Replace('/', '_')
}
function ConvertFrom-Base64Url([string]$Text) {
    $base64 = $Text.Replace('-', '+').Replace('_', '/')
    $base64 += '=' * ((4 - $base64.Length % 4) % 4)
    [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($base64))
}
function New-ForgedToken([string]$Algorithm, [string]$Signature) {
    $now = [DateTimeOffset]::UtcNow.ToUnixTimeSeconds()
    $header = ConvertTo-Base64Url "{`"alg`":`"$Algorithm`",`"typ`":`"JWT`"}"
    $payload = ConvertTo-Base64Url "{`"sub`":`"attacker`",`"iss`":`"$BaseUrl`",`"aud`":`"banking-api`",`"iat`":$now,`"exp`":$($now + 600),`"permissions`":[`"bank:read`",`"bank:write`"]}"
    "$header.$payload.$Signature"
}
function Get-Status([string]$Path, [string]$Bearer) {
    $headers = @{}
    if ($Bearer) { $headers.Authorization = "Bearer $Bearer" }
    try { [int](Invoke-WebRequest -Uri "$BaseUrl$Path" -Headers $headers -UseBasicParsing).StatusCode }
    catch { if ($_.Exception.Response) { [int]$_.Exception.Response.StatusCode } else { throw } }
}
$results = New-Object System.Collections.Generic.List[object]
function Test-Access([string]$Scenario, [string]$Path, [int]$Expected, [string]$Bearer = '') {
    $status = Get-Status $Path $Bearer
    $results.Add([pscustomobject]@{ Scenario = $Scenario; Request = "GET $Path"; Expected = $Expected; Received = $status
            Result = $(if ($status -eq $Expected) { 'PASS' } else { 'FAIL' }) })
}

foreach ($path in '/api/accounts', '/api/customers', '/api/transactions', '/api/loans', '/api/dashboard', '/api/secure/identity') {
    Test-Access 'No token' $path 401
}
Test-Access 'Malformed token' '/api/accounts' 401 'this-is-not-a-jwt'
Test-Access 'Forged token, alg none' '/api/accounts' 401 (New-ForgedToken 'none' '')
Test-Access 'Forged token, invented signature' '/api/accounts' 401 (New-ForgedToken 'HS256' (ConvertTo-Base64Url 'not-the-real-signature-000000000'))

if ($Token) {
    $parts = $Token.Trim().Split('.')
    $claims = ConvertFrom-Base64Url $parts[1] | ConvertFrom-Json
    $claims.sub = 'attacker'
    $modified = "$($parts[0]).$(ConvertTo-Base64Url ($claims | ConvertTo-Json -Compress)).$($parts[2])"
    $operatorStatus = if ($claims.permissions -contains 'bank:write') { 200 } else { 403 }
    Test-Access 'Valid token' '/api/accounts' 200 $Token.Trim()
    Test-Access 'Valid token' '/api/secure/identity' 200 $Token.Trim()
    Test-Access 'Permission bank:write required' '/api/secure/operator' $operatorStatus $Token.Trim()
    Test-Access 'Modified payload, original signature' '/api/accounts' 401 $modified
}
$results | Format-Table -AutoSize
$failed = @($results | Where-Object Result -eq 'FAIL').Count
if ($failed) { throw "$failed security tests failed" }
Write-Host "ALL $($results.Count) SECURITY TESTS PASSED" -ForegroundColor Green
