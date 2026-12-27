param([switch]$Gemini, [string]$Model)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$settings = @{}
foreach ($line in Get-Content -LiteralPath (Join-Path $root '.env') -Encoding UTF8) {
    if ($line -match '^\s*([a-zA-Z_]\w*)=(.*)$') {
        $settings[$Matches[1]] = $Matches[2].Trim().Trim('"').Trim("'")
    }
}
if ($Gemini) {
    $settings.AI_PROVIDER = 'gemini'
    if ($Model) { $settings.GEMINI_MODEL = $Model }
    if (!$settings.GEMINI_API_KEY) {
        $secure = Read-Host 'Enter your dedicated CreatorPulse Gemini key' -AsSecureString
        $pointer = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($secure)
        try { $settings.GEMINI_API_KEY = [Runtime.InteropServices.Marshal]::PtrToStringBSTR($pointer) }
        finally { [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($pointer) }
    }
}
if ($settings.AI_PROVIDER -eq 'gemini' -and (!$settings.GEMINI_API_KEY -or !$settings.GEMINI_MODEL)) {
    throw 'Configure a dedicated GEMINI_API_KEY and GEMINI_MODEL, or select AI_PROVIDER=demo.'
}
if (!$settings.AI_SERVICE_AUTH_TOKEN -or $settings.AI_SERVICE_AUTH_TOKEN.StartsWith('replace-')) {
    $bytes = New-Object byte[] 32
    [Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($bytes)
    $settings.AI_SERVICE_AUTH_TOKEN = [Convert]::ToBase64String($bytes)
}
$settings.AI_SERVICE_URL = 'http://127.0.0.1:8000'
$settings.ASPNETCORE_URLS = 'http://localhost:5078'
function Start-CreatorService($command, $arguments, $directory, $allowed) {
    $info = New-Object System.Diagnostics.ProcessStartInfo
    $info.FileName = (Get-Command $command).Source
    $info.Arguments = $arguments
    $info.WorkingDirectory = $directory
    $info.UseShellExecute = $false
    $info.CreateNoWindow = $true
    foreach ($name in @($info.EnvironmentVariables.Keys)) {
        if ($name -match '^(AI_|GEMINI_|YouTube__|Meta__|Authentication__|ConnectionStrings__|LOCAL_EMBEDDING_MODEL)') {
            $info.EnvironmentVariables.Remove($name)
        }
    }
    foreach ($name in $settings.Keys) {
        $info.EnvironmentVariables.Remove($name)
        if ($name -match $allowed) { $info.EnvironmentVariables[$name] = $settings[$name] }
    }
    $process = [System.Diagnostics.Process]::Start($info)
    Write-Host "$command started with PID $($process.Id)"
    return $process
}
function Wait-CreatorService($process, $url) {
    $deadline = (Get-Date).AddMinutes(8)
    while ((Get-Date) -lt $deadline) {
        if ($process.HasExited) { throw "Service exited before becoming ready at $url" }
        try {
            $response = Invoke-WebRequest -UseBasicParsing -Uri $url -TimeoutSec 8
            if ($response.StatusCode -eq 200) { Write-Host "Ready at $url"; return }
        } catch { Start-Sleep -Seconds 2 }
    }
    throw "Startup timed out at $url"
}
$started = @()
try {
    $started += Start-CreatorService python.exe '-m uvicorn app.main:app --host 127.0.0.1 --port 8000 --no-access-log' "$root\ai-service" '^(AI_PROVIDER|LOCAL_EMBEDDING_MODEL|AI_SERVICE_AUTH_TOKEN|GEMINI_API_KEY|GEMINI_MODEL)$'
    Wait-CreatorService $started[-1] 'http://127.0.0.1:8000/health'
    $started += Start-CreatorService dotnet.exe 'run --no-launch-profile' "$root\backend\src\CreatorPulse.API" '^(ASPNETCORE_|ConnectionStrings__|Frontend__|YouTube__|Meta__|Sync__|Watchlist__|AI_SERVICE_)'
    Wait-CreatorService $started[-1] 'http://localhost:5078/health'
    $started += Start-CreatorService node.exe 'node_modules/@angular/cli/bin/ng.js serve --host localhost --proxy-config proxy.conf.json' "$root\frontend\creatorpulse-web" '^$'

    Wait-CreatorService $started[-1] 'http://localhost:4200/'
} catch {
    foreach ($service in $started) {
        if (!$service.HasExited) { Stop-Process -Id $service.Id -ErrorAction SilentlyContinue }
    }
    throw
} finally {
    $settings.Clear()
}
