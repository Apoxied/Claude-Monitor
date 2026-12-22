using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace ClaudeMonitor
{
    /// <summary>
    /// Turns lines of Claude's logs into times without a connection. One failed request is normal on any network, so
    /// three failures within two minutes start one; the first request that works again, or three quiet minutes, end it.
    /// </summary>
    sealed class Outage
    {
        static readonly Regex Failed = new Regex(@"net::ERR_(NAME_NOT_RESOLVED|INTERNET_DISCONNECTED|NETWORK_|CONNECTION_|ADDRESS_UNREACHABLE|TIMED_OUT|PROXY_|TUNNEL_)[A-Z_]*|\b(ENOTFOUND|ECONNRESET|ECONNREFUSED|ETIMEDOUT|EAI_AGAIN|ENETUNREACH|EHOSTUNREACH)\b|(poll error|mint failed) \(network", RegexOptions.Compiled);
        static readonly Regex Works = new Regex(@"\] poll recovered|\] watch: connecting \u2192 connected|\] \[remote-devices-stream\] the device's stream is open|\] \[remote-tools-device\] socket open", RegexOptions.Compiled);
        static readonly Regex Time = new Regex(@"^\d{4}-\d\d-\d\d \d\d:\d\d:\d\d", RegexOptions.Compiled);

        readonly Queue<DateTime> recent = new Queue<DateTime>();
        public bool Down;
        public DateTime Start, End, LastAt;
        public int Errors;
        public string LastError = "";
        public readonly HashSet<string> Kinds = new HashSet<string>();

        /// <summary>When a log line was written, or null for the later lines of an entry that spans several.</summary>
        public static DateTime? When(string line)
        {
            DateTime when;
            return Time.IsMatch(line) && DateTime.TryParseExact(line.Substring(0, 19), "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out when) ? when : (DateTime?)null;
        }

        /// <summary>Takes one line in. True when it ended an outage, which Start, End, Errors and Kinds then describe.</summary>
        public bool Read(DateTime when, string line)
        {
            if (Quiet(when)) return true;
            Match failed = Failed.Match(line);
            if (!failed.Success)
            {
                if (!Works.IsMatch(line)) return false;
                recent.Clear();
                return Finish(when);
            }
            LastAt = when;
            LastError = failed.Value.StartsWith("poll") || failed.Value.StartsWith("mint") ? "network error" : failed.Value;
            recent.Enqueue(when);
            while ((when - recent.Peek()).TotalMinutes > 2) recent.Dequeue();
            if (!Down && recent.Count >= 3) { Down = true; Start = recent.Peek(); Errors = recent.Count - 1; Kinds.Clear(); }
            if (Down) { Errors++; Kinds.Add(LastError); }
            return false;
        }

        /// <summary>Ends an outage that has gone three minutes without another failure, at that last failure.</summary>
        public bool Quiet(DateTime now) { return Down && (now - LastAt).TotalMinutes > 3 && Finish(LastAt); }

        bool Finish(DateTime when)
        {
            if (!Down) return false;
            Down = false; End = when;
            return true;
        }
    }

    /// <summary>The worker that follows the desktop app's logs for connection errors and records each time offline.</summary>
    static class Connection
    {
        static readonly ManualResetEvent Stopping = new ManualResetEvent(false);
        static readonly Dictionary<string, long> Offsets = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        static readonly Outage Now = new Outage();

        public static volatile bool Down;
        public static volatile string Note = "";
        public static event Action<string> Changed;      // the sentence for the tray

        public static void Start() { new Thread(Loop) { IsBackground = true, Name = "connection", Priority = ThreadPriority.BelowNormal }.Start(); }
        public static void Stop() { Stopping.Set(); }

        static void Loop()
        {
            DateTime timingNote = DateTime.MinValue;
            do
            {
                var watch = Stopwatch.StartNew();
                try { Check(); }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { Log.Write("connection", "check failed: " + e.Message); }
                Log.Timing("connection", watch, ref timingNote);
            } while (!Stopping.WaitOne(10000));
        }

        static void Check()
        {
            var lines = new List<KeyValuePair<DateTime, string>>();
            foreach (string folder in ClaudeFiles.LogFolders())
                foreach (string name in new[] { "main.log", "remote-control.log" })
                    foreach (string line in NewLines(Path.Combine(folder, name)))
                    {
                        DateTime? when = Outage.When(line);
                        if (when.HasValue) lines.Add(new KeyValuePair<DateTime, string>(when.Value, line));
                    }
            // The two logs tell one story, so their lines are read in the order they were written.
            foreach (var l in lines.OrderBy(l => l.Key)) if (Now.Read(l.Key, l.Value)) Ended();
            if (Now.Quiet(DateTime.Now)) Ended();

            bool began = Now.Down && !Down;
            if (Now.Down) { Down = true; Note = "No connection since " + Clock.Short(Now.Start) + "   \u00b7   " + Now.LastError; Publish(); }
            if (began)
            {
                Log.Write("connection", "Claude lost its connection: " + Now.LastError);
                Tell("Claude cannot reach Anthropic: " + Now.LastError + ".");
            }
        }

        /// <summary>What was added to a log since the last look. The first look starts at the log's end: older errors are over.</summary>
        static List<string> NewLines(string path)
        {
            var lines = new List<string>();
            if (!File.Exists(path)) return lines;
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                long from;
                if (!Offsets.TryGetValue(path, out from)) { Offsets[path] = stream.Length; return lines; }
                if (stream.Length < from) from = 0;       // Claude started a new log file
                stream.Seek(from, SeekOrigin.Begin);
                var bytes = new byte[Math.Min(stream.Length - from, 4 << 20)];
                int got = stream.Read(bytes, 0, bytes.Length), end = got == 0 ? 0 : Array.LastIndexOf(bytes, (byte)'\n', got - 1) + 1;
                Offsets[path] = from + end;               // an unfinished last line is read again next time
                lines.AddRange(Encoding.UTF8.GetString(bytes, 0, end).Split('\n'));
            }
            return lines;
        }

        static void Ended()
        {
            Incident i = Describe(Now);
            Incidents.Add(i);
            Log.Write("connection", i.Title + ", " + Now.Errors + " errors");
            Down = false; Note = "";
            Publish();
            Tell(i.Title + ". It is back.");
        }

        public static Incident Describe(Outage o)
        {
            double minutes = (o.End - o.Start).TotalMinutes;
            var i = new Incident { When = o.End, CauseId = Incident.Offline, Title = "Had no connection for " + Incidents.Span(minutes), Confidence = "high", RanMinutes = minutes };
            i.Evidence.Add("From " + Clock.Stamp(o.Start) + " to " + Clock.Stamp(o.End));
            i.Evidence.Add(o.Errors + " connection errors in Claude's own logs: " + string.Join(", ", o.Kinds));
            return i;
        }

        static void Tell(string text) { Action<string> changed = Changed; if (changed != null) changed(text); }

        /// <summary>The current state for other programs, in data\connection.json. While offline it is rewritten at every check, so its time shows whether it is fresh.</summary>
        static void Publish()
        {
            var o = new JObject();
            o["down"] = Now.Down; o["since"] = Now.Start.ToString("s"); o["error"] = Now.LastError; o["errors"] = (long)Now.Errors; o["checked"] = DateTime.Now.ToString("s");
            Paths.WriteWhole(Paths.In("connection.json"), Json.Write(o));
        }
    }
}
