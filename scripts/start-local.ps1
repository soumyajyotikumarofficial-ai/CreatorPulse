param([switch]$RefreshComments, [switch]$Compiled, [ValidateSet("Debug","Release")][string]$BuildConfiguration="Debug", [switch]$Gemini, [string]$Model, [ValidateRange(30,1800)][int]$TimeoutSeconds = 600)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
if (!(Test-Path "$root\.env")) { [IO.File]::Copy("$root\.env.example", "$root\.env", $false) }
foreach ($endpoint in [Net.NetworkInformation.IPGlobalProperties]::GetIPGlobalProperties().GetActiveTcpListeners()) {
    if ($endpoint.Port -in 8000,5078,4200) { throw "Port $($endpoint.Port) is busy. Check Get-NetTCPConnection -LocalPort $($endpoint.Port) before restarting." }
}
$settings = @{}
foreach ($line in Get-Content -LiteralPath (Join-Path $root '.env') -Encoding UTF8) {
    if ($line -match '^\s*([a-zA-Z_]\w*)=(.*)$') {
        $settings[$Matches[1]] = $Matches[2].Trim().Trim('"').Trim("'")
    }
}
if (Test-Path -LiteralPath "$root\artifacts\pg-local\user\migrated") {
    $pg = Join-Path $root 'artifacts\pg-local\user'
    $bin = if ($env:PG_BIN) { $env:PG_BIN } else { 'C:\Program Files\PostgreSQL\16\bin' }
    & "$bin\pg_ctl.exe" status -D "$pg\data" *> $null
    if ($LASTEXITCODE -ne 0) {
        & "$bin\pg_ctl.exe" start -D "$pg\data" -o '-h 127.0.0.1 -p 55433' -l "$pg\server.log" -w
        if ($LASTEXITCODE -ne 0) { throw 'Local PostgreSQL failed to start.' }
    }
    $settings.ConnectionStrings__DefaultConnection = 'Host=127.0.0.1;Port=55433;Database=creatorpulse;Username=creatorpulse_app;Timezone=UTC;Timeout=180;Command Timeout=180;Password=' + [IO.File]::ReadAllText("$pg\app-password").Trim()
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
if ($Compiled) {
    if (!(Test-Path "$root/frontend/creatorpulse-web/dist/creatorpulse-web/browser/index.html") -or
        !(Test-Path "$root/backend/src/CreatorPulse.API/bin/$BuildConfiguration/net10.0/CreatorPulse.API.dll")) {
        throw 'Build Angular and the .NET API before using -Compiled.'
    }
    if ($settings.ASPNETCORE_ENVIRONMENT -ne 'Development') { throw 'Compiled local preview is only available in Development.' }
    $settings.ASPNETCORE_URLS = 'http://localhost:5078;http://localhost:4200'
    $settings.StudioPreview = 'true'
}
function Start-CreatorService($command, $arguments, $directory, $allowed) {
    $info = New-Object System.Diagnostics.ProcessStartInfo
    $info.FileName = (Get-Command $command).Source
    $info.Arguments = $arguments
    $info.WorkingDirectory = $directory
    $info.UseShellExecute = $false
    $info.CreateNoWindow = $true
    $info.WindowStyle = [System.Diagnostics.ProcessWindowStyle]::Hidden
    $info.RedirectStandardOutput = ($command -eq 'python.exe')
    if ($command -eq "python.exe") {
        $info.EnvironmentVariables["HF_HUB_OFFLINE"] = "1"
        $info.EnvironmentVariables["TRANSFORMERS_OFFLINE"] = "1"
    }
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
    if ($info.RedirectStandardOutput) {
        $script:stage = $process.StandardOutput.ReadLineAsync()
    }
    Write-Host "$command started with PID $($process.Id)"
    return $process
}
function Wait-CreatorService($process, $url) {
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    while ((Get-Date) -lt $deadline) {
        if ($script:stage -and $script:stage.IsCompleted) {
            $message = $script:stage.Result
            if ($message -in 'Loading Uvicorn','Loading FastAPI and request schemas','Binding internal HTTP service') {
                Write-Host $message
            }
            if ($null -ne $message) { $script:stage = $process.StandardOutput.ReadLineAsync() }
            else { $script:stage = $null }
        }
        if ($process.HasExited) { throw "Service at $url exited with code $($process.ExitCode). Run .\scripts\setup.ps1 -SkipStart and verify dependencies." }
        try {
            $response = Invoke-WebRequest -UseBasicParsing -Uri $url -TimeoutSec 8
            if ($response.StatusCode -eq 200) {
                if ($script:stage) { $script:stage = $null }
                Write-Host "Ready at $url"; return }
        } catch { Start-Sleep -Seconds 2 }
    }
    throw "Startup timed out at $url (PID $($process.Id)). Check local proxy exclusions. For AI diagnostics run python .\ai-service\serve_local.py 8000 from the repository root."
}
$started = @()
try {
    $started += Start-CreatorService python.exe '-u serve_local.py 8000' "$root\ai-service" '^(AI_PROVIDER|LOCAL_EMBEDDING_MODEL|AI_SERVICE_AUTH_TOKEN|GEMINI_API_KEY|GEMINI_MODEL)$'
    Wait-CreatorService $started[-1] 'http://127.0.0.1:8000/health'
    $arguments = if ($Compiled) { "bin/$BuildConfiguration/net10.0/CreatorPulse.API.dll" } else { 'run --no-launch-profile' }
    if ($RefreshComments) {
        $arguments += if ($Compiled) { ' --refresh-comments' } else { ' -- --refresh-comments' }
    }
    $started += Start-CreatorService dotnet.exe $arguments "$root\backend\src\CreatorPulse.API" '^(StudioPreview$|ASPNETCORE_|ConnectionStrings__|Frontend__|YouTube__|Meta__|Sync__|Watchlist__|AI_SERVICE_)'
    Wait-CreatorService $started[-1] 'http://localhost:5078/health'
    if (!$Compiled) {
        $started += Start-CreatorService node.exe 'node_modules/@angular/cli/bin/ng.js serve --host localhost --proxy-config proxy.conf.json' "$root\frontend\creatorpulse-web" '^$'

    }
    Wait-CreatorService $started[-1] 'http://localhost:4200/'
} catch {
    foreach ($service in $started) {
        if (!$service.HasExited) { Stop-Process -Id $service.Id -ErrorAction SilentlyContinue }
    }
    throw
} finally {
    $settings.Clear()
}
