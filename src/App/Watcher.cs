using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;

namespace ClaudeMonitor
{
    /// <summary>What the watcher last saw. Replaced whole on every check, so readers need no lock.</summary>
    sealed class ClaudeState
    {
        public bool Running;
        public int Processes;
        public long MemoryMb;
        public DateTime Since;          // when the running Claude started
        public DateTime Checked;
        public string Note = "Looking for Claude...";
    }

    /// <summary>The worker that looks for Claude, reopens it, and hands every exit to <see cref="Cause"/>.</summary>
    static class Watcher
    {
        public static volatile ClaudeState State = new ClaudeState();
        public static event Action Changed;
        public static event Action<Incident> Closed;
        public static volatile string SessionEnding;       // set by the tray when Windows says the session is ending
        public static DateTime LastResume = DateTime.MinValue;

        static readonly ManualResetEvent Wake = new ManualResetEvent(false);
        static readonly Dictionary<string, bool> IsDesktopApp = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        static readonly List<DateTime> Launches = new List<DateTime>();
        static Thread thread;
        static volatile bool stopping;

        static Process root;            // the first Claude process, held so its exit code can be read afterwards
        static int rootId;
        static DateTime rootStart, lastLaunch = DateTime.MinValue;
        static bool taskManagerSeen;
        static long freeMemoryMb;
        static DateTime timingNote = DateTime.MinValue;

        public static void Start()
        {
            thread = new Thread(Loop) { IsBackground = true, Name = "watcher", Priority = ThreadPriority.BelowNormal };
            thread.Start();
        }

        public static void Stop() { stopping = true; Wake.Set(); }
        public static void CheckNow() { Wake.Set(); }

        static void Loop()
        {
            bool first = true;
            while (!stopping)
            {
                var watch = Stopwatch.StartNew();
                try { Check(first); }
                catch (Exception e) { Log.Write("watcher", "check failed: " + e.GetType().Name + ": " + e.Message); }
                first = false;
                Log.Timing("watcher", watch, ref timingNote);
                Wake.Reset();
                Wake.WaitOne(TimeSpan.FromSeconds(Math.Max(5, Config.Int("checkSeconds"))));
            }
        }

        static void Check(bool first)
        {
            var found = FindClaude();
            taskManagerSeen = Process.GetProcessesByName("Taskmgr").Length > 0;
            freeMemoryMb = FreeMemoryMb();

            if (found.Count > 0)
            {
                Process oldest = found[0];
                long memory = 0;
                foreach (Process p in found)
                {
                    try { memory += p.WorkingSet64; if (p.StartTime < oldest.StartTime) oldest = p; }
                    catch (Exception e) when (e is InvalidOperationException || e is System.ComponentModel.Win32Exception) { }
                }
                if (root != null && oldest.Id != rootId)
                    Report("Claude was closed and opened again between two checks.");
                if (root == null || oldest.Id != rootId)
                {
                    root = oldest; rootId = oldest.Id; rootStart = oldest.StartTime;
                    try { var keep = root.SafeHandle; } catch (Exception e) when (e is InvalidOperationException || e is System.ComponentModel.Win32Exception) { }
                    LearnLaunchTarget(oldest);
                    Log.Write("watcher", "Claude is running, process " + rootId + ", " + found.Count + " processes");
                }
                foreach (Process p in found) if (p != root) p.Dispose();
                Publish(new ClaudeState { Running = true, Processes = found.Count, MemoryMb = memory >> 20, Since = rootStart, Checked = DateTime.Now, Note = "Claude is running." });
                return;
            }

            if (root != null) Report(null);

            string note = "Claude is not running.";
            bool wanted = first ? Config.Flag("openClaudeAtStart") : Config.Flag("reopenClaude");
            if (SessionEnding != null) note = "Windows is ending the session.";
            else if (Config.Paused) note = "Claude is not running. Reopening is paused.";
            else if (!wanted) note = "Claude is not running. Reopening is turned off.";
            else if ((DateTime.Now - lastLaunch).TotalSeconds < 60) note = "Claude was opened a moment ago. Waiting for it to appear.";
            else note = Launch();
            Publish(new ClaudeState { Running = false, Checked = DateTime.Now, Note = note });
        }

        static void Publish(ClaudeState next)
        {
            bool changed = next.Running != State.Running || next.Note != State.Note || next.Processes != State.Processes;
            State = next;
            if (changed && Changed != null) Changed();
        }

        /// <summary>Claude just went away: read how it ended, work out why, store it.</summary>
        static void Report(string extra)
        {
            int? exitCode = null;
            DateTime ended = DateTime.Now;
            try { if (root.HasExited) { exitCode = root.ExitCode; ended = root.ExitTime; } }
            catch (Exception e) when (e is InvalidOperationException || e is System.ComponentModel.Win32Exception) { }
            var facts = new ExitFacts
            {
                Started = rootStart, Ended = ended, LastSeen = State.Checked, ExitCode = exitCode, TaskManagerOpen = taskManagerSeen,
                FreeMemoryMb = freeMemoryMb, ClaudeMemoryMb = State.MemoryMb, SessionEnding = SessionEnding, LastResume = LastResume, Extra = extra,
            };
            root.Dispose(); root = null; rootId = 0;
            Incident incident = Cause.Diagnose(facts);
            Incidents.Add(incident);
            Log.Write("watcher", "Claude closed: " + incident.Title + (exitCode.HasValue ? " (exit code " + exitCode + ")" : ""));
            if (Closed != null) Closed(incident);
        }

        static List<Process> FindClaude()
        {
            var list = new List<Process>();
            foreach (Process p in Process.GetProcessesByName("Claude"))
            {
                bool desktop = false;
                try
                {
                    string path = p.MainModule.FileName;
                    if (!IsDesktopApp.TryGetValue(path, out desktop))
                        // The desktop app is an Electron program: its resources folder sits beside the exe. The command-line claude.exe has none.
                        IsDesktopApp[path] = desktop = Directory.Exists(Path.Combine(Path.GetDirectoryName(path), "resources"));
                }
                catch (Exception e) when (e is InvalidOperationException || e is System.ComponentModel.Win32Exception) { }
                if (desktop) list.Add(p); else p.Dispose();
            }
            return list;
        }

        /// <summary>Remembers how to start the Claude that is running now, so it can be started the same way later.</summary>
        static void LearnLaunchTarget(Process p)
        {
            try
            {
                string exe = p.MainModule.FileName, target = exe;
                int at = exe.IndexOf("\\WindowsApps\\", StringComparison.OrdinalIgnoreCase);
                if (at >= 0)
                {
                    // A Store package folder is Name_Version_Arch__Publisher; its family name is Name_Publisher.
                    string folder = exe.Substring(at + 13).Split('\\')[0];
                    int split = folder.IndexOf("__", StringComparison.Ordinal);
                    string family = folder.Split('_')[0] + "_" + folder.Substring(split + 2);
                    string manifest = Paths.ReadOrEmpty(Path.Combine(exe.Substring(0, at + 13), folder, "AppxManifest.xml"));
                    Match id = Regex.Match(manifest, "<Application[^>]*\\sId=\"([^\"]+)\"");
                    target = "shell:AppsFolder\\" + family + "!" + (id.Success ? id.Groups[1].Value : "Claude");
                }
                if (target != Config.Text("launchTarget")) Config.Set("launchTarget", target);
            }
            catch (Exception e) when (e is InvalidOperationException || e is System.ComponentModel.Win32Exception || e is IOException) { }
        }

        /// <summary>Opens Claude through Explorer, so Claude belongs to Explorer and not to this program.</summary>
        static string Launch()
        {
            Launches.RemoveAll(t => (DateTime.Now - t).TotalMinutes > 10);
            if (Launches.Count >= 3) return "Claude closed three times in ten minutes. Reopening waits until that window has passed.";

            string target = Config.Text("launchTarget");
            if (target == "" || (!target.StartsWith("shell:") && !File.Exists(target))) target = FindShortcut();
            if (target == null) return "Claude is not running, and no way to start it was found. Open Claude once and it will be remembered.";

            try { Process.Start(new ProcessStartInfo("explorer.exe", "\"" + target + "\"") { UseShellExecute = false }).Dispose(); }
            catch (System.ComponentModel.Win32Exception e) { return "Claude could not be opened: " + e.Message; }
            Launches.Add(DateTime.Now);
            lastLaunch = DateTime.Now;
            Log.Write("watcher", "opened Claude");
            return "Claude was not running. It has been opened.";
        }

        /// <summary>Looks for Claude's Start menu shortcut when no running copy has been seen yet.</summary>
        static string FindShortcut()
        {
            foreach (var folder in new[] { Environment.SpecialFolder.Programs, Environment.SpecialFolder.CommonPrograms })
            {
                try
                {
                    string[] hits = Directory.GetFiles(Environment.GetFolderPath(folder), "Claude.lnk", SearchOption.AllDirectories);
                    if (hits.Length > 0) return hits[0];
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            try
            {
                string packages = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Packages");
                foreach (string dir in Directory.GetDirectories(packages, "Claude_*"))
                    return "shell:AppsFolder\\" + Path.GetFileName(dir) + "!Claude";
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return null;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct MemoryStatus
        {
            public uint Length, Load;
            public ulong TotalPhysical, FreePhysical, TotalPageFile, FreePageFile, TotalVirtual, FreeVirtual, FreeExtended;
        }

        [DllImport("kernel32.dll")]
        static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);

        public static long FreeMemoryMb()
        {
            var m = new MemoryStatus { Length = 64 };
            return GlobalMemoryStatusEx(ref m) ? (long)(m.FreePhysical >> 20) : -1;
        }

        public static long TotalMemory()
        {
            var m = new MemoryStatus { Length = 64 };
            return GlobalMemoryStatusEx(ref m) ? (long)m.TotalPhysical : 0;
        }
    }
}
