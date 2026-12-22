using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;

namespace ClaudeMonitor
{
    /// <summary>The program checking itself (--selfcheck) and drawing its own pictures (--snapshot).</summary>
    static class Checks
    {
        static readonly List<string> Lines = new List<string>();
        static int failures;

        static void Check(string name, bool ok, string detail = "")
        {
            if (!ok) failures++;
            Lines.Add((ok ? "ok    " : "FAIL  ") + name + (detail == "" ? "" : "  (" + detail + ")"));
        }

        /// <summary>Runs every check, writes the result to data\selfcheck.txt and to standard output, and returns the number of failures.</summary>
        public static int Run()
        {
            Guard("JSON", CheckJson);
            Guard("catalog", CheckCatalog);
            Guard("efficiency", CheckEfficiency);
            Guard("transcripts", CheckTranscripts);
            Guard("exit causes", CheckCauses);
            Guard("connection", CheckConnection);
            Guard("remote chats", CheckRemoteChats);
            Guard("status line", CheckStatusLine);
            Guard("dates and times", CheckClock);
            Guard("week start", CheckWeekStart);
            Guard("vector marks", CheckMarks);
            Guard("updates", CheckUpdates);
            Guard("free reset", CheckReset);
            Guard("cached limits", CheckCache);
            Guard("usage command", CheckUsageCommand);
            Guard("change history", CheckHistory);
            Guard("score of each entry", CheckEffects);
            Guard("options page", CheckOptions);
            Guard("labels keep apart", CheckOverlaps);
            Lines.Add(failures == 0 ? "All checks passed." : failures + " check(s) failed.");
            string report = string.Join(Environment.NewLine, Lines) + Environment.NewLine;
            File.WriteAllText(Paths.In("selfcheck.txt"), report);
            byte[] bytes = Encoding.UTF8.GetBytes(report);
            try { using (Stream o = Console.OpenStandardOutput()) o.Write(bytes, 0, bytes.Length); } catch (IOException) { }
            return failures;
        }

        static void CheckUsageCommand()
        {
            var now = new DateTime(2026, 12, 10, 16, 0, 0);
            // The answer as Claude Code 2.1 gives it, with a free reset line added.
            const string answer = "You are currently using your subscription to power your Claude Code usage\n\n" +
                                  "Current session: 85% used \u00b7 resets Dec 10, 5:30pm (America/Chicago)\n" +
                                  "Current week (all models): 92% used \u00b7 resets Dec 11, 7:59pm (America/Chicago)\n" +
                                  "Current week (Fable): 81% used \u00b7 resets Dec 11, 7:59pm (America/Chicago)\n\n" +
                                  "Limit resets\nFable reset \u00b7 Expires Mar 9\n\n" +
                                  "What's contributing to your limits usage?\nApproximate, based on local sessions on this machine.\n\n" +
                                  "Last 24h \u00b7 3179 requests \u00b7 2 sessions\n  100% of your usage came from subagent-heavy sessions\n  93% of your usage was at >150k context\n";
            LiveUsage.Reading r = LiveUsage.Parse(answer, now, "fable");
            Check("/usage: session, week and the called-out model are read", r.Five == 85 && r.Week == 92 && r.Focus == 81, r.Five + " " + r.Week + " " + r.Focus);
            Check("/usage: reset times are read", r.FiveResets == new DateTime(2026, 12, 10, 17, 30, 0) && r.WeekResets == new DateTime(2026, 12, 11, 19, 59, 0), r.FiveResets + " | " + r.WeekResets);
            Check("/usage: a free reset is read with its expiry", r.ResetKind == "Fable" && r.ResetExpires == new DateTime(2027, 3, 9));
            Check("/usage: one line per block is read too", LiveUsage.Parse("Current session: 12% used \u00b7 resets in 2h 5m", now, "fable").FiveResets == now.AddHours(2).AddMinutes(5));
            Check("/usage: a signed-out answer is recognised", LiveUsage.SignedOut("Failed to authenticate: OAuth session expired and could not be refreshed") && !LiveUsage.SignedOut(answer));
            Check("/usage: an answer without figures gives none", !LiveUsage.Parse("Total cost: $0.00", now, "fable").Any);
        }

        static void CheckCache()
        {
            string at = ((long)(DateTime.UtcNow.AddMinutes(-2) - new DateTime(1970, 1, 1)).TotalMilliseconds).ToString();
            string text = "{\"oauthAccount\": {\"accountUuid\": \"a-1\"}, \"cachedUsageUtilization\": {\"accountUuid\": \"a-1\", \"fetchedAtMs\": " + at + ", \"utilization\": {" +
                          "\"five_hour\": {\"utilization\": 85, \"resets_at\": \"2030-01-01T05:00:00Z\"}, \"seven_day\": {\"utilization\": 92, \"resets_at\": \"2030-01-03T05:00:00Z\"}, \"seven_day_fable\": {\"utilization\": 81}}}}";
            Config.Set("focusModel", "fable");
            var l = new Limits();
            Limits.FromCache(l, Json.ParseObject(text));
            Check("Claude Code's cached limits are read: session, week, one model and the reset", l.FiveHour == 85 && l.SevenDay == 92 && l.Focus == 81 && l.SevenDayResets == new DateTime(2030, 1, 3, 5, 0, 0, DateTimeKind.Utc).ToLocalTime());
            var other = new Limits();
            Limits.FromCache(other, Json.ParseObject(text.Replace("\"accountUuid\": \"a-1\", \"fetchedAtMs\"", "\"accountUuid\": \"b-2\", \"fetchedAtMs\"")));
            Check("a cache left by another account is not used", !other.SevenDay.HasValue);
            var newer = new Limits { Seen = DateTime.Now, SevenDay = 50 };
            Limits.FromCache(newer, Json.ParseObject(text));
            Check("a cache older than what is known changes nothing", newer.SevenDay == 50);
        }

        static void CheckReset()
        {
            var december = new DateTime(2026, 12, 10);
            Check("an expiry without a year is the next such day", FreeReset.Day("Mar 9", december) == new DateTime(2027, 3, 9) && FreeReset.Day("Dec 24", december) == new DateTime(2026, 12, 24));
            Check("an expiry with a year is taken as written", FreeReset.Day("Mar 9, 2028", december) == new DateTime(2028, 3, 9));
            Check("words that are no date give no expiry", FreeReset.Day("soon", december) == null && FreeReset.Day("", december) == null);
            FreeReset.Save("Fable", DateTime.Today.AddDays(3));
            FreeReset kept = FreeReset.Read();
            Check("a reset is kept with its kind and days left", kept != null && kept.Kind == "Fable" && kept.DaysLeft == 3);
            FreeReset.Save("Fable", DateTime.Today.AddDays(-1));
            Check("a reset past its day is gone", FreeReset.Read() == null);
            FreeReset.Save("", DateTime.Today);
            Check("a reset that was used is gone", FreeReset.Read() == null);
            Check("a day on its own still names the zone", Regex.IsMatch(Clock.Date(new DateTime(2027, 3, 9)), @"^03/09/2027 \(C[SD]T\)$"), Clock.Date(new DateTime(2027, 3, 9)));
        }

        static void CheckUpdates()
        {
            const string asset = "{\"name\": \"ClaudeMonitorSetup.exe\", \"url\": \"https://api.github.com/repos/o/r/releases/assets/7\", \"size\": 4096, \"digest\": \"sha256:AB12\"}";
            Release r = Updates.Read("{\"tag_name\": \"v1.2\", \"body\": \"Notes.\\n\\nBuild 10.\", \"assets\": [{\"name\": \"notes.txt\", \"url\": \"x\"}, " + asset + "]}");
            Check("a release is read: version, installer, size and hash", r.Number == new Version(1, 2, 10) && r.Asset.EndsWith("/assets/7") && r.Size == 4096 && r.Sha256 == "ab12");
            Check("the same version with a higher build is newer", r.Number > new Version(1, 2, 9) && Updates.Name(r.Number) == "1.2, build 10");
            Check("this copy's own version is a number", Updates.Current >= new Version(1, 0, 1), Updates.Name(Updates.Current));
            foreach (string bad in new[] { "{\"tag_name\": \"v1.2\", \"assets\": []}", "{\"tag_name\": \"latest\", \"assets\": [" + asset + "]}",
                                           "{\"tag_name\": \"v1.2\", \"assets\": [" + asset.Replace("https://api.github.com/", "https://elsewhere.example/") + "]}" })
            {
                bool refused = false;
                try { Updates.Read(bad); } catch (FormatException) { refused = true; }
                Check("a release without a version, without an installer, or served from another site is refused", refused, bad.Split(',')[0]);
            }
        }

        static void Guard(string name, Action check)
        {
            try { check(); }
            catch (Exception e) { Check(name + " threw " + e.GetType().Name, false, e.Message); }
        }

        static void CheckJson()
        {
            const string text = "{\"a\": 1, \"b\": {\"c\": [true, null, \"x\\n\\u00e9\"], \"d\": -2.5}, \"e\": \"\"}";
            var o = (JObject)Json.Parse(text);
            Check("JSON reads numbers, nesting and escapes", (long)o["a"] == 1 && o.Path("b.d") is double && (string)((List<object>)o.Path("b.c"))[2] == "x\né");
            Check("JSON written and read again is the same", Json.Write(Json.Parse(Json.Write(o))) == Json.Write(o));
            Check("JSON keeps key order", string.Join(",", o.Keys) == "a,b,e");
            string error;
            Check("JSON rejects a missing comma with a position", Json.TryParse("{\"a\": 1 \"b\": 2}", out error) == null && error.StartsWith("Line 1"));
            o.SetPath("env.NEW", "1");
            Check("JSON sets a nested path", (string)o.Path("env.NEW") == "1");
            o.RemovePath("env.NEW");
            Check("JSON takes out a path and the object it left empty", o.Path("env") == null && !o.Has("env"));
        }

        /// <summary>Works every control on the Options page as a person would, and checks that each choice is saved and taken back.</summary>
        static void CheckOptions()
        {
            using (var main = new MainForm())
            {
                List<Control> all = Descendants(main).ToList();
                var flip = typeof(Toggle).GetMethod("Flip", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                var leave = typeof(Control).GetMethod("OnLeave", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                foreach (string key in new[] { "reopenClaude", "restoreRemote", "openClaudeAtStart", "notify", "limitWarn", "trayUsage" })
                {
                    var t = all.OfType<Toggle>().FirstOrDefault(c => c.Name == key);
                    bool was = Config.Flag(key);
                    if (t != null) flip.Invoke(t, null);
                    bool changed = Config.Flag(key) == !was;
                    if (t != null) flip.Invoke(t, null);
                    Check("options: the " + key + " switch is saved and taken back", t != null && changed && Config.Flag(key) == was);
                }
                foreach (var n in new[] { new object[] { "checkSeconds", 45L }, new object[] { "usageMinutes", 5L }, new object[] { "limitWarnAt", 75L }, new object[] { "logKeepDays", 60L }, new object[] { "weekStartsHour", 6L } })
                {
                    string key = (string)n[0];
                    var box = all.OfType<TextBox>().FirstOrDefault(c => c.Name == key);
                    long was = Config.Int(key);
                    bool saved = false, refused = false;
                    if (box != null)
                    {
                        box.Text = n[1].ToString(); leave.Invoke(box, new object[] { EventArgs.Empty });
                        saved = Config.Int(key) == (long)n[1];
                        box.Text = "not a number"; leave.Invoke(box, new object[] { EventArgs.Empty });
                        refused = Config.Int(key) == (long)n[1] && box.Text == n[1].ToString();
                        box.Text = was.ToString(); leave.Invoke(box, new object[] { EventArgs.Empty });
                    }
                    Check("options: " + key + " takes a number, refuses text, and goes back", saved && refused && Config.Int(key) == was);
                }
                foreach (string key in new[] { "trayOpens", "updates", "dateFormat", "clock" })
                {
                    var box = all.OfType<ComboBox>().FirstOrDefault(c => c.Name == key);
                    string was = Config.Text(key);
                    int back = box == null ? -1 : box.SelectedIndex;
                    if (box != null) box.SelectedIndex = (back + 1) % box.Items.Count;
                    bool changed = Config.Text(key) != was;
                    if (box != null) box.SelectedIndex = back;
                    Check("options: the " + key + " choice is saved and taken back", box != null && changed && Config.Text(key) == was);
                }
            }
        }

        /// <summary>
        /// A label paints its background over any label it overlaps, which cuts the other's text, so no two labels on
        /// one panel may share any pixel. Labels a page shows one at a time in the same place carry the same Tag.
        /// </summary>
        static void CheckOverlaps()
        {
            using (var main = new MainForm())
            {
                var found = new List<string>();
                foreach (Control parent in new[] { (Control)main }.Concat(Descendants(main)))
                {
                    var labels = parent.Controls.OfType<Label>().ToList();
                    for (int i = 0; i < labels.Count; i++)
                        for (int j = i + 1; j < labels.Count; j++)
                            if (labels[i].Bounds.IntersectsWith(labels[j].Bounds) && (labels[i].Tag == null || !Equals(labels[i].Tag, labels[j].Tag)))
                                found.Add((parent is Page ? ((Page)parent).Title : parent.GetType().Name) + ": \"" + Short(labels[i]) + "\" and \"" + Short(labels[j]) + "\"");
                }
                Check("no two labels on a panel overlap", found.Count == 0, string.Join("; ", found.Take(6)));
            }
        }

        static string Short(Label l) { string t = l.Text.Replace("\n", " "); return t.Length == 0 ? "(empty at " + l.Left + "," + l.Top + ")" : t.Length > 24 ? t.Substring(0, 24) + "..." : t; }

        static IEnumerable<Control> Descendants(Control c)
        {
            foreach (Control child in c.Controls)
            {
                yield return child;
                foreach (Control inner in Descendants(child)) yield return inner;
            }
        }

        static void CheckEffects()
        {
            Entry rule = Catalog.Entries.First(e => e.IsRule && e.Score != null);
            var none = new Efficiency.Sources { Settings = new JObject(), Rules = "# Rules\n" };
            var with = new Efficiency.Sources { Settings = new JObject(), Rules = "# Rules\n" + rule.Value + "\n" };
            List<Entry> offered = Catalog.Entries.Where(e => e.Score != null).ToList();
            var watch = System.Diagnostics.Stopwatch.StartNew();
            int adding = SettingsPage.Effects(none, offered, Efficiency.Evaluate(none).Score)[rule];
            int removing = SettingsPage.Effects(with, offered, Efficiency.Evaluate(with).Score)[rule];
            Check("a missing rule's dot would raise the score", adding > 0, adding.ToString());
            Check("taking the same rule out lowers it by the same", removing == -adding, removing + " vs " + adding);
            Check("every entry's effect is worked out quickly", watch.ElapsedMilliseconds < 1500, watch.ElapsedMilliseconds + " ms");
        }

        static void CheckHistory()
        {
            Check("history names an added, a changed and a removed setting",
                Changes.Describe("{\"a\": 1, \"b\": {\"c\": \"x\"}}", "{\"b\": {\"c\": \"y\"}, \"d\": true}") == "Changed b.c from \"x\" to \"y\"; Added d = true; Took out a");
            Check("history names added and removed lines", Changes.Describe("# Rules\n- one\n", "# Rules\n- two\n") == "Added \"- two\"; Took out \"- one\"");
            string file = Paths.In("history-check", "CLAUDE.md");
            File.WriteAllText(file, "- first\n");
            int before = Changes.All().Count;
            string id = ClaudeFiles.Save(file, "- first\n- second\n");
            Check("a save is kept in the history", id != null && Changes.All().Count == before + 1);
            Check("saving the same text again is not listed", ClaudeFiles.Save(file, "- first\n- second\n") == null);
            Change saved = Changes.All().Last();
            Check("a change can be undone while the file is as it left it", Changes.StillAsLeft(saved));
            Changes.Undo(saved);
            Check("undoing puts the old text back and is listed too", File.ReadAllText(file) == "- first\n" && Changes.All().Count == before + 2);
            Directory.Delete(Path.GetDirectoryName(file), true);
        }

        static void CheckCatalog()
        {
            var ids = new HashSet<string>();
            var categories = new HashSet<string>(Catalog.Categories.Select(c => c.Id));
            foreach (Entry e in Catalog.Entries)
            {
                string where = e.Id;
                if (!ids.Add(e.Id)) Check("catalog entry is listed once", false, where);
                if (!categories.Contains(e.Cat)) Check("catalog entry has a known group", false, where);
                if (e.Name == "" || e.Text.Length < 20) Check("catalog entry is explained", false, where);
                if (e.IsRule != e.Cat.StartsWith("rules-")) Check("catalog rules sit in rule groups", false, where);
                if (e.IsRule && !Regex.IsMatch(e.Value, e.Detect, RegexOptions.IgnoreCase)) Check("a rule is recognised once added", false, where);
                if (!e.IsRule && e.Type == "json") try { Json.Parse(e.Value); } catch (FormatException) { Check("catalog example is valid JSON", false, where); }
                if (!e.IsRule && e.Type == "choice" && !e.Choices.Contains(e.Value)) Check("catalog suggestion is one of the choices", false, where);
            }
            Check("catalog: " + Catalog.Entries.Count + " entries in " + Catalog.Categories.Count + " groups are well formed", true);
            Check("catalog search finds by word", Catalog.Search("remote startup", null).Any(e => e.Key == "remoteControlAtStartup"));
            Check("every group has entries", Catalog.Categories.All(c => Catalog.Entries.Any(e => e.Cat == c.Id)));
        }

        static void CheckEfficiency()
        {
            var bare = new Efficiency.Sources { Settings = new JObject(), Rules = "" };
            Check("defaults with no rules score 50", Efficiency.Evaluate(bare).Score == 50);

            var tuned = new Efficiency.Sources { Settings = new JObject(), Rules = string.Join("\n", Catalog.Entries.Where(e => e.IsRule).Select(e => e.Value)) };
            foreach (Entry e in Catalog.Entries.Where(e => !e.IsRule && e.Score != null && e.Score.Str("kind") == "lower"))
                tuned.Settings.SetPath(e.Key, e.Score.Num("good").ToString("0"));
            EfficiencyResult best = Efficiency.Evaluate(tuned);
            Check("good values and all rules score well above 50", best.Score > 80, "score " + best.Score);
            Check("every rule is counted when present", best.Factors.Where(f => f.Entry != null && f.Entry.IsRule).All(f => f.Points > 0));

            var worse = new Efficiency.Sources { Settings = Json.ParseObject("{\"env\": {\"CLAUDE_CODE_EFFORT_LEVEL\": \"max\", \"BASH_MAX_OUTPUT_LENGTH\": \"150000\"}}"), Rules = "" };
            Check("costly values score below 50", Efficiency.Evaluate(worse).Score < 50);
            var atDefault = new Efficiency.Sources { Settings = Json.ParseObject("{\"env\": {\"BASH_MAX_OUTPUT_LENGTH\": \"30000\", \"API_TIMEOUT_MS\": \"600000\"}}"), Rules = "" };
            Check("values equal to Claude's defaults change nothing", Efficiency.Evaluate(atDefault).Score == 50);
        }

        static void CheckTranscripts()
        {
            // Two lines of one answer (the second repeats the id with the final count), one tool result, one new prompt.
            string lines =
                "{\"type\":\"user\",\"message\":{\"role\":\"user\",\"content\":\"hello\"},\"timestamp\":\"2026-01-05T10:00:00.000Z\"}\n" +
                "{\"message\":{\"model\":\"claude-test-1\",\"id\":\"msg_01A\",\"usage\":{\"input_tokens\":10,\"cache_creation_input_tokens\":100,\"cache_read_input_tokens\":1000,\"output_tokens\":5,\"output_tokens_details\":{\"thinking_tokens\":3}}},\"thinkingDurationMs\":2000,\"type\":\"assistant\",\"timestamp\":\"2026-01-05T10:00:20.000Z\"}\n" +
                "{\"message\":{\"model\":\"claude-test-1\",\"id\":\"msg_01A\",\"usage\":{\"input_tokens\":10,\"cache_creation_input_tokens\":100,\"cache_read_input_tokens\":1000,\"output_tokens\":50,\"output_tokens_details\":{\"thinking_tokens\":3}}},\"type\":\"assistant\",\"timestamp\":\"2026-01-05T10:00:30.000Z\"}\n" +
                "{\"type\":\"user\",\"message\":{\"role\":\"user\",\"content\":[{\"tool_use_id\":\"t1\",\"type\":\"tool_result\",\"content\":\"x\"}]},\"timestamp\":\"2026-01-05T10:02:30.000Z\"}\n" +
                "{\"message\":{\"model\":\"claude-test-1\",\"id\":\"msg_01B\",\"usage\":{\"input_tokens\":1,\"cache_creation_input_tokens\":0,\"cache_read_input_tokens\":2000,\"output_tokens\":7}},\"type\":\"assistant\",\"timestamp\":\"2026-01-05T10:02:40.000Z\"}\n" +
                "{\"type\":\"user\",\"message\":{\"role\":\"user\",\"content\":\"next\"},\"timestamp\":\"2026-01-05T10:30:00.000Z\"}\n";
            Tally t = Usage.ReadSample(lines);
            Check("transcript: repeated lines of one answer are counted once", t.Messages == 2 && t.Output == 57 && t.Input == 11, t.Messages + " answers, " + t.Output + " output");
            Check("transcript: cache tokens are read", t.CacheRead == 3000 && t.CacheWrite == 100 && t.Thinking == 3);
            Check("transcript: a turn runs from the prompt to the last answer", t.Turns == 1 && t.TurnSeconds == 160, t.Turns + " turns, " + t.TurnSeconds + " s");
            Check("transcript: the longest wait is the tool run", t.LongestSilence == 120, t.LongestSilence + " s");
            Check("transcript: thinking time is read", t.ThinkingMs == 2000);

            // A prompt from the person, then one another session sent: the conversation is named by its folder, and the
            // second answer counts as coming from another session.
            string talk =
                "{\"type\":\"user\",\"cwd\":\"C:\\\\Work\\\\Project One\",\"message\":{\"role\":\"user\",\"content\":\"start\"},\"timestamp\":\"2026-01-05T11:00:00.000Z\"}\n" +
                "{\"message\":{\"model\":\"claude-test-1\",\"id\":\"msg_02A\",\"usage\":{\"input_tokens\":10,\"cache_creation_input_tokens\":0,\"cache_read_input_tokens\":1000,\"output_tokens\":5}},\"type\":\"assistant\",\"timestamp\":\"2026-01-05T11:00:10.000Z\"}\n" +
                "{\"type\":\"user\",\"message\":{\"role\":\"user\",\"content\":\"<cross-session-message from=\\\"x\\\">done</cross-session-message>\"},\"timestamp\":\"2026-01-05T11:05:00.000Z\"}\n" +
                "{\"message\":{\"model\":\"claude-test-1\",\"id\":\"msg_02B\",\"usage\":{\"input_tokens\":20,\"cache_creation_input_tokens\":0,\"cache_read_input_tokens\":3000,\"output_tokens\":7}},\"type\":\"assistant\",\"timestamp\":\"2026-01-05T11:05:10.000Z\"}\n";
            Usage.ReadSample(talk);
            Usage.SessionUse c = Usage.SampleConversation;
            Check("sessions: a conversation is named by its folder", c != null && c.Name == "Project One", c == null ? "none" : c.Name);
            Check("sessions: turns another session started are counted apart", c != null && c.All.Turns == 2 && c.FromPeers.Turns == 1 && c.FromPeers.Messages == 1 && c.FromPeers.CacheRead == 3000,
                c == null ? "none" : c.FromPeers.Turns + " of " + c.All.Turns + " turns, " + c.FromPeers.Messages + " answers");
        }

        static void CheckCauses()
        {
            // Decided on made-up evidence, so the result does not depend on what this PC's event logs hold today.
            Func<int?, bool, string, Cause.Found, string> cause = (code, taskManager, session, found) =>
                Cause.Decide(new ExitFacts { Started = DateTime.Now.AddHours(-1), Ended = DateTime.Now, LastSeen = DateTime.Now, ExitCode = code, TaskManagerOpen = taskManager, SessionEnding = session, FreeMemoryMb = 8000 }, found ?? new Cause.Found()).CauseId;
            var updating = new Cause.Found();
            updating.Update.Add("Windows event 400: Deployment Add operation on Package Claude finished successfully.");
            var forced = new Cause.Found { UpdateForcedClose = true };
            var crashed = new Cause.Found();
            crashed.Crash.Add("Windows event 1000 (Application Error): Claude.exe");

            Check("exit code 0 is a normal quit", cause(0, false, null, null) == "quit");
            Check("exit code 1 with Task Manager open is Task Manager", cause(1, true, null, null) == "taskmanager");
            Check("exit code 1 without it is another program", cause(1, false, null, null) == "killed");
            Check("an access violation is a crash", cause(unchecked((int)0xC0000005), false, null, null) == "crash");
            Check("a crash event is a crash whatever the code", cause(1, true, null, crashed) == "crash");
            Check("a session ending wins over everything", cause(1, true, "the PC is shutting down or restarting", crashed) == "session");
            Check("a clean exit while a package is being installed is an update", cause(0, false, null, updating) == "update");
            Check("a kill while an update is merely being fetched is still a kill", cause(1, true, null, updating) == "taskmanager");
            Check("Windows closing the app to update it is an update", cause(1, false, null, forced) == "update");
            Check("no exit code and no trace is unknown", cause(null, false, null, null) == "unknown");
            Check("every cause has a sentence", Cause.Kinds.All(k => k[1].Length > 5));
            Check("reading the real event logs does not throw", Cause.Diagnose(new ExitFacts { Started = DateTime.Now.AddMinutes(-5), Ended = DateTime.Now, LastSeen = DateTime.Now, ExitCode = 0 }).CauseId != null);
            string report = Incidents.Report(new List<Incident> { Cause.Decide(new ExitFacts { Started = DateTime.Now.AddMinutes(-5), Ended = DateTime.Now, LastSeen = DateTime.Now, ExitCode = 0 }, new Cause.Found()) });
            Check("the report has a summary and the closing", report.Contains("## Summary") && report.Contains("Closed normally"));
        }

        static void CheckConnection()
        {
            var o = new Outage();
            var ended = new List<Incident>();
            Action<string> read = line => { if (o.Read(Outage.When(line).Value, line)) ended.Add(Connection.Describe(o)); };
            read("2026-01-05 10:00:00 [info] [remote-devices-stream] the device's stream is not open (net::ERR_CONNECTION_RESET): dialling again in 1 s");
            read("2026-01-05 10:05:00.120 [warn] poll error (network, Error) streak=1 backoff=1000ms: no-folder");
            Check("connection: single failures minutes apart are no outage", !o.Down);
            read("2026-01-05 10:05:10 [warn] [CCD CycleHealth] local_x api_error (success): API Error: Can't reach the API server (ENOTFOUND)");
            read("2026-01-05 10:05:20 [info] [remote-tools-device] socket error: Error: net::ERR_NAME_NOT_RESOLVED");
            Check("connection: three failures in two minutes start one, at the first of them", o.Down && o.Start == new DateTime(2026, 1, 5, 10, 5, 0) && o.LastError == "net::ERR_NAME_NOT_RESOLVED", o.LastError);
            read("2026-01-05 10:07:00 [info] [other] an ordinary line");
            read("2026-01-05 10:08:00.001 [info] poll recovered: no-folder");
            Check("connection: a request that works ends it", !o.Down && ended.Count == 1 && ended[0].RanMinutes == 3 && ended[0].CauseId == Incident.Offline);
            foreach (int s in new[] { 1, 2, 3 }) read("2026-01-05 11:00:0" + s + ".000 [warn] watch: mint failed (network, Error)");
            Check("connection: three quiet minutes end it at the last failure", o.Down && !o.Quiet(new DateTime(2026, 1, 5, 11, 2, 0)) && o.Quiet(new DateTime(2026, 1, 5, 11, 4, 0)) && o.End == new DateTime(2026, 1, 5, 11, 0, 3));
            Check("connection: a line without a time is passed over", Outage.When("    at net::ERR_FAILED") == null);
        }

        static void CheckRemoteChats()
        {
            var now = new DateTime(2026, 1, 5, 10, 0, 0);
            var list = new List<RemoteChat>();
            Func<string, bool> wanted = id => false;
            Func<Dictionary<string, DateTime?>> none = () => new Dictionary<string, DateTime?>();
            RemoteChats.Track(list, new Dictionary<string, DateTime?> { { "a", now }, { "b", now }, { "c", null } }, false, now, wanted);
            Check("remote chats: those with a link are remembered", string.Join(",", list.Select(c => c.Id)) == "a,b" && list.All(c => !c.Waiting));
            RemoteChats.Track(list, none(), false, now.AddMinutes(1), wanted);
            Check("remote chats: a missing process alone asks for nothing", list.Count == 2 && list.All(c => !c.Waiting));
            RemoteChats.Track(list, new Dictionary<string, DateTime?> { { "a", now } }, true, now.AddMinutes(2), wanted);
            Check("remote chats: after a restart only what is still off waits", !list[0].Waiting && list[1].Waiting && list[1].OffSince == now.AddMinutes(2));
            RemoteChats.Track(list, new Dictionary<string, DateTime?> { { "a", null } }, false, now.AddMinutes(20), wanted);
            Check("remote chats: a running chat that lost its link waits, and waiting ones are kept", list.Count == 2 && list.All(c => c.Waiting));
            RemoteChats.Track(list, none(), false, now.AddMinutes(21), id => id == "a");
            Check("remote chats: one switched off by the person is let go", list.Count == 1 && list[0].Id == "b");
            RemoteChats.Track(list, new Dictionary<string, DateTime?> { { "b", now } }, false, now.AddMinutes(22), wanted);
            RemoteChats.Track(list, none(), false, now.AddMinutes(30), wanted);
            Check("remote chats: one Claude put to rest is let go", list.Count == 0);
            Check("remote chats: Claude's limit is one per 3 GB, at least six", RemoteChats.Limit(68000000000) == 21 && RemoteChats.Limit(8L << 30) == 6);
            var queue = new List<RemoteChat> { new RemoteChat { Id = "old", Used = now, OffSince = now, Waiting = true }, new RemoteChat { Id = "new", Used = now.AddHours(1), OffSince = now, Waiting = true } };
            var loaded = new Dictionary<string, DateTime?> { { "x", now } };
            Func<int, double, string> next = (limit, minutes) => { RemoteChat c = RemoteChats.Next(queue, loaded, limit, now.AddMinutes(minutes)); return c == null ? "" : c.Id; };
            Check("remote chats: the last used comes first, once Claude had its two minutes", next(2, 1) == "" && next(2, 2) == "new");
            Check("remote chats: nothing is opened while Claude is full", next(1, 60) == "");
            loaded["old"] = null;
            Check("remote chats: one that is loaded needs no room", next(1, 60) == "old");
            queue[1].OffSince = now.AddMinutes(30);
            Check("remote chats: one that failed lets the others go first", next(9, 10) == "old");
            Check("remote chats: archived, deleted and switched-off chats stay off", RemoteChats.Unwanted((JObject)null) && RemoteChats.Unwanted(Json.ParseObject("{\"isArchived\": true}")) &&
                RemoteChats.Unwanted(Json.ParseObject("{\"remoteControlUserEnabled\": false}")) && !RemoteChats.Unwanted(Json.ParseObject("{\"isArchived\": false}")));
            Check("remote chats: only a chat id goes into a link", RemoteChats.IsId("local_00000000-0000-4000-8000-000000000000") && !RemoteChats.IsId("local_x\" & calc"));
        }

        static void CheckStatusLine()
        {
            string line = Limits.FromStatusLine("{\"model\":{\"display_name\":\"Test\"},\"context_window\":{\"used_percentage\":37.2},\"rate_limits\":{\"five_hour\":{\"used_percentage\":23.4,\"resets_at\":1900000000},\"seven_day\":{\"used_percentage\":41,\"resets_at\":1900400000}}}");
            Limits l = Limits.Read();
            Check("status line: limits are stored", l.FiveHour == 23.4 && l.SevenDay == 41 && l.SevenDayResets.HasValue, line);
            Check("status line: one short line is returned", line == "5h 23%  |  week 41%  |  context 37%", line);
            Check("status line: input without limits writes nothing and still answers", Limits.FromStatusLine("{\"context_window\":{\"used_percentage\":5}}") == "context 5%");
        }

        static void CheckWeekStart()
        {
            // 80% eight days ago, 14% six days ago (the reset is between them), then a steady climb until an hour ago.
            DateTime now = new DateTime(2026, 6, 20, 12, 0, 0);
            DateTime? start = Limits.InferWeekStartFrom(now, 200, 80, 150, 14, 100, 40, 6, 72, 1, 83);
            // The climb from 150 to 1 hours ago, a week earlier, rules out everything up to 169 hours ago; the window is 169 to 150.
            Check("the week start lies after the last high recording and before the first low one", start.HasValue && start.Value > now.AddHours(-200) && start.Value < now.AddHours(-150), start.ToString());
            Check("a stretch that only rose cannot hold the reset", start.HasValue && start.Value >= now.AddHours(-169.1), start.ToString());
            Check("no fall on record gives no week start", Limits.InferWeekStartFrom(now, 50, 10, 20, 30, 1, 40) == null);
        }

        static void CheckMarks()
        {
            // An arc from (10,0) to (0,10) on a circle of radius 10 stays within that quarter and ends where it should.
            using (var arc = Svg.Parse("M10 0A10 10 0 0 1 0 10"))
            {
                RectangleF b = arc.GetBounds();
                PointF last = arc.PathPoints[arc.PointCount - 1];
                Check("SVG arcs are traced", Math.Abs(b.Width - 10) < 0.05 && Math.Abs(b.Height - 10) < 0.05 && Math.Abs(last.X) < 0.01 && Math.Abs(last.Y - 10) < 0.01, b.ToString());
            }
            using (var rel = Svg.Parse("M1 1h4v2l-4 0z")) Check("SVG relative lines and close", rel.GetBounds() == new RectangleF(1, 1, 4, 2), rel.GetBounds().ToString());
            foreach (string[] pay in Brand.Donate)
                using (var bmp = new Bitmap(64, 64))
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    Logo.DrawPay(g, pay[0], new RectangleF(4, 4, 56, 56));
                    Check("the " + pay[0] + " mark draws", bmp.GetPixel(32, 30).A > 0 || bmp.GetPixel(24, 24).A > 0);
                }
        }

        static void CheckClock()
        {
            var moment = new DateTime(2026, 7, 4, 15, 41, 36);
            Config.Set("dateFormat", "MM/dd/yyyy"); Config.Set("clock", "12"); Config.Set("timeZone", "Central Standard Time");
            string stamp = Clock.Stamp(moment);
            Check("a stamp is date, then time and zone in brackets", Regex.IsMatch(stamp, @"^\d\d/\d\d/2026 \(\d\d:\d\d:\d\d (AM|PM) C[SD]T\)$"), stamp);
            Check("Central time in July is CDT, in January CST", Clock.Stamp(TimeZoneInfo.ConvertTime(new DateTime(2026, 7, 4, 12, 0, 0, DateTimeKind.Utc), TimeZoneInfo.Local)).EndsWith("07:00:00 AM CDT)") &&
                                                              Clock.Stamp(TimeZoneInfo.ConvertTime(new DateTime(2026, 1, 4, 12, 0, 0, DateTimeKind.Utc), TimeZoneInfo.Local)).EndsWith("06:00:00 AM CST)"));
            Config.Set("clock", "24"); Config.Set("dateFormat", "yyyy-MM-dd"); Config.Set("timeZone", "UTC");
            string utc = Clock.Stamp(TimeZoneInfo.ConvertTime(new DateTime(2026, 7, 4, 15, 41, 36, DateTimeKind.Utc), TimeZoneInfo.Local));
            Check("24-hour, year first and UTC when chosen", utc == "2026-07-04 (15:41:36 UTC)", utc);
            Check("the short stamp also names the zone", Clock.Short(moment).EndsWith(" UTC)"), Clock.Short(moment));
            Config.Set("clock", "system"); Config.Set("dateFormat", "system"); Config.Set("timeZone", "system");
            Check("with nothing chosen the stamp still names a zone", Regex.IsMatch(Clock.Stamp(moment), @"\(.+ [A-Z+\-0-9:]{2,}\)$"), Clock.Stamp(moment));
        }

        // ---- pictures ----

        /// <summary>
        /// Draws every window at twice normal size into a folder. Run with --data and CLAUDE_CONFIG_DIR pointing at sample
        /// files so that nothing of the person building it appears in a picture.
        /// </summary>
        public static int Snapshots(string folder)
        {
            Directory.CreateDirectory(folder);
            ClaudeFiles.DesktopFolderForPictures = Path.Combine(Paths.Data, "desktop");
            ClaudeApps.ForPictures = new ClaudeApps { Desktop = true, DesktopRunning = true, DesktopLimits = true, Code = true, CodeInstalled = true, CodeOutcome = LiveUsage.Outcome.Read };
            foreach (bool dark in new[] { false, true })
            {
                Theme.Use(dark);
                string suffix = dark ? "-dark" : "";
                Watcher.State = new ClaudeState { Running = true, Processes = 8, MemoryMb = 1240, Since = DateTime.Now.AddHours(-5.4), Checked = DateTime.Now, Note = "Claude is running." };
                Usage.LoadForPictures();
                using (var main = new MainForm())
                {
                    main.StartPosition = FormStartPosition.Manual;
                    main.Location = Ui.Away;
                    main.ShowInTaskbar = false;
                    main.Show();
                    Shot<OverviewPage>(main, folder, "overview" + suffix);
                    Shot<UsagePage>(main, folder, "usage" + suffix);
                    Shot<SessionsPage>(main, folder, "sessions" + suffix);
                    Shot<EfficiencyPage>(main, folder, "efficiency" + suffix);
                    Shot<ClosingsPage>(main, folder, "closings" + suffix);
                    Shot<OptionsPage>(main, folder, "settings" + suffix);
                    Shot<SettingsPage>(main, folder, "scripts" + suffix);
                    if (!dark)
                    {
                        Updates.Available = new Release { Number = new Version(Updates.Current.Major, Updates.Current.Minor, Updates.Current.Build + 1) };
                        Shot<OptionsPage>(main, folder, "settings-update");
                        Updates.Available = null;
                        ClaudeApps both = ClaudeApps.ForPictures;
                        ClaudeApps.ForPictures = new ClaudeApps { Code = true, CodeInstalled = true, CodeOutcome = LiveUsage.Outcome.NotSignedIn };
                        Shot<UsagePage>(main, folder, "usage-not-signed-in");
                        Config.Set("reopenClaude", false);
                        ClaudeApps.ForPictures = new ClaudeApps { Desktop = true, DesktopLimits = true };
                        Shot<UsagePage>(main, folder, "usage-not-running");
                        Config.Set("reopenClaude", true);
                        ClaudeApps.ForPictures = new ClaudeApps { Desktop = true, DesktopRunning = true, DesktopLimits = true };
                        Shot<UsagePage>(main, folder, "usage-desktop-only");
                        ClaudeApps.ForPictures = both;
                        main.Choose(Catalog.Entries.First(e => e.Key == "env.CLAUDE_CODE_FILE_READ_MAX_OUTPUT_TOKENS"));
                        Settle();
                        Ui.Shot(main, Path.Combine(folder, "scripts-entry.png"));
                    }
                }
                if (dark) continue;
                // The window switched to dark while open, as the switch at the bottom left does: repainted where it stands.
                using (var main = new MainForm())
                {
                    main.StartPosition = FormStartPosition.Manual;
                    main.Location = Ui.Away;
                    main.ShowInTaskbar = false;
                    main.Show();
                    main.Show<EfficiencyPage>();
                    Theme.Use(true, new Form[] { main });
                    Settle();
                    Ui.Shot(main, Path.Combine(folder, "switched-dark.png"));
                    Theme.Use(false);
                }
                string rules = Path.Combine(Paths.ClaudeDir, "CLAUDE.md"), settings = Path.Combine(Paths.ClaudeDir, "settings.json");
                Changes.Score(Changes.Record(settings, "{}", "{\"env\": {\"ENABLE_TOOL_SEARCH\": \"false\"}}", null), 71, 68);
                Changes.Score(Changes.Record(rules, "# Rules\n", "# Rules\n- Read less: search first, then open only the lines needed.\n", null), 68, 72);
                // Each small window is drawn in light, then switched to dark while it is open, as happens when the look changes under it.
                foreach (var small in new KeyValuePair<string, Form>[] { new KeyValuePair<string, Form>("support", new DonateForm()), new KeyValuePair<string, Form>("history", new HistoryForm(path => false)) })
                    using (small.Value)
                    {
                        Shot(small.Value, folder, small.Key);
                        Theme.Use(true, new[] { small.Value });
                        Settle();
                        Ui.Shot(small.Value, Path.Combine(folder, small.Key + "-dark.png"));
                        Theme.Use(false);
                    }
                using (Form ask = Ask.Sample("Use your Fable reset now?", "This opens Claude's usage page in your browser. Under Limit resets, press Reset for free. That clears your Fable limit at once and the reset is then spent: it cannot be taken back.", "Open the page"))
                    Shot(ask, folder, "confirm");
                using (var tray = new Program.Tray(false, true))
                using (var host = new Form { FormBorderStyle = FormBorderStyle.None, BackColor = Theme.Back, StartPosition = FormStartPosition.Manual, Location = Ui.Away })
                {
                    // A menu cannot be captured while it is a popup, so its items are laid out on a plain window for the picture.
                    ContextMenuStrip menu = tray.Menu;
                    var strip = new ToolStrip { Dock = DockStyle.None, LayoutStyle = ToolStripLayoutStyle.VerticalStackWithOverflow, GripStyle = ToolStripGripStyle.Hidden, Renderer = menu.Renderer, BackColor = Theme.Field, ForeColor = Theme.Text, Font = menu.Font, AutoSize = true, Padding = new Padding(Theme.S(4)) };
                    while (menu.Items.Count > 0) { ToolStripItem item = menu.Items[0]; menu.Items.RemoveAt(0); strip.Items.Add(item); }
                    int widest = strip.Items.Cast<ToolStripItem>().Max(i => i.GetPreferredSize(Size.Empty).Width) + Theme.S(40);
                    foreach (ToolStripItem item in strip.Items)
                    {
                        item.AutoSize = false; item.Width = widest; item.TextAlign = ContentAlignment.MiddleLeft;
                        item.Height = item is ToolStripSeparator ? Theme.S(8) : Theme.S(30);
                        item.Padding = new Padding(Theme.S(14), 0, 0, 0);
                    }
                    host.Controls.Add(strip);
                    host.ClientSize = strip.PreferredSize;
                    Shot(host, folder, "tray-menu");
                }
                using (var logo = Logo.Bitmap(512)) logo.Save(Path.Combine(folder, "logo.png"), ImageFormat.Png);
            }
            return 0;
        }

        static void Shot<T>(MainForm main, string folder, string name) where T : Page
        {
            main.Show<T>();
            Settle();
            Ui.Shot(main, Path.Combine(folder, name + ".png"));
        }

        static void Shot(Form form, string folder, string name)
        {
            form.StartPosition = FormStartPosition.Manual;
            form.Location = Ui.Away;
            form.ShowInTaskbar = false;
            form.Show();
            Settle();
            Ui.Shot(form, Path.Combine(folder, name + ".png"));
        }

        /// <summary>Lets the page's worker threads finish and the window paint.</summary>
        static void Settle()
        {
            for (int i = 0; i < 40; i++) { Application.DoEvents(); Thread.Sleep(25); }
        }
    }
}
