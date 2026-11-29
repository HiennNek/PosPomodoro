# Places a MoveNet SinglePose ONNX model in the agent's Assets\model folder.
# The app expects float32 input [1,192,192,3] with values 0..255 and output
# [1,1,17,3] ordered y, x, confidence (the standard TF Hub MoveNet export).
[CmdletBinding()]
param(
    [string]$Url,
    [string]$Source,
    [string]$Destination = (Join-Path (Split-Path -Parent $PSScriptRoot) 'src\PosturePomodoro.Agent\Assets\model\movenet.onnx'),
    [switch]$Force
)

$ErrorActionPreference = 'Stop'
$directory = Split-Path -Parent $Destination
New-Item -ItemType Directory -Force $directory | Out-Null

if (Test-Path $Destination) {
    if (-not $Force) {
        Write-Host "Model already exists at $Destination (use -Force to replace it)." -ForegroundColor Yellow
        exit 0
    }

    Remove-Item $Destination -Force
}

if ($Source) {
    if (-not (Test-Path $Source)) {
        throw "Source model not found: $Source"
    }

    Copy-Item $Source $Destination -Force
}
elseif ($Url) {
    Write-Host "Downloading $Url..." -ForegroundColor Cyan
    Invoke-WebRequest -Uri $Url -OutFile $Destination -UseBasicParsing
}
else {
    Write-Host 'No -Url or -Source supplied.' -ForegroundColor Yellow
    Write-Host ''
    Write-Host 'Provide an ONNX MoveNet SinglePose model. The agent validates the tensor'
    Write-Host 'shape at load time and reports a clear error if it does not match.'
    Write-Host ''
    Write-Host 'Examples:'
    Write-Host '  scripts\fetch-model.ps1 -Source C:\models\movenet.onnx'
    Write-Host '  scripts\fetch-model.ps1 -Url https://example.invalid/movenet.onnx'
    Write-Host ''
    Write-Host 'You can also set POSTUREPOMODORO_MODEL to an absolute model path at runtime.'
    exit 1
}

$file = Get-Item $Destination
if ($file.Length -lt 1MB) {
    Remove-Item $Destination -Force -ErrorAction SilentlyContinue
    throw "The downloaded file is only $($file.Length) bytes; it is not a valid ONNX model."
}

Write-Host "Model ready: $($file.FullName) ($([math]::Round($file.Length / 1MB, 1)) MB)" -ForegroundColor Green
