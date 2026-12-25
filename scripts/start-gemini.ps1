param(
    [string]$Model = "gemini-2.5-flash"
)

$ErrorActionPreference = "Stop"

function Read-SecretValue([string]$Prompt) {
    $secure = Read-Host $Prompt -AsSecureString
    $bstr = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($secure)
    try {
        return [Runtime.InteropServices.Marshal]::PtrToStringBSTR($bstr)
    }
    finally {
        [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($bstr)
    }
}

$apiKey = Read-SecretValue "Enter your Gemini API key"
if ([string]::IsNullOrWhiteSpace($apiKey)) {
    throw "Gemini API key is required."
}

$env:AI_PROVIDER = "gemini"
$env:GEMINI_API_KEY = $apiKey
$env:GEMINI_MODEL = $Model

Write-Host "Starting the .NET API and Python AI service with Gemini live-provider mode..."

Start-Process dotnet -ArgumentList "run --project backend/src/CreatorPulse.API" -WorkingDirectory (Resolve-Path ".")
Start-Process python -ArgumentList "-m uvicorn app.main:app --reload --port 8000" -WorkingDirectory (Resolve-Path ".\ai-service")

Write-Host "Waiting for services..."
Start-Sleep -Seconds 4

try {
    $health = Invoke-RestMethod "http://localhost:8000/health"
    Write-Host "AI health: $($health.status); provider: $($health.provider)"
}
catch {
    Write-Warning "The AI service did not become healthy yet. Check its terminal/process."
}

$apiKey = $null
Remove-Item Env:GEMINI_API_KEY -ErrorAction SilentlyContinue
