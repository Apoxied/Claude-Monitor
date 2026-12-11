# Builds, checks and publishes. The repository always shows one commit and one release: each publish replaces the
# history with a single commit of the files as they are and removes every earlier release and tag.
#   pwsh tools\publish.ps1 "what changed"            the next build
#   pwsh tools\publish.ps1 "what changed" -Shots     the same, and the README pictures are drawn again (off screen)
# Uses the GitHub sign-in that git already has for this repository.
param([Parameter(Mandatory)][string]$Message, [switch]$Shots)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
Set-Location $root

# The version people see stays as it is; every release carries a higher build number, so installed copies can tell that it is newer.
$props = Join-Path $root 'Directory.Build.props'
$text = Get-Content $props -Raw
if ($text -notmatch '<MonitorVersion>([^<]+)</MonitorVersion>') { throw 'no version in Directory.Build.props' }
$version = $Matches[1]
if ($text -notmatch '<MonitorBuild>(\d+)</MonitorBuild>') { throw 'no build number in Directory.Build.props' }
$build = [int]$Matches[1] + 1      # always higher than any copy already installed, so each one sees this release
Set-Content $props ($text -replace '<MonitorBuild>\d+</MonitorBuild>', "<MonitorBuild>$build</MonitorBuild>") -NoNewline -Encoding utf8

& (Join-Path $root 'build.ps1') -Shots:$Shots
& (Join-Path $PSScriptRoot 'privacy-check.ps1'); if ($LASTEXITCODE) { throw 'privacy check failed' }

# A branch with no parent holds the files as they are now; it replaces main, so the history is this one commit.
git checkout -q --orphan fresh; if ($LASTEXITCODE) { throw 'could not start a fresh branch' }
git add -A
git commit -q -m $Message; if ($LASTEXITCODE) { throw 'commit failed' }
git branch -D main -q; git branch -m main
git push --force -q origin main; if ($LASTEXITCODE) { throw 'push failed' }
$sha = git rev-parse HEAD

$slug = (git remote get-url origin) -replace '^https://github\.com/', '' -replace '\.git$', ''
$fill = "protocol=https`nhost=github.com`npath=$slug`n`n" | git credential fill
$token = ($fill | Where-Object { $_ -like 'password=*' }) -replace '^password=', ''
if (-not $token) { throw 'git has no stored sign-in for GitHub' }
$headers = @{ Authorization = "Bearer $token"; Accept = 'application/vnd.github+json'; 'User-Agent' = 'publish-script' }
$api = "https://api.github.com/repos/$slug"

# Every earlier release and tag goes. Invoke-RestMethod hands back a JSON list as one object; the pipe takes it apart.
(Invoke-RestMethod "$api/releases?per_page=100" -Headers $headers) | ForEach-Object { Invoke-RestMethod "$api/releases/$($_.id)" -Method Delete -Headers $headers | Out-Null }
(Invoke-RestMethod "$api/tags?per_page=100" -Headers $headers) | ForEach-Object { Invoke-RestMethod "$api/git/refs/tags/$($_.name)" -Method Delete -Headers $headers | Out-Null }

# The one release. The tag is version.build; the notes end with the build number, which the program reads.
$body = "Claude Monitor $version for Windows 10 and 11.`n`n$Message`n`nDownload **ClaudeMonitorSetup.exe** below and run it. It installs for your account only and needs no administrator rights.`n`nBuild $build."
$release = Invoke-RestMethod "$api/releases" -Method Post -Headers $headers -ContentType 'application/json' -Body (@{ tag_name = "v$version.$build"; target_commitish = $sha; name = "Claude Monitor $version (build $build)"; body = $body; make_latest = 'true' } | ConvertTo-Json)
$upload = ($release.upload_url -replace '\{.*$', '') + '?name=ClaudeMonitorSetup.exe'
$asset = Invoke-RestMethod $upload -Method Post -Headers $headers -ContentType 'application/octet-stream' -InFile (Join-Path $root 'dist\ClaudeMonitorSetup.exe')
"Published ${sha}: $($release.html_url) ($($asset.name), $($asset.size) bytes)"
