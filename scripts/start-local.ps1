<#
.SYNOPSIS
  Starts the WhatsApp gateway locally: Postgres (Docker), the WhatsApp engine
  and the API (both native, each in its own window so you can watch the logs).
  Close those two windows (or press Ctrl+C in them) to stop.
#>
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root
New-Item -ItemType Directory -Force "$root\.run" | Out-Null

# --- Load .env (KEY=VALUE lines; values may contain ';') ---
$envVars = @{}
foreach ($line in Get-Content "$root\.env") {
    $t = $line.Trim()
    if ($t -eq "" -or $t.StartsWith("#")) { continue }
    $i = $t.IndexOf("=")
    if ($i -gt 0) { $envVars[$t.Substring(0, $i).Trim()] = $t.Substring($i + 1).Trim() }
}

# --- 1. Postgres ---
Write-Host "Starting Postgres..." -ForegroundColor Cyan
docker compose up -d postgres | Out-Null
if ($LASTEXITCODE -ne 0) { throw "docker compose failed. Is Docker Desktop running?" }
for ($i = 0; $i -lt 30; $i++) {
    if ((docker inspect -f "{{.State.Health.Status}}" whatsapp-gateway-postgres-1 2>$null) -eq "healthy") { break }
    Start-Sleep 2
}

# --- 2. Build ---
Write-Host "Building engine..." -ForegroundColor Cyan
$env:GOCACHE = "E:\.gocache"
Push-Location "$root\whatsapp-engine"
go build -buildvcs=false -o "$root\.run\engine.exe" ./cmd/server
$ok = $LASTEXITCODE
Pop-Location
if ($ok -ne 0) { throw "engine build failed" }

Write-Host "Building API..." -ForegroundColor Cyan
dotnet build "$root\src\WhatsAppGateway.Api" -nologo -v q | Out-Null
if ($LASTEXITCODE -ne 0) { throw "API build failed" }

function Quote([string] $v) { "'" + $v.Replace("'", "''") + "'" }

# --- 3. Engine window ---
$engineCmd = @(
    "`$host.UI.RawUI.WindowTitle = 'WhatsApp engine'"
    "`$env:ENGINE_LISTEN_ADDR = '127.0.0.1:8081'"
    "`$env:ENGINE_MODE = 'real'"
    "`$env:WHATSAPP_SESSION_DIR = " + (Quote "$root\whatsapp-engine\data\sessions")
    "`$env:WHATSMEOW_LOG_LEVEL = 'INFO'"
    "`$env:ENGINE_LOG_FILE = " + (Quote "$root\.run\engine.log")
    "`$env:WHATSAPP_DEVICE_NAME = " + (Quote $(if ($envVars["WHATSAPP_DEVICE_NAME"]) { $envVars["WHATSAPP_DEVICE_NAME"] } else { "WhatsApp Gateway" }))
    "& " + (Quote "$root\.run\engine.exe")
) -join "; "
Start-Process powershell -ArgumentList "-NoExit", "-Command", $engineCmd

# --- 4. API window ---
$apiLines = @("`$host.UI.RawUI.WindowTitle = 'WhatsApp gateway API'")
foreach ($k in $envVars.Keys) { $apiLines += "`$env:$k = " + (Quote $envVars[$k]) }
$apiLines += "`$env:ASPNETCORE_URLS = 'http://localhost:8080'"
$apiLines += "`$env:WhatsAppEngine__BaseUrl = 'http://127.0.0.1:8081'"
$apiLines += "`$env:Database__MigrateOnStartup = 'true'"
$apiLines += "Set-Location " + (Quote $root)
$apiLines += "dotnet " + (Quote "$root\src\WhatsAppGateway.Api\bin\Debug\net10.0\WhatsAppGateway.Api.dll")
Start-Process powershell -ArgumentList "-NoExit", "-Command", ($apiLines -join "; ")

# --- 5. Wait until healthy ---
Write-Host "Waiting for the API..." -ForegroundColor Cyan
$ready = $false
for ($i = 0; $i -lt 60; $i++) {
    try {
        $engine = (Invoke-WebRequest -UseBasicParsing http://localhost:8080/health/engine -TimeoutSec 2).StatusCode
        if ($engine -eq 200) { $ready = $true; break }
    } catch { }
    Start-Sleep 1
}
if (-not $ready) { throw "API/engine did not become healthy; check the two new windows for errors." }

Write-Host ""
Write-Host "Gateway is running: API http://localhost:8080 (Swagger: /swagger), engine 127.0.0.1:8081" -ForegroundColor Green
Write-Host "Next, pair your phone:"
Write-Host '  $key = (Get-Content .run\api-key.txt)[-1]'
Write-Host '  ./scripts/pair-whatsapp.ps1 -ApiKey $key -InstanceName my-phone'