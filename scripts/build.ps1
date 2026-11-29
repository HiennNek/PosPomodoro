# Builds every project in the solution.
[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Debug'
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$env:PATH = "$env:LOCALAPPDATA\Microsoft\dotnet;$env:PATH"

Write-Host "Building Posture Pomodoro ($Configuration)..." -ForegroundColor Cyan
dotnet build (Join-Path $root 'PosturePomodoro.sln') -c $Configuration -v m
if ($LASTEXITCODE -ne 0) {
    exit $LASTEXITCODE
}

Write-Host 'Build succeeded.' -ForegroundColor Green
Write-Host 'Run scripts\test.ps1 to execute the unit tests.'
