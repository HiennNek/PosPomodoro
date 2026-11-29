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
if (Test-Path $model) {
    $target = Join-Path $output 'Agent\Assets\model'
    New-Item -ItemType Directory -Force $target | Out-Null
    Copy-Item $model (Join-Path $target 'movenet.onnx') -Force
}
else {
    Write-Warning 'No pose model found. Run scripts\fetch-model.ps1 before installing if you want posture checks.'
}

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
