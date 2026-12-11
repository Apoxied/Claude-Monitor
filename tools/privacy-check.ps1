# Fails when a file about to be committed holds something personal.
# Built-in patterns catch home paths and email addresses. Add your own (user name, machine name, real name),
# one regular expression per line, to .privacy-patterns in the repository root; that file is never committed.
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$patterns = @(
    'C:\\Users\\(?!You\\|Public\\)[^\\"<>|\s]+\\',
    '/c/Users/(?!You/)[^/\s]+/',
    '[A-Za-z0-9._%+-]+@(?!users\.noreply\.github\.com)[A-Za-z0-9-]+\.(com|net|org|me|io)\b'
)
$own = Join-Path $root '.privacy-patterns'
if (Test-Path $own) { $patterns += Get-Content $own | Where-Object { $_.Trim() -and -not $_.StartsWith('#') } }

$files = git -C $root ls-files --cached --others --exclude-standard
$hits = foreach ($file in $files) {
    $path = Join-Path $root $file
    if (-not (Test-Path $path) -or $file -match '\.(png|ico|exe)$' -or $file -eq 'tools/privacy-check.ps1') { continue }
    $text = Get-Content $path -Raw
    foreach ($pattern in $patterns) {
        foreach ($m in [regex]::Matches($text, $pattern, 'IgnoreCase')) { "${file}: $($m.Value)" }
    }
}
if ($hits) { $hits | Sort-Object -Unique | ForEach-Object { Write-Host $_ }; Write-Host 'privacy check: FAILED'; exit 1 }
Write-Host 'privacy check: clean'
