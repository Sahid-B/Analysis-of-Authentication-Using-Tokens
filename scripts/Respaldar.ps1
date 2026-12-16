param([string]$Name = 'BD_BosquezFelixRommelSahid.backup')
$ErrorActionPreference = 'Stop'
Set-Location (Split-Path $PSScriptRoot -Parent)
if ($Name -notmatch '^[A-Za-z0-9_.-]+\.backup$') { throw 'Use a simple name ending in .backup' }
New-Item -ItemType Directory -Path 'backups' -Force | Out-Null
# The binary is copied without PowerShell redirection to avoid corrupting the backup.
docker compose exec -T postgres pg_dump -U banking -d banking_system -F c -f /tmp/banking.backup
if ($LASTEXITCODE -ne 0) { throw 'pg_dump failed' }
docker compose cp "postgres:/tmp/banking.backup" "backups/$Name"
if ($LASTEXITCODE -ne 0) { throw 'Copying the backup failed' }
Write-Host "Backup ready: backups/$Name"
