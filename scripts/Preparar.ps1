$ErrorActionPreference = 'Stop'
Set-Location (Split-Path $PSScriptRoot -Parent)
# ================ Local configuration is generated here, without secrets in the source code ================
function New-Secret([int]$Bytes) {
    $buffer = New-Object byte[] $Bytes
    $generator = [System.Security.Cryptography.RandomNumberGenerator]::Create()
    try { $generator.GetBytes($buffer) } finally { $generator.Dispose() }
    return [BitConverter]::ToString($buffer).Replace('-', '')
}
$envPath = Join-Path (Get-Location) '.env'
if (-not (Test-Path -LiteralPath $envPath)) { Copy-Item -LiteralPath '.env.example' -Destination $envPath }
$lines = [System.Collections.Generic.List[string]][System.IO.File]::ReadAllLines($envPath)
# Existing values are kept. Only missing secrets are generated.
foreach ($name in 'POSTGRES_PASSWORD', 'JWT_SIGNING_KEY') {
    $index = $lines.FindIndex([Predicate[string]] { param($line) $line.StartsWith("$name=") })
    if ($index -lt 0) { $lines.Add("$name=$(New-Secret 32)") }
    elseif ($lines[$index].Trim() -eq "$name=") { $lines[$index] = "$name=$(New-Secret 32)" }
}
# UTF-8 without BOM, so Docker Compose reads the first line correctly.
[System.IO.File]::WriteAllLines($envPath, $lines, (New-Object System.Text.UTF8Encoding($false)))
Write-Host '.env ready. Do not commit it or include it in the ZIP file.'
foreach ($name in 'GOOGLE_CLIENT_ID', 'GOOGLE_CLIENT_SECRET', 'GITHUB_CLIENT_ID', 'GITHUB_CLIENT_SECRET', 'AUTH0_DOMAIN', 'AUTH0_CLIENT_ID', 'AUTH0_CLIENT_SECRET', 'AUTH0_AUDIENCE') {
    if (-not ($lines | Where-Object { $_ -match "^$name=\S" })) { Write-Warning "$name is empty: that provider will appear as not configured." }
}
