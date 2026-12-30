param([switch]$Tour,[switch]$Visible)
$ErrorActionPreference = 'Stop'
Push-Location (Split-Path $PSScriptRoot)
try {
    dotnet build backend/src/CreatorPulse.API
    if ($LASTEXITCODE -ne 0) { throw 'Build failed.' }
    npm.cmd --prefix frontend/creatorpulse-web run build
    if ($LASTEXITCODE -ne 0) { throw 'Angular build failed.' }
    if (!$env:PLAYWRIGHT_CHANNEL) {
        node frontend/creatorpulse-web/node_modules/@playwright/test/cli.js install firefox
        if ($LASTEXITCODE) { throw 'Playwright Firefox installation failed.' }
    }
    if ($Visible) { $env:VISIBLE_TOUR = '1' }
    if ($Tour) { python -u scripts/smoke.py --compiled --tour }
    else { python -u scripts/smoke.py --compiled --playwright }
    if ($LASTEXITCODE -ne 0) { throw 'Browser verification failed.' }
} finally {
    if ($Visible) { Remove-Item Env:VISIBLE_TOUR -ErrorAction SilentlyContinue }
    Pop-Location
}
