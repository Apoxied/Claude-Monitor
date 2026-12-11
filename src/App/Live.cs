using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;

namespace ClaudeMonitor
{
    /// <summary>
    /// The two Claudes a PC can have: the desktop app and Claude Code, the command-line Claude. Each has its own sign-in,
    /// usually to the same Claude account. The person chooses which they use; only those are looked for and shown.
    /// </summary>
    sealed class ClaudeApps
    {
        public bool Desktop, DesktopRunning, DesktopLimits, Code, CodeInstalled;
        public LiveUsage.Outcome CodeOutcome;

        /// <summary>Set while the pictures are drawn, which must not depend on the PC they are drawn on.</summary>
        public static ClaudeApps ForPictures;

        public bool CodeReads { get { return Code && CodeOutcome == LiveUsage.Outcome.Read; } }
        public bool LimitsKnown { get { return DesktopLimits || CodeReads; } }

        /// <summary>The desktop app is the only source and it is closed with nothing set to open it again: its figures are standing still.</summary>
        public bool DesktopStill { get { return Desktop && !DesktopRunning && !CodeReads && (!Config.Flag("reopenClaude") || Config.Paused); } }

        /// <summary>The ones in use, by name, for sentences: "the Claude desktop app and Claude Code".</summary>
        public string Names
        {
            get { return Desktop && Code ? "the Claude desktop app and Claude Code" : Desktop ? "the Claude desktop app" : Code ? "Claude Code" : "Claude"; }
        }

        public static bool Chosen(string which) { string c = Config.Text("claudeApps"); return c == "both" || c == which; }

        public static ClaudeApps Now()
        {
            if (ForPictures != null) return ForPictures;
            var found = new ClaudeApps
            {
                Desktop = Chosen("desktop") && ClaudeFound.Desktop(), CodeInstalled = ClaudeFound.CodeExe() != null,
                DesktopRunning = Watcher.State.Running, CodeOutcome = LiveUsage.Last,
            };
            found.Code = Chosen("code") && found.CodeInstalled;
            // The desktop app writes this record only while it is open and signed in.
            found.DesktopLimits = found.Desktop && ClaudeFiles.DesktopFolders().Any(f => File.Exists(Path.Combine(f, "plan-usage-history.json")));
            return found;
        }
    }

    /// <summary>
    /// Reads the plan limits by running Claude Code's own /usage command. Claude Code answers it on this PC, without asking
    /// the model anything, so it costs nothing against the limits. It works only while Claude Code is already signed in:
    /// this program never signs in, never asks for an account and never opens a sign-in.
    /// </summary>
    static class LiveUsage
    {
        public enum Outcome { NotTried, Read, NotSignedIn, Failed }

        public sealed class Reading
        {
            public double? Five, Week, Focus;
            public DateTime? FiveResets, WeekResets;
            public string ResetKind;
            public DateTime? ResetExpires;
            public bool Any { get { return Five.HasValue || Week.HasValue || Focus.HasValue; } }
        }

        static readonly AutoResetEvent Wake = new AutoResetEvent(false);
        static Thread thread;
        static volatile bool stopping;

        public static volatile Outcome Last = Outcome.NotTried;
        public static volatile string Note = "";
        public static event Action Changed;

        /// <summary>The command, for the sentences that explain where the figures come from.</summary>
        public const string Command = "claude -p /usage";

        public static void Start()
        {
            thread = new Thread(Loop) { IsBackground = true, Name = "usage command", Priority = ThreadPriority.BelowNormal };
            thread.Start();
        }

        public static void Stop() { stopping = true; Wake.Set(); }

        /// <summary>Reads again at once: the person has said Claude is signed in, or changed a choice.</summary>
        public static void CheckNow() { Wake.Set(); }

        static void Loop()
        {
            DateTime lastNote = DateTime.MinValue;
            Wake.WaitOne(TimeSpan.FromSeconds(15));        // let sign-in and the desktop settle first
            while (!stopping)
            {
                if (ClaudeApps.Chosen("code"))
                {
                    var watch = Stopwatch.StartNew();
                    Cycle();
                    Log.Timing("usage command", watch, ref lastNote, 20000);     // Claude Code starts and answers in about 6 s
                }
                Wake.WaitOne(TimeSpan.FromMinutes(Math.Max(1, Config.Int("usageMinutes"))));
            }
        }

        static void Cycle()
        {
            string exe = ClaudeFound.CodeExe(), answer;
            if (exe == null) return;
            // Print mode, nothing kept on disk, no hooks or plugins of the person's run for this.
            int code = Shell.Run(exe, "-p /usage --no-session-persistence", out answer, 60000);
            Outcome was = Last;
            Reading r = Parse(answer, DateTime.Now, Config.Text("focusModel"));
            // Signed out, /usage answers with the session cost alone, so an answer without figures is checked against
            // Claude Code's own account of its sign-in before it is called a failure.
            string status = "";
            if (!r.Any && !SignedOut(answer)) Shell.Run(exe, "auth status", out status, 30000);
            if (SignedOut(answer) || Regex.IsMatch(status, "\"loggedIn\"\\s*:\\s*false")) { Last = Outcome.NotSignedIn; Note = "Claude Code is not signed in."; }
            else if (r.Any) { Store(r); Last = Outcome.Read; Note = "Read " + Clock.Time(DateTime.Now, false) + "."; }
            else { Last = Outcome.Failed; Note = "Claude Code answered without usage figures" + (code != 0 ? " (exit " + code + ")" : "") + "."; }
            if (Last != was) Log.Write("usage", Last == Outcome.Read ? "reading usage through Claude Code" : Note + " " + FirstLine(answer));
            Action changed = Changed;
            if (changed != null) changed();
        }

        static string FirstLine(string text)
        {
            string line = (text ?? "").Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l != "") ?? "";
            return line.Length > 160 ? line.Substring(0, 160) : line;
        }

        public static bool SignedOut(string answer)
        {
            return Regex.IsMatch(answer ?? "", @"failed to authenticate|not logged in|please (log|sign) ?in|/login|invalid api key|oauth session expired", RegexOptions.IgnoreCase);
        }

        /// <summary>
        /// Reads the figures out of /usage's answer. Each block is a heading (current session, current week for all models,
        /// current week for one model), a percentage used and a reset time, on one line or several. A free reset, when
        /// listed, is a line naming its kind with the day it expires.
        /// </summary>
        public static Reading Parse(string text, DateTime now, string focusModel)
        {
            var r = new Reading();
            string block = null;
            foreach (string raw in (text ?? "").Split('\n'))
            {
                string line = Regex.Replace(raw, @"\x1B\[[0-9;]*[A-Za-z]", "").Trim();      // colour codes, if any
                string lower = line.ToLowerInvariant();
                if (lower.Contains("session")) block = "five";
                else if (lower.Contains("week") && (lower.Contains("all model") || !lower.Contains("("))) block = "week";
                else if (lower.Contains("week") && focusModel != "" && lower.Contains(focusModel.ToLowerInvariant())) block = "focus";
                else if (lower.Contains("week")) block = "other";

                Match free = Regex.Match(line, @"(\w+)\s+reset\b.*?expires?\s+(.+)$", RegexOptions.IgnoreCase);
                if (free.Success && !lower.StartsWith("resets"))
                {
                    r.ResetKind = free.Groups[1].Value;
                    r.ResetExpires = FreeReset.Day(free.Groups[2].Value.Trim(' ', '.', ')'), now);
                    continue;
                }
                Match used = Regex.Match(line, @"(\d{1,3}(?:\.\d+)?)\s*%");
                if (used.Success && block != null && block != "other")
                {
                    double value = double.Parse(used.Groups[1].Value, CultureInfo.InvariantCulture);
                    // The first figure of a block is its own; later ones (what is contributing to the limits) are not.
                    if (block == "five") r.Five = r.Five ?? value; else if (block == "week") r.Week = r.Week ?? value; else r.Focus = r.Focus ?? value;
                }
                Match resets = Regex.Match(line, @"resets?\s+(?:at\s+|on\s+|in\s+)?(.+?)\s*(?:\(|·|$)", RegexOptions.IgnoreCase);
                if (resets.Success && block != null && block != "other")
                {
                    DateTime? at = When(resets.Groups[1].Value, now);
                    if (block == "five") r.FiveResets = r.FiveResets ?? at; else if (block == "week") r.WeekResets = r.WeekResets ?? at;
                }
            }
            return r;
        }

        /// <summary>A reset time as Claude Code writes it: "5:30pm", "Dec 10, 7:59pm", "Dec 10 at 7:59pm" or "2h 14m". Null when it is none of these.</summary>
        public static DateTime? When(string text, DateTime now)
        {
            Match span = Regex.Match(text, @"^(?:(\d+)\s*d)?\s*(?:(\d+)\s*h)?\s*(?:(\d+)\s*m(?:in)?)?$", RegexOptions.IgnoreCase);
            if (span.Success && span.Value.Trim() != "")
                return now.AddDays(Num(span.Groups[1])).AddHours(Num(span.Groups[2])).AddMinutes(Num(span.Groups[3]));
            string t = Regex.Replace(text, @"\s+at\s+", " ", RegexOptions.IgnoreCase).Replace(",", "");
            t = Regex.Replace(t, @"(\d)\s*(am|pm)\b", "$1 $2", RegexOptions.IgnoreCase).Trim();
            DateTime parsed;
            string[] forms = { "h tt", "h:mm tt", "MMM d h tt", "MMM d h:mm tt", "MMM d yyyy h:mm tt", "MMM d" };
            if (!DateTime.TryParseExact(t, forms, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out parsed)) return null;
            if (!Regex.IsMatch(t, "[A-Za-z]{3} \\d")) parsed = now.Date + parsed.TimeOfDay;
            else if (!Regex.IsMatch(t, "\\d{4}")) parsed = new DateTime(now.Year, parsed.Month, parsed.Day) + parsed.TimeOfDay;
            while (parsed < now.AddMinutes(-1)) parsed = Regex.IsMatch(t, "[A-Za-z]{3} \\d") ? parsed.AddYears(1) : parsed.AddDays(1);
            return parsed;
        }

        static int Num(Group g) { return g.Success ? int.Parse(g.Value) : 0; }

        /// <summary>Keeps a reading where the pages look for it, and one sample every ten minutes for the comparison with earlier weeks.</summary>
        public static void Store(Reading r)
        {
            var o = new JObject();
            o["seen"] = DateTime.Now.ToString("s");
            if (r.Five.HasValue) o["fiveHour"] = r.Five.Value;
            if (r.FiveResets.HasValue) o["fiveHourResets"] = Unix(r.FiveResets.Value);
            if (r.Week.HasValue) o["sevenDay"] = r.Week.Value;
            if (r.WeekResets.HasValue) o["sevenDayResets"] = Unix(r.WeekResets.Value);
            if (r.Focus.HasValue) o["focus"] = r.Focus.Value;
            Paths.WriteWhole(Paths.In("limits.json"), Json.Write(o));
            FreeReset known = FreeReset.Read();
            if (r.ResetKind != null && r.ResetExpires.HasValue && (known == null || known.Kind != r.ResetKind || known.Expires != r.ResetExpires.Value)) FreeReset.Save(r.ResetKind, r.ResetExpires.Value);
            string history = Paths.In("limits-history.csv");
            if (!File.Exists(history) || File.GetLastWriteTime(history) < DateTime.Now.AddMinutes(-10))
                File.AppendAllText(history, DateTime.Now.ToString("s") + "," + (r.Five.HasValue ? r.Five.Value.ToString("0.#", CultureInfo.InvariantCulture) : "") + "," +
                    (r.Week.HasValue ? r.Week.Value.ToString("0.#", CultureInfo.InvariantCulture) : "") + "\n");
        }

        static double Unix(DateTime local) { return (local.ToUniversalTime() - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds; }
    }
}
