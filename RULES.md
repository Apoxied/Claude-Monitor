# Claude Monitor: rules of the house

Read this file before every change, feature or fix. It holds what the program is for, how its code is
written, and how a change is checked before it is called done. If a request conflicts with a rule here,
say so before writing code.

## 1. What the program is for

Claude Monitor is a small Windows tray program for people who run the Claude desktop app.

1. **Keep Claude running.** Look for Claude every 20 seconds (adjustable). If it is gone, open it again.
2. **Say why Claude closed.** Each time Claude stops, work out the cause (normal quit, Task Manager,
   another program, crash, hang, update, low memory, Windows shutting down or signing out) and write it to
   a report a person or Claude can read.
3. **Edit Claude's own settings.** A small editor for the user's Claude files with a built-in catalog of
   known settings and rules: grouped, searchable, each one explained, each one addable with a click.
4. **Show usage.** The all-models percentages first (session and week), then the model the person wants
   called out, a free limit reset when the person has one (its kind, its expiry, a confirmed way to use it), then tokens by model, turn and thinking time, and how this week compares with earlier weeks.
5. **Score efficiency.** A meter that compares the user's settings and memory rules with Claude's defaults,
   updates while the user edits, and lists fixes with a link that walks the user to each one.
6. **Remote access.** Keep the settings that make Remote Control available in one place. When the person asks for it
   (its own checkbox, off at first), turn Remote Control back on for the chats that lose it when Claude restarts, through
   Claude's own links and switch; never for a chat the person switched off. Record each time Claude had no connection.
7. **Keep itself current.** Look at the GitHub release once an hour (or when asked), show a green dot and
   "Update available (Version x.y)" when a newer installer is there, and install it when the person presses
   Install or has chosen automatic updates.
8. **Stay out of the way.** Next to no CPU, small memory, nothing running that has no purpose.

## 2. Hard requirements

- **Privacy.** No user name, machine name, home path, email or account detail in any tracked file. Every
  path is found at run time. User data lives only in generated files under `data/`, which is never tracked.
  `tools/privacy-check.ps1` must pass before every commit.
- **Independence.** The program must never be started as a child of Claude, and must never start Claude as
  its own child. Startup goes through a Windows scheduled task; Claude is opened through the shell.
- **Threads.** Every job that waits, reads files or queries Windows runs on its own worker thread. The UI
  thread only draws and reacts. Workers hand results to the UI with `BeginInvoke`.
- **One of everything.** One running instance (mutex). One watcher, one usage reader, one log writer.
- **Honest numbers.** A figure that is measured is labelled as measured; a figure that is estimated says
  "estimate". Nothing Claude does not publish (for example a per-model limit) is invented.
- **Dates and times.** Every date or time on screen, in the report or in the log goes through `Clock`, follows
  the person's choices (date order, 12 or 24 hours, time zone; Windows' own settings when nothing is chosen) and
  names its time zone. No raw `ToString("HH:mm")` anywhere else.
- **Room around text.** Nothing touches the edge of what holds it. Text in a field, a list row or a drop-down keeps
  at least `Theme.Pad` (8, scaled) from the box's left and right edges and sits centred between top and bottom; a
  larger text box keeps it on all four sides. A drop-down's arrow has its own zone with a divider between it and
  the text, and is centred in that zone. Buttons and labels keep the same distance from each other and from the
  card around them. Every picture is checked for this before a release.
- **Looks.** Claude-like: warm paper background, coral accent, serif headings, quiet sans body text. The
  installer uses the same theme. All sizes go through `Theme.S()` so the UI is sharp at any scale.
- **Claude's files are the user's.** Never write to one without the user pressing Save. Every save keeps a
  backup under `data/backups`.
- **Original work.** Ideas may come from anywhere; text and code are written here, not copied.
- **No sign-in, ever.** The program never signs in to Claude, never asks for an account, never opens a sign-in and
  never offers a button or link to one. It reads usage only through Claude itself (Claude Code's own `/usage` command,
  the desktop app's own record) and, when that cannot work, says why and what the person does in Claude.
- **Network.** The update check is the only thing that uses the network. It sends the program's name and
  version, nothing about the person, and can be switched off. A downloaded installer is run only after its size,
  hash and version details match what GitHub published. A GitHub sign-in is never stored or logged.
- **Versions.** The version people see and the build number live in `Directory.Build.props` only.
  `tools/publish.ps1` raises the build number for every release and leaves the version alone; the updater orders
  releases by build number. The version changes only when the owner says so.
- **One look.** Light or dark is one choice for the whole program. Every window, dialog and menu, open or opened
  later, shows the chosen look at once, also when Windows changes and the program follows it.
- **Commits.** Authored by the repository owner only. No co-author lines. The public repository shows no history:
  each publish leaves one commit and one release, and removes every earlier release and tag. The build number
  still rises with each publish, so installed copies see the new release.

## 3. How the code is written

Write it the way someone who has shipped small Windows tools for fifty years would.

- Every function has one job and is called from somewhere. If nothing calls it, delete it.
- No wrapper that only forwards a call. No option nobody sets. No second way to do the same thing.
- Data that describes things (settings, rules, scoring) lives in `catalog.json`, not in `if` chains.
- A comment says why, or states a fact about Windows or Claude the reader needs. It never narrates the
  code, never mentions how the code came to be, and is never left over from an earlier version.
- Fail soft at the edges (a missing file, a locked log, a denied event channel): log one line, carry on.
  Fail loudly inside (a broken invariant is a bug).
- No dependency outside .NET Framework 4.8, which ships with Windows 10 and 11.
- Names say what a thing is. No abbreviations a newcomer would have to look up.

## 4. How a change is checked

1. `pwsh build.ps1` builds with no warnings.
2. `ClaudeMonitor.exe --selfcheck` passes. It covers the JSON reader and writer, the catalog (every entry
   has text, a category that exists, a key that is unique), scoring, transcript parsing and the exit-code
   table. A new feature adds its own check there.
3. Pictures only for a change to how something looks, and only of what changed. Drawing them opens windows on
   the owner's screen, so a fix that does not change the look is not drawn, and when the owner says not to
   draw pages, none are drawn. To see one page as a screen at 100 % shows it, run the built program with
   `--snapshot <folder> --scale 1` and look at that page only. `pwsh build.ps1 -Shots` redraws every window
   and installer page for the README; it is for a release whose look changed. In a picture that is looked at:
   nothing overlaps, nothing is clipped, edges line up, spacing is even.
4. Look for dead code: every `static` and every `private` member touched by the change still has a caller.
5. `tools/privacy-check.ps1` passes.
6. `pwsh tools\publish.ps1 "what changed"` does the rest: builds, runs the self-check and the privacy check,
   commits as the owner as the one commit, and replaces the release with the new installer. The
   README pictures are left as they are; add `-Shots` to draw them again.

## 5. Worker timing

Each worker logs how long a cycle took when it is slow and once an hour otherwise. Slow is 250 ms for work
the program does itself; a cycle that waits on something else has a limit to match (20 s for the usage
command, which starts Claude Code; 5 s for the update check, which asks GitHub). The log is the place to look
when the program is suspected of using too much of the machine.
