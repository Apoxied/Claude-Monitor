# Builds Claude Monitor and its installer into build\, and runs the self-check.
#   pwsh build.ps1          build and check
#   pwsh build.ps1 -Shots   also draw every window and installer page into docs\img
param([switch]$Shots)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$build = Join-Path $root 'build'

function Build($project) {
    dotnet build (Join-Path $root "src\$project") -c Release -nologo -v q
    if ($LASTEXITCODE) { throw "$project did not build" }
}

Build 'MkIcon\MkIcon.csproj'
& (Join-Path $build 'mkicon\MkIcon.exe') (Join-Path $build 'app.ico')
Build 'App\ClaudeMonitor.csproj'
Build 'Setup\Setup.csproj'

$app = Join-Path $build 'app\ClaudeMonitor.exe'
$check = Join-Path $build 'check'
New-Item -ItemType Directory -Force $check | Out-Null
& $app --selfcheck --data $check | Out-Host
if ($LASTEXITCODE) { throw 'the self-check failed' }

$dist = Join-Path $root 'dist'
New-Item -ItemType Directory -Force $dist | Out-Null
Copy-Item (Join-Path $build 'setup\ClaudeMonitorSetup.exe') $dist -Force

if ($Shots) {
    $demo = Join-Path $build 'demo'
    & (Join-Path $root 'tools\demo.ps1') -Out $demo
    $img = Join-Path $root 'docs\img'
    New-Item -ItemType Directory -Force $img | Out-Null
    $env:CLAUDE_CONFIG_DIR = Join-Path $demo 'claude'
    try {
        Start-Process $app -ArgumentList '--snapshot', "`"$img`"", '--data', "`"$(Join-Path $demo 'data')`"" -Wait
        Start-Process (Join-Path $build 'setup\ClaudeMonitorSetup.exe') -ArgumentList '--snapshot', "`"$img`"" -Wait
    } finally { Remove-Item Env:CLAUDE_CONFIG_DIR }
    # Only the pictures the README shows are kept.
    $readme = Get-Content (Join-Path $root 'README.md') -Raw
    Get-ChildItem $img -Filter *.png | Where-Object { -not $readme.Contains("docs/img/$($_.Name)") } | Remove-Item
}
"Built: $(Join-Path $dist 'ClaudeMonitorSetup.exe')"
