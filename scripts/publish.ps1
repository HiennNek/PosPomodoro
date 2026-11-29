# Publishes self-contained x64 builds of the Guardian and the Agent.
[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release'
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$env:PATH = "$env:LOCALAPPDATA\Microsoft\dotnet;$env:PATH"
$output = Join-Path $root 'artifacts\publish'

if (Test-Path $output) {
    Remove-Item $output -Recurse -Force
}

Write-Host "Publishing Agent ($Configuration)..." -ForegroundColor Cyan
dotnet publish (Join-Path $root 'src\PosturePomodoro.Agent\PosturePomodoro.Agent.csproj') `
    -c $Configuration -r win-x64 --self-contained true -o (Join-Path $output 'Agent')
if ($LASTEXITCODE -ne 0) {
    exit $LASTEXITCODE
}

Write-Host "Publishing Guardian ($Configuration)..." -ForegroundColor Cyan
dotnet publish (Join-Path $root 'src\PosturePomodoro.Guardian\PosturePomodoro.Guardian.csproj') `
    -c $Configuration -r win-x64 --self-contained true -o (Join-Path $output 'Guardian')
if ($LASTEXITCODE -ne 0) {
    exit $LASTEXITCODE
}

$model = Join-Path $root 'src\PosturePomodoro.Agent\Assets\model\movenet.onnx'
if (-not (Test-Path -LiteralPath $model)) {
    throw "Pose model not found at $model. The installer would have no camera/posture support. Run scripts\fetch-model.ps1 -Source <path> or -Url <url> first."
}

$modelFile = Get-Item -LiteralPath $model
if ($modelFile.Length -lt 1MB) {
    throw "Pose model is only $($modelFile.Length) bytes; refusing to publish a broken installer."
}

$baseline = Join-Path $root 'src\PosturePomodoro.Agent\Assets\model\posture-baseline.json'
if (-not (Test-Path -LiteralPath $baseline)) {
    throw "Bundled posture baseline not found at $baseline."
}

$target = Join-Path $output 'Agent\Assets\model'
New-Item -ItemType Directory -Force $target | Out-Null
Copy-Item -LiteralPath $model (Join-Path $target 'movenet.onnx') -Force
Copy-Item -LiteralPath $baseline (Join-Path $target 'posture-baseline.json') -Force
Write-Host "Included pose model ($([math]::Round($modelFile.Length / 1MB, 1)) MB) and posture baseline." -ForegroundColor Green

Write-Host "Building the setup executable ($Configuration)..." -ForegroundColor Cyan
$installerOutput = Join-Path $root 'artifacts\installer'
if (Test-Path $installerOutput) {
    Remove-Item $installerOutput -Recurse -Force
}

dotnet publish (Join-Path $root 'src\PosturePomodoro.Installer\PosturePomodoro.Installer.csproj') `
    -c $Configuration -r win-x64 --self-contained true -p:PublishSingleFile=true -o $installerOutput
if ($LASTEXITCODE -ne 0) {
    exit $LASTEXITCODE
}

Write-Host "Published to $output" -ForegroundColor Green
Write-Host "Setup executable: $installerOutput\PosturePomodoro.Setup.exe" -ForegroundColor Green
