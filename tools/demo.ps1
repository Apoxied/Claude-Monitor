# Writes sample data for the picture run: a pretend Claude folder and a pretend data folder.
# Nothing here comes from the machine it runs on.
param([Parameter(Mandatory)][string]$Out)

$claude = Join-Path $Out 'claude'; $data = Join-Path $Out 'data'
Remove-Item $Out -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force (Join-Path $claude 'projects'), $data | Out-Null

@'
{
  "env": {
    "CLAUDE_CODE_EFFORT_LEVEL": "medium",
    "CLAUDE_CODE_SUBAGENT_MODEL": "haiku",
    "BASH_MAX_OUTPUT_LENGTH": "15000",
    "API_TIMEOUT_MS": "180000",
    "BASH_DEFAULT_TIMEOUT_MS": "60000"
  },
  "remoteControlAtStartup": true,
  "statusLine": {
    "type": "command",
    "command": "\"C:\\Users\\You\\Claude Monitor\\ClaudeMonitor.exe\" --statusline"
  },
  "permissions": {
    "deny": [
      "Read(./.env)"
    ]
  }
}
'@ | Set-Content (Join-Path $claude 'settings.json') -Encoding utf8

@'
# My rules

## Efficiency rules
- Answer first: the result or decision, then the reason, then the next step. No greeting, no restating the question, no closing offer.
- Find the place first (search for the name or text), then read only the lines you need. Do not open a whole file to find one function.
- Never re-read a file that has not changed, and never re-run a command whose output is already in the conversation.
- If a command, build or script fails with the same error twice, stop retrying it. Read the last 20 lines, find the cause, change the approach, or mark the item blocked.
- Use full plain sentences for security warnings, irreversible or destructive steps, steps that must happen in a fixed order, and questions to me.
'@ | Set-Content (Join-Path $claude 'CLAUDE.md') -Encoding utf8

$now = Get-Date
$epoch = [datetime]'1970-01-01'
$unix = { param($t) [long]($t.ToUniversalTime() - $epoch).TotalSeconds }
@{ seen = $now.AddMinutes(-4).ToString('s'); model = 'Sonnet'; fiveHour = 38; fiveHourResets = (& $unix $now.AddMinutes(130)); sevenDay = 46; focus = 31; sevenDayResets = (& $unix $now.AddDays(3).AddHours(4)) } |
    ConvertTo-Json | Set-Content (Join-Path $data 'limits.json') -Encoding utf8
$weekStart = $now.AddDays(3).AddHours(4).AddDays(-7)
$history = foreach ($back in 1..3) { ($weekStart.AddDays(-7 * $back) + ($now - $weekStart)).ToString('s') + ',30,' + (@(41, 37, 44)[$back - 1]) }
$history | Set-Content (Join-Path $data 'limits-history.csv') -Encoding ascii


# A free limit reset, copied in from Claude's usage screen.
@{ kind = 'Fable'; expires = $now.AddDays(89).ToString('yyyy-MM-dd') } | ConvertTo-Json | Set-Content (Join-Path $data 'reset.json') -Encoding utf8

# The Claude desktop app's own usage record, as it would look: a few samples climbing through this week.
New-Item -ItemType Directory -Force (Join-Path $data 'desktop') | Out-Null
$samples = foreach ($s in @(@(52, 2, 21), @(30, 9, 33), @(7, 31, 41), @(0.4, 36, 45))) {
    @{ t = [long]((& $unix $now.AddHours(-$s[0])) * 1000); org = 'sample'; u = @{ fh = $s[1]; sd = $s[2] } }
}
@{ version = 2; samples = @($samples) } | ConvertTo-Json -Depth 5 | Set-Content (Join-Path $data 'desktop\plan-usage-history.json') -Encoding utf8

# Hourly totals for 35 days: busier on weekdays, three models. Fixed seed, so the pictures do not change between runs.
$rand = [Random]::new(7)
$hours = [ordered]@{}
foreach ($day in 35..0) {
    $date = $now.Date.AddDays(-$day)
    $busy = if ($date.DayOfWeek -in 'Saturday', 'Sunday') { 0.45 } else { 1.0 }
    foreach ($hour in 9, 10, 11, 14, 15, 16, 20, 21) {
        $at = $date.AddHours($hour)
        if ($at -gt $now -or $rand.NextDouble() -gt 0.8 * $busy + 0.15) { continue }
        $key = [string][long][math]::Floor(($at - $epoch).TotalHours)
        $models = [ordered]@{}
        foreach ($m in @(@('claude-fable-5-2', 1.0), @('claude-opus-5-5', 0.6), @('claude-haiku-5-5', 0.35))) {
            if ($rand.NextDouble() -gt $m[1]) { continue }
            $answers = $rand.Next(6, 40)
            $models[$m[0]] = @([long]($answers * $rand.Next(40, 400)), [long]($answers * $rand.Next(250, 900)), [long]($answers * $rand.Next(40000, 110000)),
                               [long]($answers * $rand.Next(1500, 9000)), [long]($answers * $rand.Next(60, 300)), [long]$answers, [long]($answers * $rand.Next(900, 5200)), 0, 0, 0)
        }
        $turns = $rand.Next(2, 9)
        $models[''] = @(0, 0, 0, 0, 0, 0, 0, [long]$turns, [long]($turns * $rand.Next(40, 260)), [long]$rand.Next(15, 240))
        $hours[$key] = $models
    }
}
# The last 24 hours by conversation for the Sessions page: two that message each other, one long, one short.
$sessions = [ordered]@{}
$names = [ordered]@{ 'demo\matcher.jsonl' = 'game-decomp'; 'demo\helper.jsonl' = 'download-helper'; 'demo\site.jsonl' = 'website'; 'demo\notes.jsonl' = 'notes' }
foreach ($back in 23..0) {
    $at = $now.AddHours(-$back)
    $key = [string][long][math]::Floor(($at - $epoch).TotalHours)
    $conversations = [ordered]@{}
    # name, answers, context per answer, share of turns another session started
    foreach ($c in @(@('demo\matcher.jsonl', 40, 420000, 0.7), @('demo\helper.jsonl', 12, 380000, 0.8), @('demo\site.jsonl', 6, 90000, 0.0), @('demo\notes.jsonl', 2, 30000, 0.0))) {
        if ($c[1] -lt 10 -and $rand.NextDouble() -gt 0.4) { continue }
        foreach ($peer in $false, $true) {
            $part = if ($peer) { $c[3] } else { 1 - $c[3] }
            $answers = [long][math]::Round($c[1] * $part)
            if ($answers -eq 0) { continue }
            $read = [long]($answers * $c[2])
            $conversations[$c[0] + $(if ($peer) { '|peer' } else { '' })] = @([long]($answers * 200), [long]($answers * 600), $read, [long]($answers * 3000), 0, $answers, 0, [long][math]::Max(1, $answers / 8), 0, 0)
        }
    }
    $sessions[$key] = $conversations
}
@{ files = @{}; hours = $hours; sessions = $sessions; names = $names } | ConvertTo-Json -Depth 6 -Compress | Set-Content (Join-Path $data 'usage.json') -Encoding utf8

$closings = @(
    @{ back = 0.3; cause = 'taskmanager'; title = 'Ended from Task Manager'; confidence = 'medium'; code = 1; ran = 312.0; evidence = @('Exit code 1: ended from outside (Task Manager, taskkill or TerminateProcess use this code).', 'Task Manager was open at the last check before Claude closed.', 'Free memory at the last check: 9210 MB. Claude was using 1480 MB.') },
    @{ back = 1.1; cause = 'update'; title = 'Closed by an update of Claude'; confidence = 'medium'; code = 0; ran = 1290.0; evidence = @('Exit code 0: the program ended by its own choice.', 'Windows logged 6 app-package events for Claude in that minute (an install or update).') },
    @{ back = 2.4; cause = 'crash'; title = 'Crashed'; confidence = 'high'; code = -1073741819; ran = 86.5; evidence = @('Exit code 0xC0000005: access violation (a crash).', 'Windows event 1000 (Application Error) at 16:42:07: Claude.exe | 1.0.0.0 | ntdll.dll | c0000005', 'Free memory at the last check: 6120 MB. Claude was using 2210 MB.') },
    @{ back = 4.2; cause = 'session'; title = 'Windows was shutting down, restarting or signing out'; confidence = 'high'; code = 1073807364; ran = 2840.0; evidence = @('Windows announced: the PC is shutting down or restarting.', 'Exit code 0x40010004: Windows ended it while closing the session.') },
    @{ back = 6.0; cause = 'quit'; title = "Closed normally (Quit from Claude's menu or tray)"; confidence = 'high'; code = 0; ran = 455.0; evidence = @('Exit code 0: the program ended by its own choice.', 'Free memory at the last check: 11840 MB. Claude was using 990 MB.') }
)
$lines = for ($i = $closings.Count - 1; $i -ge 0; $i--) {
    $c = $closings[$i]
    [ordered]@{ when = $now.AddDays(-$c.back).ToString('s'); cause = $c.cause; title = $c.title; confidence = $c.confidence; exitCode = [long]$c.code; ranMinutes = $c.ran; evidence = $c.evidence } | ConvertTo-Json -Compress
}
$lines | Set-Content (Join-Path $data 'incidents.jsonl') -Encoding utf8
