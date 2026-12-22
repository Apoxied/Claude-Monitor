using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Principal;
using System.Text;

namespace ClaudeMonitor
{
    /// <summary>Where things are. Every path is worked out at run time; nothing about the machine is compiled in.</summary>
    static class Paths
    {
        public static readonly string App = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');
        public static readonly string Exe = Process.GetCurrentProcess().MainModule.FileName;
        public static readonly string Home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        /// <summary>The program's own data. The --data argument points it elsewhere, which the picture run uses.</summary>
        public static string Data = Path.Combine(App, "data");

        /// <summary>Claude Code's folder. CLAUDE_CONFIG_DIR moves it, as Claude's own documentation says.</summary>
        public static string ClaudeDir
        {
            get
            {
                string moved = Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR");
                return string.IsNullOrEmpty(moved) ? Path.Combine(Home, ".claude") : moved;
            }
        }

        /// <summary>Claude Code's account file (.claude.json): in the home folder, or inside the moved config folder.</summary>
        public static string AccountFile
        {
            get { return Path.Combine(string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR")) ? Home : ClaudeDir, ".claude.json"); }
        }

        public static string In(params string[] parts)
        {
            string p = Data;
            foreach (string part in parts) p = Path.Combine(p, part);
            Directory.CreateDirectory(Path.GetDirectoryName(p));
            return p;
        }

        /// <summary>Replaces a file in one step so a reader never sees half of it.</summary>
        public static void WriteWhole(string path, string text)
        {
            string temp = path + ".new";
            File.WriteAllText(temp, text, new UTF8Encoding(false));
            if (File.Exists(path)) File.Replace(temp, path, null); else File.Move(temp, path);
        }

        public static string ReadOrEmpty(string path)
        {
            try { return File.Exists(path) ? File.ReadAllText(path) : ""; } catch (IOException) { return ""; }
        }
    }

    /// <summary>One line per event in data\logs\(date).log. Safe to call from any thread.</summary>
    static class Log
    {
        static readonly object Gate = new object();

        public static void Write(string area, string text)
        {
            try
            {
                lock (Gate)
                    File.AppendAllText(Paths.In("logs", DateTime.Now.ToString("yyyy-MM-dd") + ".log"),
                        "[" + Clock.Stamp(DateTime.Now) + "] [" + area + "] " + text + Environment.NewLine);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        /// <summary>Deletes log files older than the number of days the user keeps.</summary>
        public static void Prune(int keepDays)
        {
            try
            {
                foreach (string f in Directory.GetFiles(Path.Combine(Paths.Data, "logs"), "*.log"))
                    if (File.GetLastWriteTime(f) < DateTime.Now.AddDays(-keepDays)) File.Delete(f);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        /// <summary>
        /// Notes how long a worker cycle took: always when it passed slowMs, otherwise once an hour per worker. A cycle
        /// that waits on another program or the network is given a limit to match, so the log names real trouble only.
        /// </summary>
        public static void Timing(string worker, Stopwatch watch, ref DateTime lastNote, int slowMs = 250)
        {
            long ms = watch.ElapsedMilliseconds;
            if (ms < slowMs && (DateTime.Now - lastNote).TotalHours < 1) return;
            lastNote = DateTime.Now;
            Write("timing", worker + " cycle " + ms + " ms, process memory " + (Process.GetCurrentProcess().WorkingSet64 >> 20) + " MB");
        }
    }

    /// <summary>The user's choices, kept in data\config.json. Defaults live here and nowhere else.</summary>
    static class Config
    {
        static readonly object Gate = new object();
        static JObject values = Json.ParseObject(Paths.ReadOrEmpty(Path.Combine(Paths.Data, "config.json")));

        static readonly Dictionary<string, object> Defaults = new Dictionary<string, object>
        {
            { "checkSeconds", 20L },          // how often Claude is looked for
            { "reopenClaude", true },         // open Claude again when it is gone
            { "restoreRemote", false },       // turn Remote Control back on for the chats that lose it when Claude restarts
            { "openClaudeAtStart", true },    // open Claude when the monitor starts and Claude is not running
            { "notify", true },               // tray balloon when Claude closed or was reopened, and when an update was installed
            { "limitWarn", true },            // tray balloon when a plan limit reaches limitWarnAt
            { "limitWarnAt", 90L },           // percent
            { "limitWarned", "" },            // which limit windows were already warned about (kept, never typed in)
            { "trayOpens", "overview" },      // the page a click on the tray icon opens
            { "trayUsage", true },            // the tray icon's tooltip shows the weekly figure
            { "theme", "system" },            // system, light or dark
            { "logKeepDays", 30L },
            { "pausedUntil", "" },            // ISO time until which Claude is not reopened
            { "launchTarget", "" },           // how Claude was last found to be started (learned, never typed in)
            { "weekStartsDay", -1L },         // -1: taken from Claude's own weekly reset when known; else 0 = Sunday
            { "weekStartsHour", 0L },
            { "dateFormat", "system" },       // system, or a pattern from Clock.DateFormats
            { "clock", "system" },            // system, 12 or 24
            { "timeZone", "system" },         // system, or a Windows time zone id
            { "focusModel", "fable" },        // the model whose share of the week is called out on the Usage page
            { "claudeApps", "both" },        // which Claude the person uses: desktop, code, both or none
            { "usageMinutes", 2L },          // how often the plan limits are read
            { "updates", "notify" },          // off, notify (look every hour and say so) or auto (look every hour and install)
            { "updateTried", "" },            // the version whose installer was last started
        };

        public static object Get(string key)
        {
            lock (Gate) return values.Has(key) ? values[key] : Defaults[key];
        }

        public static long Int(string key) { object v = Get(key); return v is long ? (long)v : Convert.ToInt64(Defaults[key]); }
        public static bool Flag(string key) { object v = Get(key); return v is bool ? (bool)v : (bool)Defaults[key]; }
        public static string Text(string key) { return Get(key) as string ?? (string)Defaults[key]; }

        public static void Set(string key, object value)
        {
            lock (Gate)
            {
                values[key] = value;
                try { Paths.WriteWhole(Paths.In("config.json"), Json.Write(values)); }
                catch (IOException e) { Log.Write("config", "not saved: " + e.Message); }
            }
        }

        /// <summary>Sets a value given as text (from the installer or the command line), in the type its default has.</summary>
        public static void SetFromText(string key, string value)
        {
            if (!Defaults.ContainsKey(key)) return;
            long number;
            if (Defaults[key] is bool) Set(key, value == "true");
            else if (Defaults[key] is long) { if (long.TryParse(value, out number)) Set(key, number); }
            else Set(key, value);
        }

        public static bool Paused
        {
            get { DateTime until; return DateTime.TryParse(Text("pausedUntil"), out until) && until > DateTime.Now; }
        }
    }

    /// <summary>Runs a console program hidden and returns its exit code and output.</summary>
    static class Shell
    {
        public static int Run(string file, string arguments, out string output, int timeoutMs = 15000)
        {
            output = "";
            try
            {
                var info = new ProcessStartInfo(file, arguments) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
                using (var p = Process.Start(info))
                {
                    var err = p.StandardError.ReadToEndAsync();
                    output = p.StandardOutput.ReadToEnd();
                    if (!p.WaitForExit(timeoutMs)) { p.Kill(); return -1; }
                    output += err.Result;
                    return p.ExitCode;
                }
            }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception || e is InvalidOperationException) { output = e.Message; return -1; }
        }
    }

    /// <summary>
    /// Start with Windows, done as a scheduled task at sign-in. A task is used instead of the Run key because a
    /// program started by Task Scheduler belongs to no other program: nothing that closes can take it along.
    /// </summary>
    static class Startup
    {
        public static bool Enabled
        {
            get { string o; return Shell.Run("schtasks.exe", "/Query /TN \"" + Brand.TaskName + "\"", out o) == 0; }
        }

        public static bool Set(bool on)
        {
            string output;
            if (!on) return Shell.Run("schtasks.exe", "/Delete /F /TN \"" + Brand.TaskName + "\"", out output) == 0 || !Enabled;

            string user = WindowsIdentity.GetCurrent().Name;
            // ExecutionTimeLimit PT0S: without it Task Scheduler ends a task after three days.
            string xml =
                "<?xml version=\"1.0\" encoding=\"UTF-16\"?>\n" +
                "<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">\n" +
                "<RegistrationInfo><Description>Keeps Claude running and reports why it closed.</Description></RegistrationInfo>\n" +
                "<Triggers><LogonTrigger><Enabled>true</Enabled><UserId>" + Escape(user) + "</UserId><Delay>PT15S</Delay></LogonTrigger></Triggers>\n" +
                "<Principals><Principal id=\"Author\"><UserId>" + Escape(user) + "</UserId><LogonType>InteractiveToken</LogonType><RunLevel>LeastPrivilege</RunLevel></Principal></Principals>\n" +
                "<Settings><MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy><DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>" +
                "<StopIfGoingOnBatteries>false</StopIfGoingOnBatteries><AllowHardTerminate>true</AllowHardTerminate><StartWhenAvailable>true</StartWhenAvailable>" +
                "<AllowStartOnDemand>true</AllowStartOnDemand><Enabled>true</Enabled><Hidden>false</Hidden><ExecutionTimeLimit>PT0S</ExecutionTimeLimit><Priority>7</Priority></Settings>\n" +
                "<Actions Context=\"Author\"><Exec><Command>" + Escape(Paths.Exe) + "</Command><WorkingDirectory>" + Escape(Paths.App) + "</WorkingDirectory></Exec></Actions>\n" +
                "</Task>";
            string file = Paths.In("startup-task.xml");
            File.WriteAllText(file, xml, Encoding.Unicode);
            int code = Shell.Run("schtasks.exe", "/Create /F /TN \"" + Brand.TaskName + "\" /XML \"" + file + "\"", out output);
            File.Delete(file);
            if (code != 0) Log.Write("startup", "task not created: " + output.Trim());
            return code == 0;
        }

        static string Escape(string s) { return System.Security.SecurityElement.Escape(s); }
    }

    /// <summary>A settings file of Claude's that the editor can open.</summary>
    sealed class ClaudeFile
    {
        public string Label, Path, Note;
        public bool IsJson { get { return Path.EndsWith(".json", StringComparison.OrdinalIgnoreCase); } }
        public override string ToString() { return Label + (File.Exists(Path) ? "" : "  (not created yet)"); }
    }

    static class ClaudeFiles
    {
        /// <summary>Set only by the picture run, so sample files stand in for the real desktop app's.</summary>
        public static string DesktopFolderForPictures;

        public static string UserSettings { get { return Path.Combine(Paths.ClaudeDir, "settings.json"); } }
        public static string UserRules { get { return Path.Combine(Paths.ClaudeDir, "CLAUDE.md"); } }

        public static List<ClaudeFile> All()
        {
            var list = new List<ClaudeFile>
            {
                new ClaudeFile { Label = "Settings (settings.json)", Path = UserSettings, Note = "Your settings for every project. Project and managed settings can override them." },
                new ClaudeFile { Label = "Your rules (CLAUDE.md)", Path = UserRules, Note = "Instructions Claude reads at the start of every session. Every word here is sent each time, so keep it tight." },
                new ClaudeFile { Label = "Key bindings (keybindings.json)", Path = Path.Combine(Paths.ClaudeDir, "keybindings.json"), Note = "Keyboard shortcuts for Claude Code. Reloaded as soon as the file is saved." },
            };
            foreach (string config in DesktopConfigs())
                list.Add(new ClaudeFile { Label = "Desktop app (claude_desktop_config.json)", Path = config, Note = "The desktop app's own file. Most of it is state the app writes as it runs; only mcpServers and a few preferences are yours. Quit Claude before editing, or it may write over your change." });
            try
            {
                string projects = Path.Combine(Paths.ClaudeDir, "projects");
                if (Directory.Exists(projects))
                    foreach (string dir in Directory.GetDirectories(projects))
                    {
                        string index = Path.Combine(dir, "memory", "MEMORY.md");
                        if (File.Exists(index))
                            list.Add(new ClaudeFile { Label = "Memory index: " + Short(Path.GetFileName(dir)), Path = index, Note = "The memory index of one project. Its first 200 lines load in every session of that project." });
                    }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return list;
        }

        /// <summary>
        /// The desktop app's own folders. Depending on how Claude was installed that is Roaming\Claude, a claude_* folder
        /// under Local\Claude-Data (the Store build), or the Store package's private copy of Roaming.
        /// </summary>
        public static List<string> DesktopFolders()
        {
            if (DesktopFolderForPictures != null) return new List<string> { DesktopFolderForPictures };
            var found = new List<string>();
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            Action<string, string> look = (parent, pattern) =>
            {
                try
                {
                    if (Directory.Exists(parent))
                        foreach (string dir in Directory.GetDirectories(parent, pattern))
                        {
                            string folder = pattern == "Claude_*" ? Path.Combine(dir, "LocalCache", "Roaming", "Claude") : dir;
                            if (Directory.Exists(folder) && !found.Contains(folder)) found.Add(folder);
                        }
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            };
            look(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Claude");
            look(Path.Combine(local, "Claude-Data"), "claude_*");
            look(Path.Combine(local, "Packages"), "Claude_*");
            return found;
        }

        /// <summary>Where the desktop app writes its logs: beside its data, or for the Store build in Local\Claude\logs.</summary>
        public static IEnumerable<string> LogFolders()
        {
            return DesktopFolders().Concat(new[] { Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Claude") }).Select(f => Path.Combine(f, "logs"));
        }

        public static List<string> DesktopConfigs()
        {
            return DesktopFolders().Select(f => Path.Combine(f, "claude_desktop_config.json")).Where(File.Exists).ToList();
        }

        /// <summary>Project folders are named after the full path; the last three parts are enough to tell them apart.</summary>
        static string Short(string projectFolder)
        {
            string[] parts = projectFolder.Split(new[] { '-' }, StringSplitOptions.RemoveEmptyEntries);
            return parts.Length <= 3 ? projectFolder : string.Join("-", parts, parts.Length - 3, 3);
        }

        /// <summary>
        /// Saves a Claude file after copying the old version to data\backups, and lists the change in the change history.
        /// Returns the change's id, or null when the text was already the same.
        /// </summary>
        public static string Save(string path, string text, string why = null)
        {
            string before = Paths.ReadOrEmpty(path);
            if (File.Exists(path))
                File.Copy(path, Paths.In("backups", Path.GetFileName(path) + "." + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".bak"), true);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            Paths.WriteWhole(path, text);
            Log.Write("editor", "saved " + Path.GetFileName(path));
            return Changes.Record(path, before, text, why);
        }
    }
}
