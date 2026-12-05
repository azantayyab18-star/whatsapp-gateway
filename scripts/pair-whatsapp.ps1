<#
.SYNOPSIS
  Pairs a WhatsApp phone with a gateway instance: creates/reuses the instance,
  connects, shows the rotating QR code in your browser, and waits for Connected.

.EXAMPLE
  ./scripts/pair-whatsapp.ps1 -ApiKey wgk_xxx -InstanceName my-phone
#>
param(
    [Parameter(Mandatory = $true)] [string] $ApiKey,
    [string] $InstanceName = "my-phone",
    [string] $BaseUrl = "http://localhost:8080",
    [int] $TimeoutSeconds = 300
)

$ErrorActionPreference = "Stop"
$headers = @{ Authorization = "Bearer $ApiKey" }

function Invoke-Gateway([string] $Method, [string] $Path, $Body = $null) {
    $params = @{ Method = $Method; Uri = "$BaseUrl$Path"; Headers = $headers; UseBasicParsing = $true }
    if ($null -ne $Body) {
        $params.ContentType = "application/json"
        $params.Body = ($Body | ConvertTo-Json -Compress)
    }
    try {
        $response = Invoke-WebRequest @params
        $json = if ($response.Content) { $response.Content | ConvertFrom-Json } else { $null }
        return @{ Ok = $true; Status = [int]$response.StatusCode; Data = $json.data }
    }
    catch {
        $status = 0
        if ($_.Exception.Response) { $status = [int]$_.Exception.Response.StatusCode }
        $message = $_.ErrorDetails.Message
        if (-not $message) { $message = $_.Exception.Message }
        $code = $null
        try { $code = ($message | ConvertFrom-Json).error.code } catch { }
        return @{ Ok = $false; Status = $status; Code = $code; Message = $message }
    }
}

function Write-QrPage([string] $Path, [string] $Body) {
    $html = "<!doctype html><html><head><meta charset='utf-8'><meta http-equiv='refresh' content='2'>" +
        "<title>WhatsApp pairing</title><style>body{font-family:sans-serif;text-align:center;margin-top:40px;background:#fff;color:#111}" +
        "img{width:320px;height:320px;image-rendering:pixelated}</style></head><body>$Body</body></html>"
    [IO.File]::WriteAllText($Path, $html)
}

# 1. Find or create the instance.
$list = Invoke-Gateway GET "/api/v1/instances"
if (-not $list.Ok) {
    if ($list.Status -eq 401) { throw "API key rejected (401). Create one with: docker compose run --rm api create-api-key admin" }
    throw "Could not reach the API at $BaseUrl : $($list.Message)"
}
$instance = @($list.Data) | Where-Object { $_.name -eq $InstanceName } | Select-Object -First 1
if (-not $instance) {
    $created = Invoke-Gateway POST "/api/v1/instances" @{ name = $InstanceName }
    if (-not $created.Ok) { throw "Create instance failed: $($created.Message)" }
    $instance = $created.Data
    Write-Host "Created instance '$InstanceName'"
}
$id = $instance.id
Write-Host "Instance id: $id"

$status = Invoke-Gateway GET "/api/v1/instances/$id/status"
if ($status.Ok -and $status.Data.status -eq "Connected") {
    Write-Host "Already connected as $($status.Data.phoneNumber). Nothing to do." -ForegroundColor Green
    return
}

# 2. Connect and follow the QR codes.
$connect = Invoke-Gateway POST "/api/v1/instances/$id/connect"
if (-not $connect.Ok) { throw "Connect failed: $($connect.Message)" }

$page = Join-Path ([IO.Path]::GetTempPath()) "whatsapp-pairing-$id.html"
Write-QrPage $page "<h2>Waiting for a QR code...</h2>"
Start-Process $page
Write-Host "QR page opened in your browser: $page"
Write-Host "On the phone: WhatsApp > Settings > Linked devices > Link a device"

$deadline = (Get-Date).AddSeconds($TimeoutSeconds)
$lastCode = $null
while ((Get-Date) -lt $deadline) {
    $status = Invoke-Gateway GET "/api/v1/instances/$id/status"
    $state = if ($status.Ok) { $status.Data.status } else { "unknown" }

    if ($state -eq "Connected") {
        Write-QrPage $page "<h2 style='color:#128c7e'>Connected as $($status.Data.phoneNumber)</h2><p>You can close this tab.</p>"
        Write-Host "Connected as $($status.Data.phoneNumber)" -ForegroundColor Green
        Write-Host "Instance id: $id"
        return
    }

    if ($state -in @("Disconnected", "Error", "LoggedOut")) {
        # QR codes ran out (or a previous session ended): start a new pairing round.
        Write-Host "Status is $state; requesting new QR codes..."
        $null = Invoke-Gateway POST "/api/v1/instances/$id/connect"
        $lastCode = $null
    }

    $qr = Invoke-Gateway GET "/api/v1/instances/$id/qr"
    if ($qr.Ok -and $qr.Data.qrCode -and $qr.Data.qrCode -ne $lastCode) {
        $lastCode = $qr.Data.qrCode
        $expires = ([DateTime]$qr.Data.expiresAt).ToLocalTime().ToString("HH:mm:ss")
        Write-QrPage $page "<h2>Scan with WhatsApp</h2><img src='$($qr.Data.qrImage)'><p>Linked devices &gt; Link a device. This code rotates automatically (current one valid until $expires).</p>"
        Write-Host "New QR code shown (valid until $expires)"
    }
    elseif (-not $qr.Ok -and $qr.Code -ne "QR_NOT_AVAILABLE") {
        Write-Host "QR request failed: $($qr.Message)" -ForegroundColor Yellow
    }

    Start-Sleep -Seconds 2
}

throw "Timed out after $TimeoutSeconds s waiting for the phone to pair. Rerun the script to try again."