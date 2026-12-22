<p align="center"><img src="docs/img/logo.png" width="96" alt="Claude Monitor"></p>
<h1 align="center">Claude Monitor</h1>
<p align="center"><b>See where your Claude usage goes, and make every token count.</b><br>
A small Windows tray app for Claude Code and the Claude desktop app.</p>

<p align="center">
<a href="https://github.com/Apoxied/Claude-Monitor/releases/latest"><img src="https://img.shields.io/badge/Download-Windows_10_%26_11-D97757?style=for-the-badge&logo=windows&logoColor=white" alt="Download"></a>
</p>
<p align="center">
<a href="https://patreon.com/Apoxied"><img src="https://img.shields.io/badge/Patreon-Support-F96854?style=for-the-badge&logo=patreon&logoColor=white" alt="Patreon"></a>
<a href="https://www.paypal.me/Apoxied"><img src="https://img.shields.io/badge/PayPal-Donate-00457C?style=for-the-badge&logo=paypal&logoColor=white" alt="PayPal"></a>
<a href="https://venmo.com/Apoxied?txn=pay"><img src="https://img.shields.io/badge/Venmo-Donate-3D95CE?style=for-the-badge&logo=venmo&logoColor=white" alt="Venmo"></a>
</p>

<p align="center"><img src="docs/img/usage-dark.png" width="820" alt="The Usage page"></p>

## Your usage, as it happens

- **Session, weekly and per-model limits** with their reset times, read from Claude Code every two minutes.
- **This week against your usual week**, tokens by model, and a fourteen-day chart.
- **A heads-up from the tray** when a limit reaches the level you choose.
- **Free limit resets** show up with the date they expire.
- **Sessions:** which conversations used the most in the last day, how much context each re-reads per answer, and
  how much came from sessions messaging each other, with a pointer to the rules that cut it.

## An efficiency score you can act on

Your `settings.json` and `CLAUDE.md` are scored against Claude's defaults, where a fresh install sits at 50.
The Efficiency page shows what earns points, what costs them and what is still on the table, and one click
takes you straight to the setting.

<p align="center"><img src="docs/img/efficiency-dark.png" width="820" alt="The Efficiency page"></p>

## Scripts: shape how Claude works

An editor for Claude's own files, with a catalog of 123 settings and rules in 15 groups, each one explained.

- **Click a dot** to add a setting or rule; click it again to take it out. Every row shows what it does to your score.
- **The meter follows your typing**, so you see whether a change helps before you save it.
- **Undo** steps back one change at a time, and JSON is checked as you type.
- **History** keeps every save with the score before and after, and any of them can be undone later.

<p align="center">
<img src="docs/img/scripts-dark.png" width="520" alt="The Scripts page">
<img src="docs/img/history-dark.png" width="296" alt="Change history">
</p>

## Stay connected when you are away from the PC

- **Remote chats come back after a restart.** Claude Monitor remembers which desktop chats had Remote Control on. When
  Claude restarts and leaves some of them off, it opens each one and turns it back on, so you can carry on from your
  phone. It waits until the PC has been left alone for a minute, and a chat you switched off yourself stays off.
  This has its own checkbox, off until you want it: *Settings > Turn remote chats back on after a restart*.
- **Connection drops are on record.** When the desktop app cannot reach Anthropic, the tray tells you, and the Closings
  page keeps when it began, how long it lasted and which errors Claude logged.

Claude limits how many chats can be loaded this way: one for every 3 GB of memory, so about 21 on a PC with 64 GB. The
last used chats come first; the rest stay in line, counted on the Overview page, and follow as others close.
Turning on a chat that was started on this PC needs Claude in English.

## And a few more things

Claude Monitor also keeps Claude running and tells you why it closed, turns Remote Control on for every
session with one switch, follows your date, time and time zone, and comes in light and dark.

## Install

1. **Install Claude Code and sign in once.** Live usage comes through it.
   [Get Claude Code](https://code.claude.com/docs/en/setup).
2. **Download `ClaudeMonitorSetup.exe`** from the [latest release](https://github.com/Apoxied/Claude-Monitor/releases/latest)
   and run it. It installs for your Windows account only, with no administrator rights.

<p align="center"><img src="docs/img/setup-1-welcome-dark.png" width="480" alt="The installer"></p>

For a silent install: `ClaudeMonitorSetup.exe /silent [/dir "folder"] [/nostartup] [/desktop] [/noopen] [/light or /dark] [/autoupdate]`.
To remove it, use *Installed apps* in Windows Settings.

## Privacy

- Claude Monitor never signs in and never asks for your account.
- Nothing about you leaves your PC. Its only network request is an hourly look at this project's latest
  release, which you can switch off.
- It writes to Claude's files only when you save, and every save is backed up first.
- Connection errors and the list of remote chats are read from files Claude keeps on this PC, and stay there.

## Building

Needs the .NET SDK on Windows. The program targets .NET Framework 4.8, which Windows 10 and 11 include.

```powershell
pwsh build.ps1          # builds, runs the self-check, writes dist\ClaudeMonitorSetup.exe
pwsh build.ps1 -Shots   # also draws the pictures in docs\img from sample data
```

`RULES.md` holds the rules the code is written and checked by.

## Support

Claude Monitor is free, with no ads and no tracking. If it saves you time, a small gift keeps it going:
[Patreon](https://patreon.com/Apoxied) · [PayPal](https://www.paypal.me/Apoxied) · [Venmo](https://venmo.com/Apoxied?txn=pay)

<sub>Claude Monitor is an independent project by [Apoxied](https://github.com/Apoxied). It is not made or endorsed by Anthropic.</sub>
