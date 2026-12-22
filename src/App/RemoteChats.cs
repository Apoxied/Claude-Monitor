using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Automation;

namespace ClaudeMonitor
{
    /// <summary>A desktop chat that was reachable from the person's other devices.</summary>
    sealed class RemoteChat
    {
        public string Id;
        public DateTime Used, Seen;
        public DateTime OffSince;   // since when it waits; set ahead of now to hold off the next try
        public bool Waiting;        // it should be on and is not
        public int Tries;
    }

    /// <summary>
    /// Remembers which chats have Remote Control on and turns it back on for those that lost it. After an update Claude
    /// does this itself for a few chats only, and after a crash or a plain restart for none.
    /// </summary>
    static class RemoteChats
    {
        const int GraceSeconds = 120;       // Claude's own reconnecting comes first
        const int RetryMinutes = 30;        // after the second failure; the first is tried again at once

        static readonly ManualResetEvent Wake = new ManualResetEvent(false);
        static volatile bool stopping;
        static List<RemoteChat> chats;
        static DateTime claudeStarted;

        public static volatile string Status = "";

        static string Store { get { return Paths.In("remote-chats.json"); } }

        public static void Start() { new Thread(Loop) { IsBackground = true, Name = "remote chats", Priority = ThreadPriority.BelowNormal }.Start(); }
        public static void Stop() { stopping = true; Wake.Set(); }

        static void Loop()
        {
            DateTime timingNote = DateTime.MinValue;
            while (!stopping)
            {
                var watch = Stopwatch.StartNew();
                try { if (Config.Flag("restoreRemote")) Check(); else Forget(); }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is InvalidOperationException) { Log.Write("remote", "check failed: " + e.Message); }
                Log.Timing("remote chats", watch, ref timingNote, 60000);     // turning a chat back on waits for Claude
                Wake.Reset();
                if (!stopping) Wake.WaitOne(TimeSpan.FromSeconds(Math.Max(5, Config.Int("checkSeconds"))));
            }
        }

        /// <summary>Switched off: a list kept from before would turn old chats on when it is switched on again.</summary>
        static void Forget() { Status = ""; chats = null; File.Delete(Store); }

        static void Check()
        {
            ClaudeState claude = Watcher.State;
            if (!claude.Running) return;
            if (chats == null) Load();
            bool restarted = claudeStarted != default(DateTime) && Math.Abs((claude.Since - claudeStarted).TotalSeconds) > 2;
            claudeStarted = claude.Since;
            Dictionary<string, DateTime?> live = Live(claude.Since);
            Track(chats, live, restarted, DateTime.Now, Unwanted);
            Save();

            int limit = Limit(Watcher.TotalMemory()), on = chats.Count(c => !c.Waiting), waiting = chats.Count - on;
            Status = on + (on == 1 ? " chat is" : " chats are") + " on remote." +
                     (waiting == 0 ? "" : "\n" + waiting + (live.Count >= limit ? " waiting for room in Claude." : " waiting to be turned back on."));

            RemoteChat next = Next(chats, live, limit, DateTime.Now);
            // Opening a chat changes what Claude shows and starts a process, so it waits for a connection, for the PC to be
            // left alone for a minute, and for memory to spare.
            if (next == null || Connection.Down || IdleSeconds() < 60 || Watcher.FreeMemoryMb() < 2048) return;
            next.Tries++;
            bool done = TurnOn(next.Id);
            if (!done) next.OffSince = DateTime.Now.AddMinutes(next.Tries > 1 ? RetryMinutes : 0);
            Log.Write("remote", (done ? "turned Remote Control back on for " : "could not turn Remote Control back on for ") + next.Id + (done ? "" : ", try " + next.Tries));
            Save();
        }

        /// <summary>
        /// How many chats Claude keeps loaded before it refuses to load one that is merely opened: one for every 3 GB of
        /// memory, and at least six. A message sent to a chat goes past it, so more than this may be running.
        /// </summary>
        public static int Limit(long memoryBytes) { return (int)Math.Max(6, memoryBytes / (3L << 30)); }

        /// <summary>The chat to turn on now, last used first, or null. With Claude full, only one that is loaded already.</summary>
        public static RemoteChat Next(List<RemoteChat> list, Dictionary<string, DateTime?> live, int limit, DateTime now)
        {
            return list.Where(c => c.Waiting && (now - c.OffSince).TotalSeconds >= GraceSeconds && (live.Count < limit || live.ContainsKey(c.Id)))
                       .OrderByDescending(c => c.Used).FirstOrDefault();
        }

        /// <summary>
        /// Brings the list up to date with the chats Claude runs now (id to when it was last used, or null while its remote link is down). A chat whose
        /// process ended while Claude went on was closed or put to rest by Claude, and is let go after five minutes.
        /// </summary>
        public static void Track(List<RemoteChat> list, Dictionary<string, DateTime?> live, bool restarted, DateTime now, Func<string, bool> unwanted)
        {
            foreach (var l in live.Where(l => l.Value.HasValue))
            {
                RemoteChat c = list.FirstOrDefault(x => x.Id == l.Key);
                if (c == null) list.Add(c = new RemoteChat { Id = l.Key });
                c.Used = l.Value.Value; c.Seen = now; c.Waiting = false; c.Tries = 0; c.OffSince = default(DateTime);
            }
            foreach (RemoteChat c in list.ToList())
            {
                DateTime? on;
                bool runs = live.TryGetValue(c.Id, out on);
                if (on.HasValue) continue;
                if (restarted) { c.Waiting = true; c.OffSince = now; c.Tries = 0; }
                else if (runs && !c.Waiting) { c.Waiting = true; c.OffSince = now; }
                if (c.Waiting ? unwanted(c.Id) : (now - c.Seen).TotalMinutes > 5) list.Remove(c);
            }
        }

        /// <summary>
        /// The desktop chats Claude runs now, from the file Claude Code keeps for each of its processes. It names the
        /// chat (hostSessionId) and holds bridgeSessionId while the remote link is up. A crash leaves files behind, so
        /// only those of processes that still run and started after Claude did are counted.
        /// </summary>
        static Dictionary<string, DateTime?> Live(DateTime since)
        {
            var live = new Dictionary<string, DateTime?>();
            string folder = Path.Combine(Paths.ClaudeDir, "sessions");
            if (!Directory.Exists(folder)) return live;
            var running = new HashSet<long>();
            foreach (Process p in Process.GetProcessesByName("claude")) { running.Add(p.Id); p.Dispose(); }
            foreach (string file in Directory.GetFiles(folder, "*.json"))
            {
                JObject o = Json.ParseObject(Paths.ReadOrEmpty(file));
                string id = o.Str("hostSessionId");
                if (!IsId(id) || !running.Contains((long)o.Num("pid")) || Moment(o.Num("startedAt")) < since) continue;
                if (o.Str("bridgeSessionId") != "") live[id] = Moment(o.Num("updatedAt"));
                else if (!live.ContainsKey(id)) live[id] = null;
            }
            return live;
        }

        static DateTime Moment(double milliseconds) { return new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddMilliseconds(milliseconds).ToLocalTime(); }

        public static bool IsId(string id) { return Regex.IsMatch(id, "^local_[0-9a-f-]{36}$"); }

        /// <summary>The desktop app's own record of a chat, or null when the chat was deleted.</summary>
        static JObject Record(string id)
        {
            foreach (string folder in ClaudeFiles.DesktopFolders().Select(f => Path.Combine(f, "claude-code-sessions")).Where(Directory.Exists))
                foreach (string file in Directory.GetFiles(folder, id + ".json", SearchOption.AllDirectories))
                    return Json.ParseObject(Paths.ReadOrEmpty(file));
            return null;
        }

        static bool Unwanted(string id) { return Unwanted(Record(id)); }

        /// <summary>A chat that is gone, archived, or whose Remote Control the person switched off is left off.</summary>
        public static bool Unwanted(JObject record)
        {
            return record == null || record.Bool("isArchived") || !record.Bool("remoteControlUserEnabled", true);
        }

        /// <summary>
        /// Opens the chat by its link. A chat that was started from another device connects by being opened; one started on
        /// this PC only loads, and then its Remote Control switch is pressed.
        /// </summary>
        static bool TurnOn(string id)
        {
            JObject record = Record(id);
            if (record == null) return false;
            Process.Start(new ProcessStartInfo("explorer.exe", "\"claude://claude.ai/epitaxy/" + id + "\"") { UseShellExecute = false }).Dispose();
            int pressAfter = record.Has("remoteControlSpawn") ? 25 : 5;
            bool pressed = false;
            var watch = Stopwatch.StartNew();
            while (watch.Elapsed.TotalSeconds < 45 && !stopping)
            {
                Thread.Sleep(1500);
                DateTime? on;
                if (Live(Watcher.State.Since).TryGetValue(id, out on) && on.HasValue) return true;
                if (!pressed && watch.Elapsed.TotalSeconds > pressAfter) pressed = PressSwitch(record.Str("title"));
            }
            return false;
        }

        /// <summary>
        /// Presses the Remote Control switch beside the chat, when Claude shows that chat and the switch is off. A question
        /// Claude may ask afterwards is left for the person.
        /// shortcut: finds the switch by its English name, look for another handle when Claude is translated.
        /// </summary>
        static bool PressSwitch(string title)
        {
            if (title == "") return false;
            try
            {
                foreach (Process p in Process.GetProcessesByName("claude"))
                    using (p)
                    {
                        if (p.MainWindowHandle == IntPtr.Zero) continue;
                        AutomationElement window = AutomationElement.FromHandle(p.MainWindowHandle);
                        if (!window.Current.Name.StartsWith(title, StringComparison.Ordinal)) continue;
                        AutomationElement button = window.FindFirst(TreeScope.Descendants, new AndCondition(
                            new PropertyCondition(AutomationElement.NameProperty, "Remote Control"),
                            new PropertyCondition(AutomationElement.IsTogglePatternAvailableProperty, true)));
                        if (button == null) return false;
                        var toggle = (TogglePattern)button.GetCurrentPattern(TogglePattern.Pattern);
                        if (toggle.Current.ToggleState == ToggleState.Off) toggle.Toggle();
                        return true;
                    }
            }
            catch (Exception e) when (e is ElementNotAvailableException || e is InvalidOperationException || e is COMException || e is TimeoutException || e is ArgumentException) { }
            return false;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct LastInput { public uint Size, Tick; }

        [DllImport("user32.dll")]
        static extern bool GetLastInputInfo(ref LastInput info);

        static long IdleSeconds()
        {
            var i = new LastInput { Size = 8 };
            return GetLastInputInfo(ref i) ? unchecked((uint)Environment.TickCount - i.Tick) / 1000 : 0;
        }

        static void Load()
        {
            JObject o = Json.ParseObject(Paths.ReadOrEmpty(Store));
            DateTime.TryParse(o.Str("claudeStarted"), out claudeStarted);
            chats = new List<RemoteChat>();
            foreach (JObject c in (o.List("chats") ?? new List<object>()).OfType<JObject>().Where(c => IsId(c.Str("id"))))
            {
                var chat = new RemoteChat { Id = c.Str("id"), Waiting = c.Bool("waiting"), Tries = (int)c.Num("tries"), Seen = DateTime.Now };
                DateTime.TryParse(c.Str("used"), out chat.Used); DateTime.TryParse(c.Str("offSince"), out chat.OffSince);
                chats.Add(chat);
            }
        }

        static void Save()
        {
            var o = new JObject();
            o["claudeStarted"] = claudeStarted.ToString("s");
            o["chats"] = chats.Select(c =>
            {
                var j = new JObject();
                j["id"] = c.Id; j["used"] = c.Used.ToString("s"); j["offSince"] = c.OffSince.ToString("s"); j["waiting"] = c.Waiting; j["tries"] = (long)c.Tries;
                return (object)j;
            }).ToList();
            string text = Json.Write(o);
            if (text != Paths.ReadOrEmpty(Store)) Paths.WriteWhole(Store, text);
        }
    }
}
