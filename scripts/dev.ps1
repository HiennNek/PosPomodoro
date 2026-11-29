# Runs the Guardian and the Agent from build output, without installing a service.
# Stop an installed Guardian service first; both use the same per-user pipe name.
[CmdletBinding()]
param(
    [switch]$SkipBuild
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$env:PATH = "$env:LOCALAPPDATA\Microsoft\dotnet;$env:PATH"

$service = Get-Service -Name 'PosturePomodoroGuardian' -ErrorAction SilentlyContinue
if ($service -and $service.Status -eq 'Running') {
    throw 'The installed Guardian service is running. Stop it from an elevated prompt first: Stop-Service PosturePomodoroGuardian'
}

if (-not $SkipBuild) {
    dotnet build (Join-Path $root 'PosturePomodoro.sln') -c Debug -v m
    if ($LASTEXITCODE -ne 0) {
        exit $LASTEXITCODE
    }
}

$guardian = Get-ChildItem (Join-Path $root 'src\PosturePomodoro.Guardian\bin') -Recurse -Filter 'PosturePomodoro.Guardian.exe' |
    Where-Object { $_.FullName -notmatch '\\obj\\' } |
    Sort-Object LastWriteTime -Descending |
    Select-Object -First 1
$agent = Get-ChildItem (Join-Path $root 'src\PosturePomodoro.Agent\bin') -Recurse -Filter 'PosturePomodoro.Agent.exe' |
    Where-Object { $_.FullName -notmatch '\\obj\\' } |
    Sort-Object LastWriteTime -Descending |
    Select-Object -First 1

if (-not $guardian) { throw 'Guardian build output was not found.' }
if (-not $agent) { throw 'Agent build output was not found.' }

$guardian = $guardian.FullName
$agent = $agent.FullName

$data = Join-Path $env:LOCALAPPDATA 'PosturePomodoroDev'
New-Item -ItemType Directory -Force $data | Out-Null

$env:POSTUREPOMODORO_DATA = $data
$env:POSTUREPOMODORO_AGENT = $agent

$model = Join-Path $root 'src\PosturePomodoro.Agent\Assets\model\movenet.onnx'
if (Test-Path $model) {
    $env:POSTUREPOMODORO_MODEL = $model
}

Write-Host "Starting Guardian (console) with data in $data..." -ForegroundColor Cyan
$guardianProcess = Start-Process -FilePath $guardian -PassThru -NoNewWindow
Start-Sleep -Seconds 2

Write-Host 'Starting Agent...' -ForegroundColor Cyan
$agentProcess = Start-Process -FilePath $agent -PassThru

try {
    Write-Host 'Running. Press Ctrl+C to stop both processes.' -ForegroundColor Yellow
    Wait-Process -Id $agentProcess.Id
}
finally {
    foreach ($process in @($agentProcess, $guardianProcess)) {
        if ($process -and -not $process.HasExited) {
            Stop-Process -Id $process.Id -Force -ErrorAction SilentlyContinue
        }
    }

    Write-Host 'Stopped.' -ForegroundColor Green
}
