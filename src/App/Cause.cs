using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.IO;
using System.Linq;
using System.Text;

namespace ClaudeMonitor
{
    /// <summary>What the watcher knew at the moment Claude went away.</summary>
    sealed class ExitFacts
    {
        public DateTime Started, Ended, LastSeen, LastResume;
        public int? ExitCode;
        public bool TaskManagerOpen;
        public long FreeMemoryMb, ClaudeMemoryMb;
        public string SessionEnding, Extra;
    }

    /// <summary>One closing of Claude, with the cause that fits the evidence best.</summary>
    sealed class Incident
    {
        /// <summary>The cause id of a time without a connection, which is kept in the same list though Claude stayed open.</summary>
        public const string Offline = "offline";

        public DateTime When;
        public string CauseId, Title, Confidence;
        public int? ExitCode;
        public double RanMinutes;
        public List<string> Evidence = new List<string>();

        /// <summary>How long Claude had run when it closed, or how long the connection was gone.</summary>
        public string Lasted { get { return (CauseId == Offline ? "Claude was offline for " : "Claude had been running for ") + Incidents.Span(RanMinutes); } }

        public JObject ToJson()
        {
            var o = new JObject();
            o["when"] = When.ToString("s"); o["cause"] = CauseId; o["title"] = Title; o["confidence"] = Confidence;
            o["exitCode"] = ExitCode.HasValue ? (object)(long)ExitCode.Value : null;
            o["ranMinutes"] = Math.Round(RanMinutes, 1);
            o["evidence"] = Evidence.Cast<object>().ToList();
            return o;
        }

        public static Incident FromJson(JObject o)
        {
            var i = new Incident { CauseId = o.Str("cause"), Title = o.Str("title"), Confidence = o.Str("confidence"), RanMinutes = o.Num("ranMinutes") };
            DateTime.TryParse(o.Str("when"), out i.When);
            if (o["exitCode"] is long) i.ExitCode = (int)(long)o["exitCode"];
            foreach (object e in o.List("evidence") ?? new List<object>()) i.Evidence.Add(e as string ?? "");
            return i;
        }
    }

    /// <summary>Works out why Claude closed from its exit code, the Windows event logs and what was happening on the PC.</summary>
    static class Cause
    {
        /// <summary>Cause ids and the sentence shown for each. The order is the order of the report's summary.</summary>
        public static readonly string[][] Kinds =
        {
            new[] { "quit", "Closed normally (Quit from Claude's menu or tray)" },
            new[] { "taskmanager", "Ended from Task Manager" },
            new[] { "killed", "Ended by another program or command" },
            new[] { "crash", "Crashed" },
            new[] { "hang", "Stopped responding and was ended" },
            new[] { "memory", "Closed while Windows was out of memory" },
            new[] { "update", "Closed by an update of Claude" },
            new[] { "session", "Windows was shutting down, restarting or signing out" },
            new[] { "restart", "Closed and reopened between two checks" },
            new[] { "unknown", "Closed for a reason that left no trace" },
            new[] { Incident.Offline, "Stayed open but had no connection" },
        };

        /// <summary>What an exit code means, for the codes Windows and Chromium programs commonly end with.</summary>
        public static string ExitCodeMeaning(int code)
        {
            switch (unchecked((uint)code))
            {
                case 0: return "0: the program ended by its own choice";
                case 1: return "1: ended from outside (Task Manager, taskkill or TerminateProcess use this code)";
                case 0x40010004: return "0x40010004: Windows ended it while closing the session";
                case 0xC000013A: return "0xC000013A: closed by Ctrl+C or by closing its console";
                case 0xC0000005: return "0xC0000005: access violation (a crash)";
                case 0xC0000409: return "0xC0000409: fail-fast or stack buffer overrun (a crash)";
                case 0xC00000FD: return "0xC00000FD: stack overflow (a crash)";
                case 0xC0000374: return "0xC0000374: heap corruption (a crash)";
                case 0xC000001D: return "0xC000001D: illegal instruction (a crash)";
                case 0xC0000017: return "0xC0000017: not enough memory";
                case 0xE0000008: return "0xE0000008: out of memory, raised by the program itself";
                case 0x80000003: return "0x80000003: breakpoint, used by Chromium to abort (a crash)";
            }
            return "0x" + unchecked((uint)code).ToString("X8") + (unchecked((uint)code) >= 0xC0000000 ? ": an exception code (a crash)" : ": not a code with a fixed meaning");
        }

        /// <summary>What the PC's own records say about the minutes around the exit.</summary>
        public sealed class Found
        {
            public List<string> Crash = new List<string>(), Hang = new List<string>(), Power = new List<string>(), LowMemory = new List<string>(), Update = new List<string>(), Log = new List<string>(), Killers = new List<string>();
            public bool UpdateForcedClose;      // Windows was told to shut the app in order to update it
        }

        public static Incident Diagnose(ExitFacts f) { return Decide(f, Gather(f.LastSeen.AddSeconds(-90))); }

        static Found Gather(DateTime from)
        {
            var found = new Found
            {
                Crash = Events("Application", from, new[] { 1000, 1026 }, "claude"),
                Hang = Events("Application", from, new[] { 1002 }, "claude"),
                Power = Events("System", from, new[] { 1074, 6006, 6008, 41, 42 }, null),
                LowMemory = Events("System", from, new[] { 2004 }, null),
                // 603 starts a package operation, 400 ends one. They appear when an update is fetched as well as when it is applied.
                Update = Events("Microsoft-Windows-AppXDeploymentServer/Operational", from, new[] { 400, 603 }, "claude"),
                Log = ClaudeLogTail(),
            };
            found.UpdateForcedClose = found.Update.Any(line => line.IndexOf("ForceTargetApplicationShutdown", StringComparison.OrdinalIgnoreCase) >= 0);
            foreach (string killer in new[] { "taskkill", "pskill", "ProcessHacker", "procexp", "procexp64", "SystemInformer" })
                if (Process.GetProcessesByName(killer).Length > 0) found.Killers.Add("A tool that can end programs was running: " + killer + ".");
            return found;
        }

        /// <summary>Weighs the facts and picks the cause. Kept apart from the gathering so it can be checked with made-up evidence.</summary>
        public static Incident Decide(ExitFacts f, Found found)
        {
            var i = new Incident { When = f.Ended, ExitCode = f.ExitCode, RanMinutes = Math.Max(0, (f.Ended - f.Started).TotalMinutes) };
            var e = i.Evidence;
            if (f.ExitCode.HasValue) e.Add("Exit code " + ExitCodeMeaning(f.ExitCode.Value) + ".");
            else e.Add("The exit code could not be read (Windows did not let this program keep a handle to Claude).");
            if (f.Extra != null) e.Add(f.Extra);
            if (f.TaskManagerOpen) e.Add("Task Manager was open at the last check before Claude closed.");
            if (f.FreeMemoryMb > 0) e.Add("Free memory at the last check: " + f.FreeMemoryMb + " MB. Claude was using " + f.ClaudeMemoryMb + " MB.");
            if (f.LastResume > DateTime.MinValue && (f.Ended - f.LastResume).TotalMinutes < 3) e.Add("The PC had woken from sleep " + (int)(f.Ended - f.LastResume).TotalSeconds + " seconds earlier.");
            foreach (var group in new[] { found.Crash, found.Hang, found.Power, found.LowMemory, found.Update, found.Killers, found.Log }) e.AddRange(group);

            uint code = f.ExitCode.HasValue ? unchecked((uint)f.ExitCode.Value) : 0xFFFFFFFF;
            bool noCode = !f.ExitCode.HasValue;
            if (f.SessionEnding != null) { Set(i, "session", "high"); e.Insert(0, "Windows announced: " + f.SessionEnding + "."); }
            else if (found.Power.Count > 0 || code == 0x40010004) Set(i, "session", "high");
            else if (found.UpdateForcedClose) Set(i, "update", "high");
            else if (found.Crash.Count > 0) Set(i, "crash", "high");
            else if (found.Hang.Count > 0) Set(i, "hang", "high");
            // Claude quits by itself to apply an update, so package activity counts only together with a clean or unread exit.
            else if (found.Update.Count > 0 && (code == 0 || noCode)) Set(i, "update", "medium");
            else if (f.Extra != null) Set(i, "restart", "medium");
            else if (code == 0xE0000008 || code == 0xC0000017 || found.LowMemory.Count > 0) Set(i, "memory", found.LowMemory.Count > 0 ? "high" : "medium");
            else if (!noCode && code >= 0xC0000000 && code != 0xC000013A) Set(i, "crash", "medium");
            else if (code == 0) Set(i, "quit", "high");
            else if (code == 1) Set(i, f.TaskManagerOpen ? "taskmanager" : "killed", "medium");
            else if (!noCode) Set(i, "killed", "low");
            else Set(i, "unknown", "low");
            return i;
        }

        static void Set(Incident i, string id, string confidence)
        {
            i.CauseId = id; i.Confidence = confidence;
            i.Title = Kinds.First(k => k[0] == id)[1];
        }

        /// <summary>Reads recent events from one log. Each hit becomes one line of evidence.</summary>
        static List<string> Events(string log, DateTime from, int[] ids, string mustMention)
        {
            var hits = new List<string>();
            try
            {
                string time = "TimeCreated[@SystemTime >= '" + from.ToUniversalTime().ToString("o") + "']";
                string idFilter = ids == null ? "" : "(" + string.Join(" or ", ids.Select(n => "EventID=" + n)) + ") and ";
                var query = new EventLogQuery(log, PathType.LogName, "*[System[" + idFilter + time + "]]") { ReverseDirection = true };
                using (var reader = new EventLogReader(query))
                {
                    for (int n = 0; n < 60; n++)
                    {
                        using (EventRecord record = reader.ReadEvent())
                        {
                            if (record == null) break;
                            string detail = string.Join(" | ", record.Properties.Select(p => Convert.ToString(p.Value)).Where(s => s.Length > 0 && s.Length < 260).Take(8));
                            if (mustMention != null && detail.IndexOf(mustMention, StringComparison.OrdinalIgnoreCase) < 0) continue;
                            if (hits.Count < 4)
                                hits.Add("Windows event " + record.Id + " (" + record.ProviderName + ") at " + Clock.Time(record.TimeCreated ?? from) + ": " + detail);
                        }
                    }
                }
            }
            catch (EventLogException) { }
            catch (UnauthorizedAccessException) { }
            return hits;
        }

        /// <summary>The last lines of Claude's own main log that speak of an error or an exit.</summary>
        static List<string> ClaudeLogTail()
        {
            var lines = new List<string>();
            try
            {
                foreach (string folder in ClaudeFiles.LogFolders())
                {
                    string log = Path.Combine(folder, "main.log");
                    if (!File.Exists(log) || File.GetLastWriteTime(log) < DateTime.Now.AddMinutes(-10)) continue;
                    using (var stream = new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    {
                        stream.Seek(-Math.Min(stream.Length, 16384), SeekOrigin.End);
                        string tail = new StreamReader(stream, Encoding.UTF8).ReadToEnd();
                        foreach (string line in tail.Split('\n').Reverse())
                            if (lines.Count < 5 && System.Text.RegularExpressions.Regex.IsMatch(line, "error|fatal|crash|quit|exit|kill|terminat", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                                lines.Add("Claude's log: " + (line.Length > 220 ? line.Substring(0, 220) + "..." : line).Trim());
                    }
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return lines;
        }
    }

    /// <summary>The stored list of closings and the report written from it.</summary>
    static class Incidents
    {
        static readonly object Gate = new object();
        static string Store { get { return Paths.In("incidents.jsonl"); } }
        public static string ReportPath { get { return Paths.In("reports", "why-claude-closed.md"); } }

        public static void Add(Incident incident)
        {
            lock (Gate)
            {
                try
                {
                    File.AppendAllText(Store, Json.Write(incident.ToJson()).Replace("\n", " ") + "\n");
                    File.WriteAllText(ReportPath, Report(Recent(200)));
                }
                catch (IOException e) { Log.Write("incidents", "not saved: " + e.Message); }
            }
        }

        /// <summary>The newest closings first.</summary>
        public static List<Incident> Recent(int max)
        {
            var list = new List<Incident>();
            lock (Gate)
            {
                if (!File.Exists(Store)) return list;
                try
                {
                    foreach (string line in File.ReadAllLines(Store).Reverse().Take(max))
                    {
                        string error;
                        var o = Json.TryParse(line, out error) as JObject;
                        if (o != null) list.Add(Incident.FromJson(o));
                    }
                }
                catch (IOException) { }
            }
            return list;
        }

        /// <summary>A Markdown report: counts by cause first, then every closing with its evidence.</summary>
        public static string Report(List<Incident> list)
        {
            var b = new StringBuilder();
            b.AppendLine("# Why Claude closed");
            b.AppendLine();
            b.AppendLine("Written by " + Brand.Name + " on " + Clock.Stamp(DateTime.Now) + ". Newest first. " + list.Count + " entries on record.");
            b.AppendLine();
            b.AppendLine("## Summary");
            b.AppendLine();
            b.AppendLine("| Cause | Times | Last time |");
            b.AppendLine("|---|---|---|");
            foreach (string[] kind in Cause.Kinds)
            {
                var of = list.Where(i => i.CauseId == kind[0]).ToList();
                if (of.Count > 0) b.AppendLine("| " + kind[1] + " | " + of.Count + " | " + Clock.Stamp(of[0].When) + " |");
            }
            b.AppendLine();
            b.AppendLine("## Each closing");
            foreach (Incident i in list)
            {
                b.AppendLine();
                b.AppendLine("### " + Clock.Stamp(i.When) + " - " + i.Title);
                b.AppendLine();
                b.AppendLine("- Confidence: " + i.Confidence);
                b.AppendLine("- " + i.Lasted);
                foreach (string line in i.Evidence) b.AppendLine("- " + line);
            }
            return b.ToString();
        }

        public static string Span(double minutes)
        {
            if (minutes < 1) return "under a minute";
            if (minutes < 90) return (int)minutes + " minutes";
            if (minutes < 60 * 36) return (minutes / 60).ToString("0.#") + " hours";
            return (minutes / 1440).ToString("0.#") + " days";
        }
    }
}
