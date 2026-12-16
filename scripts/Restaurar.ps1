param([string]$File = 'backups/BD_BosquezFelixRommelSahid.backup', [string]$Database = 'banking_restored')
$ErrorActionPreference = 'Stop'
Set-Location (Split-Path $PSScriptRoot -Parent)
if ($Database -notmatch '^[a-z][a-z0-9_]+$') { throw 'Invalid database name' }
if (-not (Test-Path -LiteralPath $File)) { throw 'The backup does not exist' }
docker compose cp $File 'postgres:/tmp/restore.backup'
if ($LASTEXITCODE -ne 0) { throw 'The copy failed' }
# An existing database is never deleted. If it exists, createdb fails and the script stops.
docker compose exec -T postgres createdb -U banking $Database
if ($LASTEXITCODE -ne 0) { throw 'The database was not created; choose a new name' }
docker compose exec -T postgres pg_restore -U banking -d $Database --exit-on-error /tmp/restore.backup
if ($LASTEXITCODE -ne 0) { throw 'pg_restore failed' }
Write-Host "Restore verified in $Database. Query it with psql or pgAdmin."
