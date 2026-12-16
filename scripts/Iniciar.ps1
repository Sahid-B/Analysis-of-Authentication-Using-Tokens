$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path $PSScriptRoot -Parent
& (Join-Path $PSScriptRoot 'Preparar.ps1')
docker info --format '{{.ServerVersion}}' | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'Open Docker Desktop and wait until the engine is ready.' }
# Docker BuildKit on Windows may reject paths with accented characters in gRPC session keys.
# The code stays in the original folder; only the build context is temporary.
$buildRoot = Join-Path ([System.IO.Path]::GetTempPath()) ('banking-u2-build-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $buildRoot | Out-Null
try {
    Copy-Item -LiteralPath (Join-Path $projectRoot 'Dockerfile') -Destination $buildRoot
    Copy-Item -LiteralPath (Join-Path $projectRoot '.dockerignore') -Destination $buildRoot
    # Copy only source code: no dependencies, secrets or backups.
    robocopy (Join-Path $projectRoot 'src') (Join-Path $buildRoot 'src') /E /XD bin obj /NFL /NDL /NJH /NJS /NP | Out-Null
    if ($LASTEXITCODE -ge 8) { throw 'The Docker context could not be prepared' }
    Set-Location -LiteralPath $buildRoot
    docker build --build-arg PROJECT=BankingApp -t banking-u2-app:local .
    if ($LASTEXITCODE -ne 0) { throw 'The application image failed' }
    docker build --build-arg PROJECT=ExternalService -t banking-u2-external-service:local .
    if ($LASTEXITCODE -ne 0) { throw 'The provider image failed' }
    Set-Location -LiteralPath $projectRoot
    docker compose up -d --no-build
    if ($LASTEXITCODE -ne 0) { throw 'The containers could not be started' }
    docker compose ps
    Write-Host 'Application ready. Open http://localhost:5080 (or the APP_PORT of your .env).'
} finally {
    Set-Location -LiteralPath $projectRoot
    $resolvedBuild = [System.IO.Path]::GetFullPath($buildRoot)
    $resolvedTemp = [System.IO.Path]::GetFullPath([System.IO.Path]::GetTempPath())
    if ($resolvedBuild.StartsWith($resolvedTemp, [StringComparison]::OrdinalIgnoreCase) -and
        (Split-Path $resolvedBuild -Leaf) -like 'banking-u2-build-*') {
        Remove-Item -LiteralPath $resolvedBuild -Recurse -Force
    }
}
