param(
    [switch]$SkipStart
)

$ErrorActionPreference = "Stop"
function Assert-Command($Name, $Hint) {
    if (-not (Get-Command $Name -ErrorAction SilentlyContinue)) {
        throw "$Name is not available. $Hint"
    }
}

Set-Location (Split-Path $PSScriptRoot)
if (!(Test-Path .env)) { [IO.File]::Copy((Resolve-Path .env.example).Path, (Join-Path (Get-Location) ".env"), $false) }
Assert-Command dotnet ".NET SDK 10 is required."
dotnet --version

Assert-Command node "Install a Node.js release supported by Angular 22."
$nodeVersion = node --version
$nodeVersionMatch = [regex]::Match($nodeVersion, '^v(\d+)\.(\d+)\.(\d+)')
if (-not $nodeVersionMatch.Success) {
    throw "Could not determine Node.js version from '$nodeVersion'."
}
$nodeMajor = [int]$nodeVersionMatch.Groups[1].Value
$nodeMinor = [int]$nodeVersionMatch.Groups[2].Value
$nodePatch = [int]$nodeVersionMatch.Groups[3].Value
$supportedNode =
    ($nodeMajor -eq 22 -and (($nodeMinor -gt 22) -or ($nodeMinor -eq 22 -and $nodePatch -ge 3))) -or
    ($nodeMajor -eq 24 -and (($nodeMinor -gt 15) -or ($nodeMinor -eq 15 -and $nodePatch -ge 0))) -or
    ($nodeMajor -ge 26)
if (-not $supportedNode) {
    throw "Node $nodeVersion is not compatible with Angular 22. Use Node ^22.22.3, ^24.15.0, or >=26.0.0."
}

Assert-Command npm "npm is required."
Assert-Command python "Python 3.12 or newer is recommended."

dotnet restore .\backend\CreatorPulse.slnx
if ($LASTEXITCODE) { throw "Restore failed. Check the SDK and NuGet sources." }
npm.cmd --prefix .\frontend\creatorpulse-web ci
if ($LASTEXITCODE) { throw "npm ci failed. Check Node and registry access." }
python -m pip install -r .\ai-service\requirements.txt

if ($LASTEXITCODE) { throw "Dependency installation failed. Check python -m pip --version and the installation errors above." }
if (-not $SkipStart) { & "$PSScriptRoot/start-local.ps1" }
