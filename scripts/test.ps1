# Runs the Core and Guardian unit tests. Falls back to an in-process runner when
# Smart App Control blocks the unsigned `dotnet test` host (error 0x800711C7).
[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Debug'
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$env:PATH = "$env:LOCALAPPDATA\Microsoft\dotnet;$env:PATH"
$projects = @(
    'tests\PosturePomodoro.Core.Tests\PosturePomodoro.Core.Tests.csproj',
    'tests\PosturePomodoro.Guardian.Tests\PosturePomodoro.Guardian.Tests.csproj'
)

foreach ($relative in $projects) {
    $project = Join-Path $root $relative
    dotnet build $project -c $Configuration -v q
    if ($LASTEXITCODE -ne 0) {
        exit $LASTEXITCODE
    }

    dotnet test $project -c $Configuration --no-build -v q
    if ($LASTEXITCODE -ne 0) {
        Write-Warning 'dotnet test could not run (Smart App Control often blocks the unsigned test host).'
        Write-Host 'Retrying with the in-process runner...' -ForegroundColor Yellow
        & (Join-Path $PSScriptRoot 'test-inproc.ps1')
        exit $LASTEXITCODE
    }
}
