$ErrorActionPreference = 'Stop'
Push-Location (Split-Path $PSScriptRoot)
try {
    dotnet build backend/src/CreatorPulse.API
    if ($LASTEXITCODE -ne 0) { throw 'Build failed.' }
    python -u scripts/smoke.py --playwright
    if ($LASTEXITCODE -ne 0) { throw 'Browser verification failed.' }
} finally {
    Pop-Location
}
