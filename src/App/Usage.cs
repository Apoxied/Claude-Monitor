using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace ClaudeMonitor
{
    /// <summary>Token and timing totals. The same shape is used for one hour, one model, or a sum over any span.</summary>
    sealed class Tally
    {
        public long Input, Output, CacheRead, CacheWrite, Thinking, Messages, ThinkingMs;
        public long Turns, TurnSeconds, LongestSilence;

        public void Add(Tally o)
        {
            Input += o.Input; Output += o.Output; CacheRead += o.CacheRead; CacheWrite += o.CacheWrite; Thinking += o.Thinking;
            Messages += o.Messages; ThinkingMs += o.ThinkingMs; Turns += o.Turns; TurnSeconds += o.TurnSeconds;
            LongestSilence = Math.Max(LongestSilence, o.LongestSilence);
        }

        /// <summary>
        /// Tokens weighted the way they are priced relative to each other: a cached read counts a tenth of fresh input,
        /// a cache write a quarter more, output five times. It ranks usage; it is not a bill.
        /// </summary>
        public double Weighted { get { return Input + CacheWrite * 1.25 + CacheRead * 0.1 + Output * 5.0; } }

        public long AllInput { get { return Input + CacheRead + CacheWrite; } }

        public List<object> ToList() { return new List<object> { Input, Output, CacheRead, CacheWrite, Thinking, Messages, ThinkingMs, Turns, TurnSeconds, LongestSilence }; }

        public static Tally FromList(List<object> l)
        {
            Func<int, long> at = i => i < l.Count && l[i] is long ? (long)l[i] : 0;
            return new Tally { Input = at(0), Output = at(1), CacheRead = at(2), CacheWrite = at(3), Thinking = at(4), Messages = at(5), ThinkingMs = at(6), Turns = at(7), TurnSeconds = at(8), LongestSilence = at(9) };
        }
    }

    /// <summary>
    /// The plan limits as last known. Three sources are read and the newest wins: the usage history the Claude desktop
    /// app keeps for itself, what Claude Code hands this program as its status line command, and figures the person
    /// typed in from Claude's own usage screen. Only the last can hold a single model's figure ("Fable only") and the
    /// exact reset time, because Claude shows those in its apps but writes neither to this PC.
    /// </summary>
    /// <summary>
    /// A free limit reset, as Claude lists it under "Limit resets" on its usage screen. Claude writes nothing about it to
    /// this PC, so the person copies it in; using it happens on Claude's own page, under the person's sign-in.
    /// </summary>
    sealed class FreeReset
    {
        public string Kind;             // what it resets, in Claude's word: Fable
        public DateTime Expires;        // the last day it can be used

        public int DaysLeft { get { return (int)(Expires.Date - DateTime.Today).TotalDays; } }

        /// <summary>The reset on record, or null when there is none or its day has passed.</summary>
        public static FreeReset Read()
        {
            JObject o = Json.ParseObject(Paths.ReadOrEmpty(Path.Combine(Paths.Data, "reset.json")));
            DateTime expires;
            if (o.Str("kind") == "" || !DateTime.TryParse(o.Str("expires"), out expires) || expires.Date < DateTime.Today) return null;
            return new FreeReset { Kind = o.Str("kind"), Expires = expires.Date };
        }

        /// <summary>Records a reset, or with an empty kind records that there is none.</summary>
        public static void Save(string kind, DateTime expires)
        {
            var o = new JObject();
            o["kind"] = kind; o["expires"] = expires.ToString("yyyy-MM-dd");
            Paths.WriteWhole(Paths.In("reset.json"), Json.Write(o));
            Log.Write("usage", kind == "" ? "no free reset on record" : "free " + kind + " reset on record, expires " + Clock.Date(expires));
        }

        /// <summary>Reads an expiry the way Claude writes it ("Mar 9", no year): the next such day from <paramref name="today"/> on. Null when it is not a date.</summary>
        public static DateTime? Day(string text, DateTime today)
        {
            DateTime day;
            bool hasYear = System.Text.RegularExpressions.Regex.IsMatch(text, @"\d{4}");
            if (!DateTime.TryParse(text + (hasYear ? "" : " " + today.Year), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out day)
                && !DateTime.TryParse(text, out day)) return null;
            return !hasYear && day.Date < today.Date ? day.Date.AddYears(1) : day.Date;
        }
    }

    sealed class Limits
    {
        public DateTime Seen;
        public double? FiveHour, SevenDay;
        public DateTime? FiveHourResets, SevenDayResets;
        public string Source = "", WeekSource;      // who recorded the figures
        public DateTime FiveSeen;                   // when they were recorded
        public double? Focus;               // the called-out model's own weekly percentage, when Claude lists it
        public DateTime FocusSeen;

        sealed class Sample { public DateTime At; public double? Five, Week; }

        /// <summary>True when Claude's settings name this program as the status line command.</summary>
        public static bool Connected
        {
            get
            {
                JObject line = Json.ParseObject(Paths.ReadOrEmpty(ClaudeFiles.UserSettings)).Obj("statusLine");
                return line != null && line.Str("command").Contains("--statusline") && line.Str("command").IndexOf(Install.ExeName, StringComparison.OrdinalIgnoreCase) >= 0;
            }
        }

        static DateTime Epoch(double seconds) { return new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(seconds).ToLocalTime(); }

        /// <summary>Every recorded percentage, oldest first: the desktop app's own record, when the desktop app is in use, and this program's.</summary>
        static List<Sample> Samples()
        {
            var list = new List<Sample>();
            // The desktop app's file: {"samples": [{"t": milliseconds, "u": {"fh": five-hour percent, "sd": seven-day percent}}]}
            foreach (string folder in ClaudeApps.Chosen("desktop") ? ClaudeFiles.DesktopFolders() : new List<string>())
                foreach (object entry in Json.ParseObject(Paths.ReadOrEmpty(Path.Combine(folder, "plan-usage-history.json"))).List("samples") ?? new List<object>())
                {
                    var s = entry as JObject;
                    JObject u = s == null ? null : s.Obj("u");
                    if (u == null) continue;
                    list.Add(new Sample { At = Epoch(s.Num("t") / 1000), Five = u.Has("fh") ? u.Num("fh") : (double?)null, Week = u.Has("sd") ? u.Num("sd") : (double?)null });
                }
            string own = Path.Combine(Paths.Data, "limits-history.csv");
            try
            {
                if (File.Exists(own))
                    foreach (string line in File.ReadLines(own))
                    {
                        string[] f = line.Split(',');
                        DateTime at; double five, week;
                        if (f.Length < 3 || !DateTime.TryParse(f[0], out at)) continue;
                        list.Add(new Sample { At = at, Five = double.TryParse(f[1], out five) ? five : (double?)null, Week = double.TryParse(f[2], out week) ? week : (double?)null });
                    }
            }
            catch (IOException) { }
            return list.OrderBy(s => s.At).ToList();
        }

        /// <summary>
        /// Claude Code keeps its last reading of the plan limits in its account file, under cachedUsageUtilization, while it
        /// is signed in. Only that key and the account id beside it are read. When the reading is the newest known, it is
        /// taken, and with it the called-out model's own week when Claude lists one (seven_day_ followed by the model's name).
        /// </summary>
        public static void FromCache(Limits l, JObject accountFile)
        {
            JObject cache = accountFile.Obj("cachedUsageUtilization"), account = accountFile.Obj("oauthAccount");
            JObject use = cache == null ? null : cache.Obj("utilization");
            if (use == null || account == null || cache.Str("accountUuid") == "" || cache.Str("accountUuid") != account.Str("accountUuid")) return;
            DateTime fetched = Epoch(cache.Num("fetchedAtMs") / 1000);
            JObject five = use.Obj("five_hour"), week = use.Obj("seven_day"), one = use.Obj("seven_day_" + Config.Text("focusModel"));
            if (fetched <= l.Seen || (five == null && week == null)) return;
            DateTime resets;
            l.Seen = fetched; l.Source = "Claude Code";
            l.FiveHour = five != null && five.Has("utilization") ? five.Num("utilization") : (double?)null;
            l.SevenDay = week != null && week.Has("utilization") ? week.Num("utilization") : (double?)null;
            l.FiveHourResets = five != null && DateTime.TryParse(five.Str("resets_at"), out resets) ? resets : (DateTime?)null;
            l.SevenDayResets = week != null && DateTime.TryParse(week.Str("resets_at"), out resets) ? resets : (DateTime?)null;
            if (one != null && one.Has("utilization")) { l.Focus = one.Num("utilization"); l.FocusSeen = fetched; }
        }

        public static Limits Read()
        {
            JObject o = Json.ParseObject(Paths.ReadOrEmpty(Path.Combine(Paths.Data, "limits.json")));
            var l = new Limits { Source = "Claude Code" };
            DateTime.TryParse(o.Str("seen"), out l.Seen);
            if (o.Has("fiveHour")) l.FiveHour = o.Num("fiveHour");
            if (o.Has("sevenDay")) l.SevenDay = o.Num("sevenDay");
            if (o.Has("fiveHourResets")) l.FiveHourResets = Epoch(o.Num("fiveHourResets"));
            if (o.Has("sevenDayResets")) l.SevenDayResets = Epoch(o.Num("sevenDayResets"));
            if (o.Has("focus")) { l.Focus = o.Num("focus"); l.FocusSeen = l.Seen; }

            Sample newest = Samples().LastOrDefault();
            if (newest != null && newest.At > l.Seen)
            {
                l.Seen = newest.At; l.FiveHour = newest.Five; l.SevenDay = newest.Week; l.Source = "the Claude app";
            }

            FromCache(l, Json.ParseObject(Paths.ReadOrEmpty(Paths.AccountFile)));

            l.FiveSeen = l.Seen;
            l.WeekSource = l.Source;
            return l;
        }

        /// <summary>
        /// Called when the program runs as Claude's status line command. Claude passes the session's facts as JSON on
        /// standard input; the limits are saved for the usage page and one short line is handed back to show.
        /// </summary>
        public static string FromStatusLine(string json)
        {
            JObject input = Json.ParseObject(json), rate = input.Obj("rate_limits") ?? new JObject();
            JObject five = rate.Obj("five_hour"), week = rate.Obj("seven_day"), window = input.Obj("context_window");
            var o = new JObject();
            o["seen"] = DateTime.Now.ToString("s");
            if (five != null) { o["fiveHour"] = five.Num("used_percentage"); o["fiveHourResets"] = five.Num("resets_at"); }
            if (week != null) { o["sevenDay"] = week.Num("used_percentage"); o["sevenDayResets"] = week.Num("resets_at"); }
            if (five != null || week != null)
            {
                Paths.WriteWhole(Paths.In("limits.json"), Json.Write(o));
                // One sample every ten minutes is enough to compare this week with earlier weeks.
                string history = Paths.In("limits-history.csv");
                if (!File.Exists(history) || File.GetLastWriteTime(history) < DateTime.Now.AddMinutes(-10))
                    File.AppendAllText(history, DateTime.Now.ToString("s") + "," + (five == null ? "" : five.Num("used_percentage").ToString("0.#")) + "," +
                        (week == null ? "" : week.Num("used_percentage").ToString("0.#")) + "\n");
            }
            var parts = new List<string>();
            if (five != null) parts.Add("5h " + five.Num("used_percentage").ToString("0") + "%");
            if (week != null) parts.Add("week " + week.Num("used_percentage").ToString("0") + "%");
            if (window != null && window.Has("used_percentage")) parts.Add("context " + window.Num("used_percentage").ToString("0") + "%");
            return string.Join("  |  ", parts);
        }

        /// <summary>
        /// Where the usage week most likely began, worked out from the recordings. The weekly percentage falls only when
        /// Claude resets it, so the reset lies between a high recording and the low one after it; and it cannot lie in
        /// any stretch where the percentage only rose. Both facts repeat every seven days. The newest fall gives the
        /// window, the other falls and rises narrow it, and its middle is carried forward a week at a time.
        /// Null when no fall is on record.
        /// </summary>
        public static DateTime? InferredWeekStart() { return InferWeekStart(Samples(), DateTime.Now); }

        static DateTime? InferWeekStart(List<Sample> all, DateTime now)
        {
            List<Sample> samples = all.Where(s => s.Week.HasValue).ToList();
            int fall = -1;
            for (int i = samples.Count - 1; i > 0 && fall < 0; i--)
                if (samples[i - 1].Week.Value - samples[i].Week.Value >= 15) fall = i;
            if (fall < 0) return null;
            DateTime low = samples[fall - 1].At, high = samples[fall].At;
            TimeSpan week = TimeSpan.FromDays(7);

            for (int i = 1; i < samples.Count; i++)
            {
                if (i == fall) continue;
                bool fell = samples[i - 1].Week.Value - samples[i].Week.Value >= 15, rose = samples[i].Week.Value >= samples[i - 1].Week.Value;
                if (!fell && !rose || (samples[i].At - samples[i - 1].At) >= week) continue;
                for (int k = -8; k <= 8; k++)
                {
                    DateTime from = samples[i - 1].At.AddDays(7 * k), to = samples[i].At.AddDays(7 * k);
                    if (to <= low || from >= high) continue;
                    if (fell) { if (from > low) low = from; if (to < high) high = to; }
                    else if (from <= low) low = to < high ? to : high;      // no reset here: the window starts after this rise
                    else if (to >= high) high = from;                       // or ends before it
                }
            }
            DateTime start = low + TimeSpan.FromTicks((high - low).Ticks / 2);
            // Carried forward only as far as the newest recording: a new week is not assumed before a recording could show it.
            DateTime newest = samples[samples.Count - 1].At < now ? samples[samples.Count - 1].At : now;
            while (start + week <= newest) start += week;
            return start;
        }

        /// <summary>Runs the week-start reasoning on given recordings (hours before now, weekly percent), for the self-check.</summary>
        public static DateTime? InferWeekStartFrom(DateTime now, params double[] hoursAgoAndPercent)
        {
            var list = new List<Sample>();
            for (int i = 0; i + 1 < hoursAgoAndPercent.Length; i += 2) list.Add(new Sample { At = now.AddHours(-hoursAgoAndPercent[i]), Week = hoursAgoAndPercent[i + 1] });
            return InferWeekStart(list, now);
        }

        /// <summary>The weekly percentage at the same point of earlier weeks, averaged, or null when there are no samples.</summary>
        public static double? UsualWeekPercent(DateTime weekStart, out int weeks)
        {
            TimeSpan into = DateTime.Now - weekStart;
            var best = new Dictionary<int, KeyValuePair<double, double>>();     // weeks back -> (distance in hours, percent)
            foreach (Sample s in Samples().Where(s => s.Week.HasValue))
                for (int back = 1; back <= 8; back++)
                {
                    // Only a recording from inside that same week counts: one from just after its reset would read near zero.
                    DateTime began = weekStart.AddDays(-7 * back);
                    if (s.At < began || s.At >= began.AddDays(7)) continue;
                    double distance = Math.Abs((s.At - (began + into)).TotalHours);
                    if (distance <= 12 && (!best.ContainsKey(back) || distance < best[back].Key)) best[back] = new KeyValuePair<double, double>(distance, s.Week.Value);
                }
            weeks = best.Count;
            return weeks == 0 ? (double?)null : best.Values.Average(p => p.Value);
        }

        /// <summary>
        /// An estimate of a weekly percentage right now, for when the last figure is old. The figure itself says how many
        /// weighted tokens one percent took (the tokens used from the start of the week up to the figure, divided by it);
        /// the tokens used since are converted at that rate. <paramref name="model"/> narrows the tokens to one model.
        /// Null when the figure is missing or nothing was used since.
        /// </summary>
        public static double? Now(double? percent, DateTime seen, DateTime weekStart, string model)
        {
            if (!percent.HasValue || percent.Value <= 0 || seen <= weekStart) return null;
            Func<DateTime, DateTime, double> used = (from, to) => Usage.Between(from, to).Where(m => m.Key != "" && (model == null || m.Key.IndexOf(model, StringComparison.OrdinalIgnoreCase) >= 0)).Sum(m => m.Value.Weighted);
            double perPercent = used(weekStart, seen) / percent.Value, since = used(seen, DateTime.Now);
            if (perPercent <= 0 || since <= 0) return null;
            return Math.Min(100, percent.Value + since / perPercent);
        }
    }

    /// <summary>
    /// Reads Claude Code's session transcripts and keeps hourly totals. The transcripts can run to gigabytes, so each
    /// file is read once, as bytes, from where the last read stopped; nothing is decoded into strings.
    /// </summary>
    static class Usage
    {
        sealed class FileState { public string Path; public bool Peer, Backfill; public long CountFrom; public long Offset, LastLine, TurnStart, LastAssistant; public string LastId = ""; public long[] LastUsage = new long[5]; }

        static readonly object Gate = new object();
        static readonly Dictionary<long, Dictionary<string, Tally>> Hours = new Dictionary<long, Dictionary<string, Tally>>();
        static readonly Dictionary<string, FileState> Files = new Dictionary<string, FileState>(StringComparer.OrdinalIgnoreCase);
        // Per conversation (transcript file) and hour. Turns another session started are kept under the file's path plus
        // PeerMark, so the page can say how much of a conversation's use came from messages between sessions.
        static readonly Dictionary<long, Dictionary<string, Tally>> Sessions = new Dictionary<long, Dictionary<string, Tally>>();
        static readonly Dictionary<string, string> Names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        const string PeerMark = "|peer";
        static readonly ManualResetEvent Wake = new ManualResetEvent(false);
        static Thread thread;
        static volatile bool stopping;
        static DateTime timingNote = DateTime.MinValue;

        public static volatile string Status = "Reading Claude's transcripts...";
        public static volatile bool Watched;        // true while a window that shows usage is open: read once a minute instead of every five
        public static event Action Updated;

        static string Store { get { return Paths.In("usage.json"); } }

        public static void Start()
        {
            Load();
            thread = new Thread(Loop) { IsBackground = true, Name = "usage", Priority = ThreadPriority.Lowest };
            thread.Start();
        }

        public static void Stop() { stopping = true; Wake.Set(); }
        public static void ReadNow() { Wake.Set(); }

        static void Loop()
        {
            Thread.Sleep(3000);
            while (!stopping)
            {
                var watch = Stopwatch.StartNew();
                try { Scan(); }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { Log.Write("usage", "scan failed: " + e.Message); }
                Log.Timing("usage", watch, ref timingNote);
                if (Updated != null) Updated();
                Wake.Reset();
                Wake.WaitOne(TimeSpan.FromMinutes(Watched ? 1 : 5));
            }
        }

        // ---- reading ----

        static readonly byte[] KTimestamp = Bytes("\"timestamp\":\""), KAssistant = Bytes("\"type\":\"assistant\""), KUser = Bytes("\"type\":\"user\""),
            KToolResult = Bytes("\"type\":\"tool_result\""), KUsage = Bytes("\"usage\":{"), KModel = Bytes("\"model\":\""), KId = Bytes("\"id\":\"msg_"),
            KThinkMs = Bytes("\"thinkingDurationMs\":"), KSidechain = Bytes("\"isSidechain\":true"), KCwd = Bytes("\"cwd\":\"");
        // How Claude marks a prompt that another session or a background job sent, rather than the person.
        static readonly byte[][] KPeer = { Bytes("<cross-session-message"), Bytes("<side-sessions-event"), Bytes("<task-notification") };
        static readonly byte[][] KUsageFields = { Bytes("\"input_tokens\":"), Bytes("\"output_tokens\":"), Bytes("\"cache_read_input_tokens\":"), Bytes("\"cache_creation_input_tokens\":"), Bytes("\"thinking_tokens\":") };

        static byte[] Bytes(string s) { return Encoding.ASCII.GetBytes(s); }

        static void Scan()
        {
            string projects = Path.Combine(Paths.ClaudeDir, "projects");
            if (!Directory.Exists(projects)) { Status = "Claude's transcript folder was not found."; return; }
            long read = 0, total = 0;
            byte[] chunk = new byte[1 << 20], line = new byte[1 << 16];
            foreach (string path in Directory.EnumerateFiles(projects, "*.jsonl", SearchOption.AllDirectories))
            {
                if (stopping) return;
                FileState state;
                lock (Gate) if (!Files.TryGetValue(path, out state)) Files[path] = state = new FileState { Path = path };
                long length;
                try { length = new FileInfo(path).Length; } catch (IOException) { continue; }
                if (length < state.Offset) state.Offset = length;       // the file was rewritten shorter: skip to its end rather than count it twice
                if (length == state.Offset) continue;
                try { long got = ReadFile(path, state, chunk, ref line); read += got; total += got; }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                if (read > (64 << 20)) { read = 0; Save(); Status = "Reading Claude's transcripts (first time takes a minute)..."; Thread.Sleep(15); }
            }
            Forget(projects);
            if (total > 0) Save();
            // A first read can grow the line buffer to the size of the longest transcript line; hand that memory back.
            if (line.Length > (4 << 20)) { line = null; GC.Collect(); }
            Status = "Transcripts read at " + Clock.Time(DateTime.Now, false) + ".";
        }

        static long ReadFile(string path, FileState state, byte[] chunk, ref byte[] line)
        {
            long total = 0;
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16, FileOptions.SequentialScan))
            {
                stream.Seek(state.Offset, SeekOrigin.Begin);
                int used = 0, got;
                long lineStart = state.Offset;
                while ((got = stream.Read(chunk, 0, chunk.Length)) > 0)
                {
                    total += got;
                    for (int i = 0; i < got; i++)
                    {
                        byte b = chunk[i];
                        if (b != (byte)'\n')
                        {
                            if (used == line.Length) Array.Resize(ref line, line.Length * 2);
                            line[used++] = b;
                            continue;
                        }
                        state.Backfill = lineStart < state.CountFrom;
                        lineStart += used + 1;
                        lock (Gate) Line(line, used, state);
                        used = 0;
                    }
                    if (stopping) break;
                }
                state.Offset = lineStart;       // an unfinished last line is read again next time
            }
            return total;
        }

        /// <summary>Takes what is needed from one transcript line: its time, and for an answer its token counts.</summary>
        static void Line(byte[] b, int n, FileState s)
        {
            int at = FindLast(b, n, KTimestamp);
            if (at < 0 || at + 13 + 19 > n) return;
            long time = Seconds(b, at + 13);
            if (time == 0) return;
            bool sidechain = Find(b, 0, n, KSidechain) >= 0;
            if (s.Path != null && !Names.ContainsKey(s.Path)) NameFrom(b, n, s.Path);

            if (FindLast(b, n, KAssistant) >= 0)
            {
                if (!sidechain && !s.Backfill) { Silence(s, time); s.LastAssistant = time; }
                int usage = Find(b, 0, n, KUsage), model = Find(b, 0, n, KModel);
                if (usage < 0 || model < 0 || b[model + 9] == (byte)'<') return;
                string name = Encoding.ASCII.GetString(b, model + 9, Math.Max(0, Find(b, model + 9, Math.Min(n, model + 90), (byte)'"') - model - 9));
                var counts = new long[5];
                int end = Math.Min(n, usage + 700);
                for (int f = 0; f < 5; f++) { int p = Find(b, usage, end, KUsageFields[f]); if (p >= 0) counts[f] = Number(b, p + KUsageFields[f].Length, n); }

                // One answer is written as several lines (one per block) that repeat its usage; only the change is added.
                int idAt = Find(b, 0, n, KId);
                string id = idAt < 0 ? "" : Encoding.ASCII.GetString(b, idAt + 6, Math.Min(40, n - idAt - 6));
                bool same = id != "" && id == s.LastId;
                var change = new Tally
                {
                    Input = counts[0] - (same ? s.LastUsage[0] : 0), Output = counts[1] - (same ? s.LastUsage[1] : 0),
                    CacheRead = counts[2] - (same ? s.LastUsage[2] : 0), CacheWrite = counts[3] - (same ? s.LastUsage[3] : 0),
                    Thinking = counts[4] - (same ? s.LastUsage[4] : 0), Messages = same ? 0 : 1,
                };
                s.LastId = id; s.LastUsage = counts;
                int think = Find(b, usage, n, KThinkMs);
                if (think >= 0) change.ThinkingMs = Number(b, think + KThinkMs.Length, n);
                if (!s.Backfill) Bucket(time, name).Add(change);
                if (!sidechain) SessionBucket(time, s).Add(change);
            }
            else if (!sidechain && FindLast(b, n, KUser) >= 0)
            {
                if (Find(b, 0, n, KToolResult) >= 0) { if (!s.Backfill) Silence(s, time); return; }
                // A new prompt closes the turn before it.
                if (!s.Backfill && s.TurnStart > 0 && s.LastAssistant > s.TurnStart)
                {
                    Tally t = Bucket(s.TurnStart, "");
                    t.Turns++; t.TurnSeconds += Math.Min(4 * 3600, s.LastAssistant - s.TurnStart);
                }
                if (!s.Backfill) { s.TurnStart = s.LastLine = time; s.LastAssistant = 0; }
                s.Peer = KPeer.Any(k => Find(b, 0, n, k) >= 0);
                SessionBucket(time, s).Turns++;
            }
        }

        /// <summary>Tracks the longest wait between two lines of one turn. Waits over half an hour are the user being away, not Claude.</summary>
        static void Silence(FileState s, long time)
        {
            long gap = time - s.LastLine;
            if (s.TurnStart > 0 && gap > 0 && gap < 1800)
            {
                Tally t = Bucket(s.TurnStart, "");
                if (gap > t.LongestSilence) t.LongestSilence = gap;
            }
            s.LastLine = time;
        }

        /// <summary>The totals for one hour and one model. Turn timing is kept under the model name "".</summary>
        static Tally Bucket(long utcSeconds, string model)
        {
            long hour = (long)(Epoch.AddSeconds(utcSeconds).ToLocalTime() - Epoch).TotalHours;
            Dictionary<string, Tally> models;
            if (!Hours.TryGetValue(hour, out models)) Hours[hour] = models = new Dictionary<string, Tally>();
            Tally t;
            if (!models.TryGetValue(model, out t)) models[model] = t = new Tally();
            return t;
        }

        /// <summary>The totals for one hour of one conversation, under the turns the person started or those another session started.</summary>
        static Tally SessionBucket(long utcSeconds, FileState s)
        {
            long hour = (long)(Epoch.AddSeconds(utcSeconds).ToLocalTime() - Epoch).TotalHours;
            Dictionary<string, Tally> conversations;
            if (!Sessions.TryGetValue(hour, out conversations)) Sessions[hour] = conversations = new Dictionary<string, Tally>(StringComparer.OrdinalIgnoreCase);
            string key = (s.Path ?? "") + (s.Peer ? PeerMark : "");
            Tally t;
            if (!conversations.TryGetValue(key, out t)) conversations[key] = t = new Tally();
            return t;
        }

        /// <summary>A conversation is shown by the last folder of the place it ran in; the rest of the path is never kept.</summary>
        static void NameFrom(byte[] b, int n, string path)
        {
            int at = Find(b, 0, n, KCwd);
            if (at < 0) return;
            int start = at + KCwd.Length, end = start;
            while (end < n && b[end] != (byte)'"') end++;
            string cwd = Encoding.UTF8.GetString(b, start, end - start).Replace("\\\\", "\\").TrimEnd('\\', '/');
            int cut = Math.Max(cwd.LastIndexOf('\\'), cwd.LastIndexOf('/'));
            Names[path] = cut < 0 ? cwd : cwd.Substring(cut + 1);
        }

        static readonly DateTime Epoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        static int Find(byte[] b, int from, int to, byte[] key)
        {
            int last = to - key.Length;
            for (int i = from; i <= last; i++)
            {
                if (b[i] != key[0]) continue;
                int k = 1;
                while (k < key.Length && b[i + k] == key[k]) k++;
                if (k == key.Length) return i;
            }
            return -1;
        }

        static int Find(byte[] b, int from, int to, byte one) { int i = Array.IndexOf(b, one, from, Math.Max(0, to - from)); return i < 0 ? from : i; }

        static int FindLast(byte[] b, int n, byte[] key)
        {
            for (int i = n - key.Length; i >= 0; i--)
            {
                if (b[i] != key[0]) continue;
                int k = 1;
                while (k < key.Length && b[i + k] == key[k]) k++;
                if (k == key.Length) return i;
            }
            return -1;
        }

        static long Number(byte[] b, int at, int n)
        {
            long v = 0;
            while (at < n && b[at] >= (byte)'0' && b[at] <= (byte)'9') v = v * 10 + (b[at++] - (byte)'0');
            return v;
        }

        /// <summary>Reads "2026-01-31T12:34:56" at a position as seconds since 1970, UTC. Returns 0 when the text is not a time.</summary>
        static long Seconds(byte[] b, int at)
        {
            Func<int, int, int> digits = (start, count) => { int v = 0; for (int i = 0; i < count; i++) { int d = b[at + start + i] - '0'; if (d < 0 || d > 9) return -1; v = v * 10 + d; } return v; };
            int year = digits(0, 4), month = digits(5, 2), day = digits(8, 2), hour = digits(11, 2), minute = digits(14, 2), second = digits(17, 2);
            if (year < 2000 || month < 1 || month > 12 || day < 1 || day > 31 || hour < 0 || hour > 23 || minute < 0 || minute > 59 || second < 0 || second > 59) return 0;
            try { return (long)(new DateTime(year, month, day, hour, minute, second, DateTimeKind.Utc) - Epoch).TotalSeconds; }
            catch (ArgumentOutOfRangeException) { return 0; }
        }

        // ---- keeping ----

        /// <summary>Drops files Claude has deleted and hours older than 70 days.</summary>
        static void Forget(string projects)
        {
            lock (Gate)
            {
                foreach (string gone in Files.Keys.Where(p => !File.Exists(p)).ToList()) Files.Remove(gone);
                long oldest = (long)(DateTime.Now.AddDays(-70) - Epoch).TotalHours;
                foreach (long hour in Hours.Keys.Where(h => h < oldest).ToList()) Hours.Remove(hour);
                long week = (long)(DateTime.Now.AddDays(-8) - Epoch).TotalHours;
                foreach (long hour in Sessions.Keys.Where(h => h < week).ToList()) Sessions.Remove(hour);
                foreach (string gone in Names.Keys.Where(p => !Files.ContainsKey(p)).ToList()) Names.Remove(gone);
            }
        }

        static void Save()
        {
            var root = new JObject();
            lock (Gate)
            {
                var files = new JObject();
                foreach (var f in Files)
                    files[f.Key] = new List<object> { f.Value.Offset, f.Value.LastLine, f.Value.TurnStart, f.Value.LastAssistant, f.Value.LastId }
                        .Concat(f.Value.LastUsage.Cast<object>()).ToList();
                var hours = new JObject();
                foreach (var h in Hours.OrderBy(h => h.Key))
                {
                    var models = new JObject();
                    foreach (var m in h.Value) models[m.Key] = m.Value.ToList();
                    hours[h.Key.ToString()] = models;
                }
                var sessions = new JObject();
                foreach (var h in Sessions.OrderBy(h => h.Key))
                {
                    var conversations = new JObject();
                    foreach (var c in h.Value) conversations[c.Key] = c.Value.ToList();
                    sessions[h.Key.ToString()] = conversations;
                }
                var names = new JObject();
                foreach (var name in Names) names[name.Key] = name.Value;
                root["files"] = files; root["hours"] = hours; root["sessions"] = sessions; root["names"] = names;
            }
            try { Paths.WriteWhole(Store, Json.Write(root).Replace("\n      ", " ").Replace("\n    ]", " ]")); }
            catch (IOException e) { Log.Write("usage", "not saved: " + e.Message); }
        }

        static void Load()
        {
            JObject root = Json.ParseObject(Paths.ReadOrEmpty(Store));
            JObject files = root.Obj("files") ?? new JObject(), hours = root.Obj("hours") ?? new JObject(),
                sessions = root.Obj("sessions") ?? new JObject(), names = root.Obj("names") ?? new JObject();
            foreach (string path in files.Keys)
            {
                var l = files.List(path);
                if (l == null || l.Count < 10) continue;
                var s = new FileState { Path = path, Offset = (long)l[0], LastLine = (long)l[1], TurnStart = (long)l[2], LastAssistant = (long)l[3], LastId = (string)l[4] };
                for (int i = 0; i < 5; i++) s.LastUsage[i] = (long)l[5 + i];
                Files[path] = s;
            }
            foreach (string hour in hours.Keys)
            {
                var models = new Dictionary<string, Tally>();
                foreach (string model in hours.Obj(hour).Keys) models[model] = Tally.FromList(hours.Obj(hour).List(model));
                Hours[long.Parse(hour)] = models;
            }
            foreach (string hour in sessions.Keys)
            {
                var conversations = new Dictionary<string, Tally>(StringComparer.OrdinalIgnoreCase);
                foreach (string key in sessions.Obj(hour).Keys) conversations[key] = Tally.FromList(sessions.Obj(hour).List(key));
                Sessions[long.Parse(hour)] = conversations;
            }
            foreach (string path in names.Keys) Names[path] = names.Str(path);
            // A store written before conversations were counted: read the last eight days of transcripts again, counting
            // only the per-conversation figures, so the totals already kept are not added twice.
            if (root.Obj("sessions") == null)
                foreach (FileState s in Files.Values)
                {
                    DateTime changed;
                    try { changed = File.GetLastWriteTime(s.Path); } catch (IOException) { continue; }
                    if (changed < DateTime.Now.AddDays(-8)) continue;
                    s.CountFrom = s.Offset; s.Offset = 0; s.LastId = ""; s.LastUsage = new long[5];
                }
        }

        /// <summary>Loads the stored totals without starting the reader, for the picture run.</summary>
        public static void LoadForPictures() { lock (Gate) { Hours.Clear(); Files.Clear(); Sessions.Clear(); Names.Clear(); Load(); } Status = "Transcripts read at " + Clock.Time(DateTime.Now, false) + "."; }

        /// <summary>Runs transcript text through the line reader and returns what it added up, for the self-check.</summary>
        public static Tally ReadSample(string jsonl)
        {
            lock (Gate)
            {
                Hours.Clear(); Sessions.Clear(); Names.Clear();
                var state = new FileState { Path = "sample.jsonl" };
                foreach (string line in jsonl.Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    byte[] bytes = Encoding.UTF8.GetBytes(line);
                    Line(bytes, bytes.Length, state);
                }
                var all = new Tally();
                foreach (var hour in Hours.Values) foreach (Tally t in hour.Values) all.Add(t);
                SampleConversation = SessionsBetween(new DateTime(1970, 1, 1), new DateTime(3000, 1, 1)).FirstOrDefault();
                Hours.Clear(); Sessions.Clear(); Names.Clear();
                return all;
            }
        }

        /// <summary>What the last ReadSample found for its one conversation, for the self-check.</summary>
        public static SessionUse SampleConversation;

        /// <summary>One conversation's use over a span: all of it, the part in turns another session started, and its name.</summary>
        public sealed class SessionUse { public string Name; public Tally All = new Tally(), FromPeers = new Tally(); }

        /// <summary>Conversations with any answer between two local times, heaviest first.</summary>
        public static List<SessionUse> SessionsBetween(DateTime from, DateTime to)
        {
            long first = (long)Math.Floor((from - Epoch).TotalHours), last = (long)Math.Ceiling((to - Epoch).TotalHours);
            var byPath = new Dictionary<string, SessionUse>(StringComparer.OrdinalIgnoreCase);
            lock (Gate)
                foreach (var h in Sessions)
                {
                    if (h.Key < first || h.Key >= last) continue;
                    foreach (var c in h.Value)
                    {
                        bool peer = c.Key.EndsWith(PeerMark, StringComparison.Ordinal);
                        string path = peer ? c.Key.Substring(0, c.Key.Length - PeerMark.Length) : c.Key;
                        SessionUse use;
                        if (!byPath.TryGetValue(path, out use))
                        {
                            string name;
                            byPath[path] = use = new SessionUse { Name = Names.TryGetValue(path, out name) ? name : System.IO.Path.GetFileNameWithoutExtension(path) };
                        }
                        use.All.Add(c.Value);
                        if (peer) use.FromPeers.Add(c.Value);
                    }
                }
            return byPath.Values.Where(u => u.All.Messages > 0).OrderByDescending(u => u.All.Weighted).ToList();
        }

        // ---- asking ----

        /// <summary>Totals per model between two local times. The key "" holds turn timing.</summary>
        public static Dictionary<string, Tally> Between(DateTime from, DateTime to)
        {
            long first = (long)Math.Floor((from - Epoch).TotalHours), last = (long)Math.Ceiling((to - Epoch).TotalHours);
            var sum = new Dictionary<string, Tally>();
            lock (Gate)
                foreach (var h in Hours)
                {
                    if (h.Key < first || h.Key >= last) continue;
                    foreach (var m in h.Value)
                    {
                        Tally t;
                        if (!sum.TryGetValue(m.Key, out t)) sum[m.Key] = t = new Tally();
                        t.Add(m.Value);
                    }
                }
            return sum;
        }

        public static Tally Total(Dictionary<string, Tally> perModel)
        {
            var all = new Tally();
            foreach (Tally t in perModel.Values) all.Add(t);
            return all;
        }

        public static bool HasData(DateTime from, DateTime to) { return Between(from, to).Count > 0; }

        /// <summary>
        /// When the current usage week began. In order: seven days before Claude's own weekly reset when it reported one;
        /// the weekday and hour chosen in Options; the moment worked out from the recordings; Sunday midnight.
        /// <paramref name="how"/> says which, in words fit to show.
        /// </summary>
        public static DateTime WeekStart(Limits limits, out string how)
        {
            DateTime now = DateTime.Now;
            how = "from Claude's own reset time";
            if (!limits.SevenDayResets.HasValue && Config.Int("weekStartsDay") < 0)
            {
                DateTime? inferred = Limits.InferredWeekStart();
                how = "worked out from when the percentage last fell; set the exact day and hour in Settings";
                if (inferred.HasValue) return inferred.Value;
            }
            if (Config.Int("weekStartsDay") >= 0) how = "as set in Settings";
            else if (!limits.SevenDayResets.HasValue) how = "assumed; set the day and hour in Settings";
            if (limits.SevenDayResets.HasValue && Config.Int("weekStartsDay") < 0)
            {
                DateTime start = limits.SevenDayResets.Value.AddDays(-7);
                while (start.AddDays(7) <= now) start = start.AddDays(7);
                while (start > now) start = start.AddDays(-7);
                return start;
            }
            int day = (int)Math.Max(0, Config.Int("weekStartsDay"));
            DateTime at = now.Date.AddHours(Config.Int("weekStartsHour"));
            while ((int)at.DayOfWeek != day || at > now) at = at.AddDays(-1);
            return at;
        }

        /// <summary>
        /// This week's weighted tokens so far, and the average of earlier weeks up to the same point. An earlier week
        /// counts only when the history reaches back past its start, so a half-recorded week cannot drag the average down.
        /// </summary>
        public static void WeekComparison(DateTime weekStart, out double thisWeek, out double usual, out int weeks)
        {
            TimeSpan into = DateTime.Now - weekStart;
            thisWeek = Total(Between(weekStart, DateTime.Now)).Weighted;
            var earlier = new List<double>();
            for (int back = 1; back <= 8; back++)
            {
                DateTime start = weekStart.AddDays(-7 * back);
                if (HasData(start.AddDays(-60), start)) earlier.Add(Total(Between(start, start + into)).Weighted);
            }
            weeks = earlier.Count;
            usual = weeks == 0 ? 0 : earlier.Average();
        }
    }
}
