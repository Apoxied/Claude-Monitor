using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace ClaudeMonitor
{
    /// <summary>How numbers and times are written for people.</summary>
    static class Fmt
    {
        public static string Tokens(double n)
        {
            if (n >= 1e9) return (n / 1e9).ToString("0.0") + "B";
            if (n >= 1e6) return (n / 1e6).ToString("0.0") + "M";
            if (n >= 1e3) return (n / 1e3).ToString("0") + "k";
            return n.ToString("0");
        }

        public static string Span(double seconds)
        {
            if (seconds < 90) return (int)seconds + " s";
            if (seconds < 5400) return (int)(seconds / 60) + " min";
            if (seconds < 172800) return (int)(seconds / 3600) + " h " + (int)(seconds % 3600 / 60) + " min";
            return (seconds / 86400).ToString("0.#") + " days";
        }

        public static string Until(DateTime when) { return when > DateTime.Now ? "resets in " + Span((when - DateTime.Now).TotalSeconds) : "reset is due"; }
        public static string Model(string id) { return id.StartsWith("claude-") ? id.Substring(7) : id; }
    }

    /// <summary>Writes one key into the user's settings.json, keeping a backup. Used by the one-click switches.</summary>
    static class QuickSetting
    {
        public static bool Write(IWin32Window owner, string key, object value)
        {
            string error, text = Paths.ReadOrEmpty(ClaudeFiles.UserSettings);
            var root = text.Trim() == "" ? new JObject() : Json.TryParse(text, out error) as JObject;
            if (root == null) { Ask.Tell(owner, "Not changed", "Your settings.json is not valid JSON at the moment. Open it on the Scripts page, fix it, and try again."); return false; }
            root.SetPath(key, value);
            try { ClaudeFiles.Save(ClaudeFiles.UserSettings, Json.Write(root) + "\n"); }
            catch (IOException e) { Ask.Tell(owner, "Not changed", e.Message); return false; }
            return true;
        }
    }

    sealed class OverviewPage : Page
    {
        sealed class Data { public EfficiencyResult Efficiency; public Limits Limits; public Incident Last; public bool Remote, Connected; public ClaudeApps Apps; public Tally Week; public int Models; }

        readonly Label status, detail, note, score, limits, remote, lastTitle, lastWhy, week;
        readonly Meter meter;
        readonly Toggle reopen;
        readonly Btn pause;
        readonly OnOffSwitch remoteSwitch;

        public OverviewPage(MainForm main) : base(main, "Overview", "Whether Claude is running, and the things worth a glance.")
        {
            Panel a = Ui.Card(this, Left0, Top0, Wide, 128);
            status = Ui.Label(a, "", 20, 14, 480, 32, Theme.Head(21f));
            detail = Ui.Label(a, "", 20, 48, 560, 20, null, Theme.Muted);
            note = Ui.Label(a, "", 20, 68, 560, 20, null, Theme.Muted);
            reopen = Ui.Check(a, "Reopen Claude when it closes", 20, 94, 300, Config.Flag("reopenClaude"), delegate { Config.Set("reopenClaude", reopen.On); Watcher.CheckNow(); });
            Ui.Button(a, "Check now", Wide - 20 - 130, 18, 130, 34, delegate { Watcher.CheckNow(); });
            pause = Ui.Button(a, "", Wide - 20 - 130, 60, 130, 34, delegate
            {
                Config.Set("pausedUntil", Config.Paused ? "" : DateTime.Now.AddHours(1).ToString("s"));
                Watcher.CheckNow(); Reload();
            });

            int third = (Wide - 28) / 3;
            Panel b = Ui.Card(this, Left0, 234, third, 150);
            Ui.Label(b, "Efficiency", 18, 12, 200, 22, Theme.Body(13f, FontStyle.Bold));
            score = Ui.Label(b, "", 18, 34, 200, 44, Theme.Head(32f));
            meter = new Meter { Bounds = new Rectangle(Theme.S(18), Theme.S(84), Theme.S(third - 36), Theme.S(14)) };
            b.Controls.Add(meter);
            Ui.Button(b, "Details", 18, 106, 100, 30, delegate { Main.Show<EfficiencyPage>(); });

            Panel c = Ui.Card(this, Left0 + third + 14, 234, third, 150);
            Ui.Label(c, "Plan limits", 18, 12, 200, 22, Theme.Body(13f, FontStyle.Bold));
            limits = Ui.Label(c, "", 18, 38, third - 36, 62, null, Theme.Text);
            Ui.Button(c, "Usage", 18, 106, 100, 30, delegate { Main.Show<UsagePage>(); });

            Panel d = Ui.Card(this, Left0 + (third + 14) * 2, 234, third, 150);
            Ui.Label(d, "Remote Control", 18, 12, 200, 22, Theme.Body(13f, FontStyle.Bold));
            remote = Ui.Label(d, "", 18, 38, third - 36, 62);
            // Writes remoteControlAtStartup to settings.json; the old file is backed up and the change is listed in History.
            remoteSwitch = new OnOffSwitch { Location = new Point(Theme.S(18), Theme.S(106)) };
            remoteSwitch.Picked += on => { remoteSwitch.On = QuickSetting.Write(FindForm(), "remoteControlAtStartup", on) ? on : !on; Reload(); };
            d.Controls.Add(remoteSwitch);

            Panel e = Ui.Card(this, Left0, 398, Wide, 112);
            Ui.Label(e, "Last time Claude closed", 20, 12, 300, 22, Theme.Body(13f, FontStyle.Bold));
            lastTitle = Ui.Label(e, "", 20, 36, 560, 24, Theme.Body(15f));
            lastWhy = Ui.Label(e, "", 20, 62, 560, 40, null, Theme.Muted);
            Ui.Button(e, "All closings", Wide - 20 - 130, 18, 130, 34, delegate { Main.Show<ClosingsPage>(); });

            Panel f = Ui.Card(this, Left0, 524, Wide, 96);
            Ui.Label(f, "Last 7 days", 20, 12, 300, 22, Theme.Body(13f, FontStyle.Bold));
            week = Ui.Label(f, "", 20, 38, Wide - 40, 48);
        }

        public override void Reload()
        {
            ClaudeState s = Watcher.State;
            bool offline = s.Running && Connection.Down;
            status.Text = offline ? "Claude has no connection" : s.Running ? "Claude is running" : "Claude is not running";
            status.ForeColor = s.Running && !offline ? Theme.Text : Theme.Bad;
            detail.Text = offline ? Connection.Note : s.Running
                ? "Since " + Clock.Short(s.Since) + "   ·   " + s.Processes + " processes   ·   " + s.MemoryMb.ToString("N0") + " MB"
                : s.Note;
            note.Text = "Checked at " + (s.Checked == default(DateTime) ? "..." : Clock.Time(s.Checked)) + ", every " + Config.Int("checkSeconds") + " seconds." +
                        (Config.Paused ? "  Reopening is paused until " + Clock.Time(DateTime.Parse(Config.Text("pausedUntil")), false) + "." : "");
            pause.Text = Config.Paused ? "Resume" : "Pause 1 hour";

            Work(() => new Data
            {
                Efficiency = Efficiency.Saved(), Limits = Limits.Read(), Last = Incidents.Recent(200).FirstOrDefault(i => i.CauseId != Incident.Offline),
                Remote = Json.ParseObject(Paths.ReadOrEmpty(ClaudeFiles.UserSettings)).Bool("remoteControlAtStartup"), Connected = Limits.Connected, Apps = ClaudeApps.Now(),
                Week = Usage.Total(Usage.Between(DateTime.Now.AddDays(-7), DateTime.Now)), Models = Usage.Between(DateTime.Now.AddDays(-7), DateTime.Now).Keys.Count(k => k != ""),
            }, d =>
            {
                week.Text = d.Week.Messages == 0 ? Usage.Status :
                    d.Week.Messages.ToString("N0") + " answers from " + d.Models + " model" + (d.Models == 1 ? "" : "s") + "   ·   " + Fmt.Tokens(d.Week.AllInput) + " tokens in, " +
                    (100.0 * d.Week.CacheRead / Math.Max(1, d.Week.AllInput)).ToString("0") + "% of them from the cache   ·   " + Fmt.Tokens(d.Week.Output) + " tokens out\n" +
                    (d.Week.Turns == 0 ? "" : d.Week.Turns + " turns, " + Fmt.Span(d.Week.TurnSeconds / (double)d.Week.Turns) + " each on average   ·   longest wait without output " + Fmt.Span(d.Week.LongestSilence));
                score.Text = d.Efficiency.Score.ToString();
                score.ForeColor = Meter.ColourFor(d.Efficiency.Score);
                meter.Value = d.Efficiency.Score;
                ClaudeApps apps = d.Apps;
                limits.Text = apps.DesktopStill ? "Claude is not running,\nso usage is not updating.\nSee Usage."
                    : apps.LimitsKnown && (d.Limits.FiveHour.HasValue || d.Limits.SevenDay.HasValue)
                    ? "Session: " + (d.Limits.FiveHour.HasValue ? d.Limits.FiveHour.Value.ToString("0") + "% used" : "not reported") + "\n" +
                      "Week: " + (d.Limits.SevenDay.HasValue ? d.Limits.SevenDay.Value.ToString("0") + "% used" : "not reported") + "\n" + Clock.Short(d.Limits.Seen)
                    : !apps.Desktop && !apps.Code ? "No Claude chosen\nor found. See Settings."
                    : apps.Code && apps.CodeOutcome == LiveUsage.Outcome.NotSignedIn ? "Claude Code is not\nsigned in. See Usage."
                    : "Not read yet.\nSee Usage.";
                remote.Text = RemoteChats.Status != "" ? RemoteChats.Status : d.Remote ? "On for every new session.\nYour sessions can be reached from your phone." : "Not switched on for new sessions.\nA session must be connected by hand.";
                remoteSwitch.On = d.Remote;
                lastTitle.Text = d.Last == null ? "No closing on record yet." : d.Last.Title;
                lastWhy.Text = d.Last == null ? "When Claude closes, the cause is worked out and shown here." :
                    Clock.Stamp(d.Last.When) + "   ·   confidence " + d.Last.Confidence + "\n" + (d.Last.Evidence.Count > 0 ? d.Last.Evidence[0] : "");
            });
        }
    }

    sealed class UsagePage : Page
    {
        sealed class Data
        {
            public Limits Limits; public DateTime WeekStart; public double ThisWeek, Usual; public int Weeks, PercentWeeks; public double? UsualPercent, WeekNow, FocusNow;
            public double[] Days = new double[14]; public List<KeyValuePair<string, Tally>> Models; public Tally Week, SevenDays; public string Status, WeekHow; public bool Connected; public ClaudeApps Apps; public FreeReset Reset;
        }

        readonly Label fiveValue, fiveNote, weekValue, weekNote, headline, focusLine, compare, compareNote, timing;
        readonly Meter fiveMeter, weekMeter;
        readonly Btn connect, useReset, noticeButton;
        readonly Panel chart, table, notice, tip;
        readonly Label noticeTitle, noticeText, tipText;
        readonly Btn tipButton;
        Action tipAction;
        readonly Panel[] limitCards;
        Action noticeAction;
        Data shown;

        public UsagePage(MainForm main) : base(main, "Usage", "Your plan limits for all models together, as Claude records them, and what the transcripts on this PC add up to.")
        {
            int half = (Wide - 14) / 2;
            Panel a = Ui.Card(this, Left0, Top0, half, 118), b = Ui.Card(this, Left0 + half + 14, Top0, half, 118);
            limitCards = new[] { a, b };

            // In place of the two limit cards when they cannot be read, saying why and what the person can do about it.
            // It never offers a sign-in: the program has none, and asks for none.
            notice = Ui.Card(this, Left0, Top0, Wide, 118);
            notice.Visible = false;
            noticeTitle = Ui.Label(notice, "", 20, 12, Wide - 210, 24, Theme.Body(14.5f, FontStyle.Bold));
            noticeText = Ui.Label(notice, "", 20, 38, Wide - 210, 72, Theme.Body(12f), Theme.Muted);
            noticeButton = Ui.Button(notice, "", Wide - 20 - 150, 40, 150, 36, delegate { if (noticeAction != null) noticeAction(); }, true);

            // Title, figure and note each keep to their own box: a label paints its background over any label it overlaps.
            Ui.Label(a, "Session limit, all models (5 hours)", 20, 12, 300, 22, Theme.Body(13f, FontStyle.Bold));
            fiveValue = Ui.Label(a, "", 20, 36, 120, 38, Theme.Head(27f));
            fiveNote = Ui.Label(a, "", 150, 38, half - 170, 50, Theme.Body(12f), Theme.Muted);
            fiveNote.TextAlign = ContentAlignment.TopRight;
            fiveMeter = new Meter { Bounds = new Rectangle(Theme.S(20), Theme.S(90), Theme.S(half - 40), Theme.S(14)), LessIsBetter = true, Baseline = -1 };
            a.Controls.Add(fiveMeter);
            Ui.Label(b, "Weekly limit, all models", 20, 12, 300, 22, Theme.Body(13f, FontStyle.Bold));
            weekValue = Ui.Label(b, "", 20, 36, 120, 38, Theme.Head(27f));
            weekNote = Ui.Label(b, "", 150, 38, half - 170, 50, Theme.Body(12f), Theme.Muted);
            weekNote.TextAlign = ContentAlignment.TopRight;
            weekMeter = new Meter { Bounds = new Rectangle(Theme.S(20), Theme.S(90), Theme.S(half - 40), Theme.S(14)), LessIsBetter = true, Baseline = -1 };
            b.Controls.Add(weekMeter);
            // Hands Claude Code's own status line the limits too, once it is reading them. Hidden otherwise.
            connect = Ui.Button(this, "Add status line", Left0 + Wide - 150, 24, 150, 32, delegate { Connect(); });
            connect.Visible = false;
            Ui.Tip(connect, "Shows your limits under Claude Code's prompt in the terminal, and keeps this page current while you work there. Everything stays on this PC.");

            // A free reset on record takes the place of the line under the title, with the button that leads to using it.
            useReset = Ui.Button(this, "Use reset", Left0, 58, 104, 26, delegate { UseReset(); }, true);
            useReset.Visible = false;

            Panel c = Ui.Card(this, Left0, 224, Wide, 130);
            // The two weekly lines are one pair: same size, same weight.
            headline = Ui.Label(c, "", 20, 10, Wide - 40, 24, Theme.Body(14f, FontStyle.Bold));
            focusLine = Ui.Label(c, "", 20, 34, Wide - 40, 24, Theme.Body(14f, FontStyle.Bold));
            compare = Ui.Label(c, "", 20, 58, Wide - 40, 22);
            compareNote = Ui.Label(c, "", 20, 82, Wide - 40, 40, Theme.Body(12.5f), Theme.Muted);

            chart = Ui.Card(this, Left0, 366, Wide, 116);
            chart.Paint += PaintChart;
            table = Ui.Card(this, Left0, 494, Wide, 116);
            table.Paint += PaintTable;
            timing = Ui.Label(this, "", Left0, 614, Wide, 38, Theme.Body(12.5f), Theme.Muted);

            // The way to live figures, for as long as Claude Code is not giving them.
            tip = Ui.Card(this, Left0, 658, Wide, 52);
            tip.Visible = false;
            tipText = Ui.Label(tip, "", 18, 6, Wide - 222, 40, Theme.Body(12f), Theme.Text);
            tipText.TextAlign = ContentAlignment.MiddleLeft;
            tipButton = Ui.Button(tip, "", Wide - 18 - 170, 10, 170, 32, delegate { if (tipAction != null) tipAction(); }, true);
        }

        /// <summary>
        /// Asks first, then opens Claude's usage page, where the person presses "Reset for free" under their own sign-in.
        /// The program has no sign-in to Claude and does not press it for them.
        /// </summary>
        void UseReset()
        {
            FreeReset reset = shown == null ? null : shown.Reset;
            if (reset == null) return;
            if (!Ask.Yes(FindForm(), "Use your " + reset.Kind + " reset now?", "This opens Claude's usage page in your browser. Under Limit resets, press Reset for free. " +
                "That clears your " + reset.Kind + " limit at once and the reset is then spent: it cannot be taken back. It expires " + Clock.Date(reset.Expires) + ".", "Open the page")) return;
            Ui.Open("https://claude.ai/settings/usage");
            if (Ask.Yes(FindForm(), "Did you use the reset?", "If you pressed Reset for free, it is taken off this page, and the next reading shows your new figures.", "Yes, it is used", "Not yet"))
                FreeReset.Save("", DateTime.Today);
            Reload();
        }

        /// <summary>
        /// Says, when the limits cannot be read, why not and what the person does about it. Each case names where the
        /// figures come from. The program never signs in and never offers to: signing in happens in Claude itself.
        /// </summary>
        void ShowNotice(Data d)
        {
            ClaudeApps apps = d.Apps;
            long minutes = Config.Int("usageMinutes");
            string every = minutes + " minute" + (minutes == 1 ? "" : "s"), never = Brand.Name + " never signs in, never asks for your account and never opens a sign-in. ";
            string title = null, text = null, button = null;
            Action act = () => { Watcher.CheckNow(); LiveUsage.CheckNow(); Reload(); };
            if (!apps.Desktop && !apps.Code)
            {
                title = "No Claude to read your usage from";
                text = "Usage is read from the Claude desktop app or Claude Code, whichever you chose in Settings, and neither of your choices was found on this PC. Install it, or change the choice in Options.";
                button = "Settings"; act = () => Main.Show<OptionsPage>();
            }
            else if (apps.DesktopStill)
            {
                title = "Claude is not running";
                text = "The Claude desktop app records your usage only while it is open. It is closed now and " + (Config.Paused ? "reopening is paused" : "Reopen Claude is off in Settings") + ", so nothing is updating" +
                       (d.Limits.SevenDay.HasValue ? "; the figures below are from " + Clock.Short(d.Limits.Seen) : "") + ". Open Claude and they update by themselves.";
                button = "Check again";
            }
            else if (!apps.LimitsKnown && apps.Code && apps.CodeOutcome == LiveUsage.Outcome.NotTried)
            {
                title = "Reading your usage";
                text = "Claude Code's own command, " + LiveUsage.Command + ", is being run. It answers on this PC without using your limits. This takes a few seconds.";
            }
            else if (!apps.LimitsKnown && apps.Code && apps.CodeOutcome == LiveUsage.Outcome.NotSignedIn)
            {
                title = "Claude Code is detected, but not signed in";
                text = "Usage is read every " + every + " with Claude Code's own command, " + LiveUsage.Command + ", which works only once Claude Code is signed in. " + never +
                       "To sign in, open a terminal, type claude and follow Claude's own steps. Then press I've signed in.";
                button = "I've signed in";
            }
            else if (!apps.LimitsKnown && apps.Code && apps.CodeOutcome == LiveUsage.Outcome.Failed)
            {
                title = "Claude Code gave no usage figures";
                text = "Claude Code answered " + LiveUsage.Command + " without the percentages this program reads. " + LiveUsage.Note + " It is tried again every " + every + ".";
                button = "Try again";
            }
            else if (!apps.LimitsKnown)
            {
                title = "No usage recorded by the Claude app yet";
                text = "Usage is read from the record the Claude desktop app keeps in its own folder on this PC, which it writes only while it is open and signed in. " + never +
                       "If Claude asks you to sign in, do it in Claude itself, use it for a moment, then press I've signed in.";
                button = "I've signed in";
            }
            notice.Visible = title != null;
            noticeTitle.Text = title ?? "";
            noticeText.Text = text ?? "";
            noticeButton.Visible = button != null;
            noticeButton.Text = button ?? "";
            noticeAction = act;
            ShowTip(apps);
        }

        /// <summary>
        /// Points to Claude Code while it is not giving live figures: where to get it when it is not installed, and what to
        /// do when it is detected but switched off or not signed in. Not shown when the notice above already says it.
        /// </summary>
        void ShowTip(ClaudeApps apps)
        {
            string text = null, button = null;
            Action act = null;
            bool said = notice.Visible && apps.Code;
            if (!apps.CodeReads && !said)
            {
                if (!apps.CodeInstalled)
                {
                    text = "For live usage every 2 minutes, Fable included, install Claude Code and sign in to it once. The desktop app alone saves your usage only now and then.";
                    button = "Get Claude Code"; act = () => Ui.Open(Brand.ClaudeCodeSetup);
                }
                else if (!ClaudeApps.Chosen("code"))
                {
                    text = "Claude Code is detected, but switched off in Settings. Switch it on for live usage every 2 minutes, Fable included.";
                    button = "Settings"; act = () => Main.Show<OptionsPage>();
                }
                else if (apps.CodeOutcome == LiveUsage.Outcome.NotSignedIn)
                {
                    text = "Claude Code is detected, but not signed in. Open a terminal, type claude and sign in through its own steps, then press I've signed in.";
                    button = "I've signed in"; act = () => { LiveUsage.CheckNow(); Reload(); };
                }
            }
            tip.Visible = text != null;
            tipText.Text = text ?? "";
            tipButton.Text = button ?? "";
            tipAction = act;
        }

        /// <summary>Installs this program as Claude's status line command, the documented way to be handed the plan limits.</summary>
        void Connect()
        {
            JObject settings = Json.ParseObject(Paths.ReadOrEmpty(ClaudeFiles.UserSettings));
            string mine = "\"" + Paths.Exe + "\" --statusline";
            JObject existing = settings.Obj("statusLine");
            if (existing != null && existing.Str("command") != mine &&
                !Ask.Yes(FindForm(), "Replace your status line?", "Your settings already name a status line, the line under Claude Code's prompt. Replacing it shows your limits and context use there instead. Everything stays on this PC, and a backup of settings.json is kept.", "Replace")) return;
            if (existing == null &&
                !Ask.Yes(FindForm(), "Add a status line to Claude Code?", "Claude Code can show a line under its prompt. This makes Claude Monitor draw it: your session and weekly limits and how full the context is. The same figures keep this page current. Everything stays on this PC, and a backup of settings.json is kept.", "Add it")) return;
            var line = new JObject();
            line["type"] = "command"; line["command"] = mine; line["refreshInterval"] = 60L;
            if (QuickSetting.Write(FindForm(), "statusLine", line)) Reload();
        }

        public override void Reload()
        {
            Work(() =>
            {
                var d = new Data { Limits = Limits.Read(), Status = Usage.Status, Connected = Limits.Connected, Apps = ClaudeApps.Now(), Reset = FreeReset.Read() };
                d.WeekStart = Usage.WeekStart(d.Limits, out d.WeekHow);
                Usage.WeekComparison(d.WeekStart, out d.ThisWeek, out d.Usual, out d.Weeks);
                d.UsualPercent = Limits.UsualWeekPercent(d.WeekStart, out d.PercentWeeks);
                // The estimate is only wanted when the recording is more than a quarter of an hour old.
                if ((DateTime.Now - d.Limits.Seen).TotalMinutes > 15) d.WeekNow = Limits.Now(d.Limits.SevenDay, d.Limits.Seen, d.WeekStart, null);
                if ((DateTime.Now - d.Limits.FocusSeen).TotalMinutes > 15) d.FocusNow = Limits.Now(d.Limits.Focus, d.Limits.FocusSeen, d.WeekStart, Config.Text("focusModel"));
                DateTime today = DateTime.Today;
                for (int i = 0; i < 14; i++) d.Days[i] = Usage.Total(Usage.Between(today.AddDays(i - 13), today.AddDays(i - 12))).Weighted;
                var week = Usage.Between(d.WeekStart, DateTime.Now);
                d.Week = Usage.Total(week);
                d.SevenDays = Usage.Total(Usage.Between(DateTime.Now.AddDays(-7), DateTime.Now));
                d.Models = week.Where(m => m.Key != "").OrderByDescending(m => m.Value.Weighted).Take(4).ToList();
                return d;
            }, Show);
        }

        void Show(Data d)
        {
            shown = d;
            ClaudeApps apps = d.Apps;
            About.ForeColor = d.Reset == null ? Theme.Muted : d.Reset.DaysLeft <= 7 ? Theme.Warn : Theme.Text;
            About.Text = d.Reset == null ? "Your plan limits as " + apps.Names + " record" + (apps.Desktop && apps.Code ? "" : "s") + " them, and what the transcripts on this PC add up to."
                : "Free reset on hand: " + d.Reset.Kind + " reset, expires " + Clock.Date(d.Reset.Expires) + (d.Reset.DaysLeft == 0 ? ", today." : ", in " + d.Reset.DaysLeft + " day" + (d.Reset.DaysLeft == 1 ? "." : "s."));
            // The button follows the end of its sentence, centred on the line.
            useReset.Visible = d.Reset != null;
            About.Width = TextRenderer.MeasureText(About.Text, About.Font).Width + Theme.S(4);
            // A label writes its line from its top edge, so the middle of its capitals is the ascent less half a capital down.
            int middle = About.Top + (int)Math.Round(Theme.Ascent(About.Font) - Theme.Cap(About.Font) / 2);
            useReset.Location = new Point(About.Right + Theme.S(12), middle - useReset.Height / 2);
            if (d.Reset == null) About.Width = Theme.S(Wide);

            ShowNotice(d);
            foreach (Panel card in limitCards) card.Visible = !notice.Visible;
            connect.Visible = apps.CodeReads && !d.Connected;
            bool recorded = d.Limits.FiveHour.HasValue || d.Limits.SevenDay.HasValue;
            string waiting = recorded ? "Not recorded." : d.Connected ? "Waiting for Claude's\nfirst report." : "Nothing recorded yet.";
            // Two lines each; a reset time, when known, goes above them.
            Fill(fiveValue, fiveNote, fiveMeter, d.Limits.FiveHour, d.Limits.FiveHourResets, "recorded by " + d.Limits.Source + "\n" + Clock.Short(d.Limits.FiveSeen), waiting);
            Fill(weekValue, weekNote, weekMeter, d.Limits.SevenDay, d.Limits.SevenDayResets, "recorded by " + d.Limits.WeekSource + "\n" + Clock.Short(d.Limits.Seen), waiting);

            // The headline: all models first, then the model the person asked to have called out.
            double? weekPercent = d.WeekNow ?? d.Limits.SevenDay;
            string all = !d.Limits.SevenDay.HasValue ? "All models: no weekly percentage recorded yet."
                : "All models: " + d.Limits.SevenDay.Value.ToString("0") + "% of the week used" + (d.WeekNow.HasValue ? ", about " + d.WeekNow.Value.ToString("0") + "% by now (estimate)." : ".");
            string focus = Config.Text("focusModel");
            var focused = d.Models.Where(m => focus != "" && m.Key.IndexOf(focus, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
            double weekAll = Math.Max(1, d.Week.Weighted);
            string one = "";
            if (d.Limits.Focus.HasValue)
                one = Capital(focus) + " only: " + d.Limits.Focus.Value.ToString("0") + "% of its week used" + (d.FocusNow.HasValue ? ", about " + d.FocusNow.Value.ToString("0") + "% by now (estimate)" : "") +
                      ".  Recorded " + Clock.Short(d.Limits.FocusSeen) + ".";
            else if (focused.Count > 0)
            {
                double share = focused.Sum(m => m.Value.Weighted) / weekAll;
                one = Capital(focus) + ": " + (share * 100).ToString("0") + "% of this week's tokens" +
                      (weekPercent.HasValue ? ", which is about " + (share * weekPercent.Value).ToString("0") + " of those " + weekPercent.Value.ToString("0") + " points (estimate)." : ".");
            }
            else if (focus != "" && d.Models.Count > 0) one = Capital(focus) + ": not used this week.";
            bool any = recorded || d.Limits.Focus.HasValue;
            headline.Text = any ? all : "Plan limits: none read yet.";
            focusLine.Text = any ? one : "";

            string usual = d.Weeks == 0 ? "No earlier week on record to compare with yet." :
                "Usual by this point: " + Fmt.Tokens(d.Usual) + " (average of " + d.Weeks + " earlier week" + (d.Weeks == 1 ? "" : "s") + ").";
            compare.Text = "This week so far: " + Fmt.Tokens(d.ThisWeek) + " weighted tokens.  " + usual;
            string verdict = d.Weeks == 0 || d.Usual <= 0 ? "" :
                d.ThisWeek > d.Usual * 1.1 ? "You are " + ((d.ThisWeek / d.Usual - 1) * 100).ToString("0") + "% above your usual pace.  " :
                d.ThisWeek < d.Usual * 0.9 ? "You are " + ((1 - d.ThisWeek / d.Usual) * 100).ToString("0") + "% below your usual pace.  " : "You are at your usual pace.  ";
            string official = d.UsualPercent.HasValue && d.Limits.SevenDayResets.HasValue
                ? "At this point of " + d.PercentWeeks + " earlier week" + (d.PercentWeeks == 1 ? "" : "s") + " the weekly limit stood at " + d.UsualPercent.Value.ToString("0") + "% on average.  " : "";
            compareNote.Text = verdict + official + "The week began " + Clock.Short(d.WeekStart) + " (" + d.WeekHow + ").";

            Tally turns = d.SevenDays;
            timing.Text = turns.Turns == 0 ? d.Status :
                "Last 7 days: " + turns.Turns + " turns, " + Fmt.Span(turns.TurnSeconds / (double)turns.Turns) + " each on average, " + Fmt.Span(turns.ThinkingMs / 1000.0) +
                " spent thinking, longest wait without output " + Fmt.Span(turns.LongestSilence) + ".   " + d.Status;
            chart.Invalidate(); table.Invalidate();
        }

        static string Capital(string s) { return s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s.Substring(1); }

        static void Fill(Label value, Label note, Meter meter, double? percent, DateTime? resets, string from, string waiting)
        {
            value.Text = percent.HasValue ? percent.Value.ToString("0") + "%" : "--";
            meter.Value = (int)(percent ?? 0);
            note.Text = !percent.HasValue ? waiting : resets.HasValue && resets.Value > DateTime.Now ? Fmt.Until(resets.Value) + "\n" + from : from;
        }

        void PaintChart(object sender, PaintEventArgs e)
        {
            var g = e.Graphics;
            TextRenderer.DrawText(g, "Last 14 days, weighted tokens per day (" + Clock.ZoneNow + ")", Theme.Body(13f, FontStyle.Bold), new Point(Theme.S(20), Theme.S(10)), Theme.Text);
            if (shown == null) return;
            double top = Math.Max(1, shown.Days.Max());
            int left = Theme.S(20), baseY = Theme.S(92), slot = (chart.Width - Theme.S(40)) / 14, barW = slot - Theme.S(12), maxH = Theme.S(42);
            for (int i = 0; i < 14; i++)
            {
                DateTime day = DateTime.Today.AddDays(i - 13);
                int h = (int)Math.Max(shown.Days[i] > 0 ? Theme.S(2) : 0, maxH * shown.Days[i] / top), x = left + i * slot + Theme.S(6);
                if (h > 0)
                    using (var path = Theme.Round(new RectangleF(x, baseY - h, barW, h), Theme.S(3f)))
                    using (var b = new SolidBrush(i == 13 ? Theme.Accent : Theme.Mix(Theme.Accent, Theme.Panel, 0.45f))) g.FillPath(b, path);
                var cell = new Rectangle(left + i * slot, baseY + Theme.S(4), slot, Theme.S(18));
                TextRenderer.DrawText(g, Clock.Day(day), Theme.Body(11f), cell, Theme.Muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPrefix);
                if (shown.Days[i] > 0)
                    TextRenderer.DrawText(g, Fmt.Tokens(shown.Days[i]), Theme.Body(10.5f), new Rectangle(left + i * slot, baseY - h - Theme.S(17), slot, Theme.S(16)), Theme.Muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPrefix);
            }
        }

        void PaintTable(object sender, PaintEventArgs e)
        {
            var g = e.Graphics;
            string[] heads = { "Model, this week", "Answers", "Fresh input", "Cached input", "Output", "Share", "Week points" };     // points: the model's share of the all-models percentage, an estimate
            int[] x = { 20, 250, 330, 420, 520, 600, 660 };
            for (int i = 0; i < heads.Length; i++)
                TextRenderer.DrawText(g, heads[i], Theme.Body(12f, FontStyle.Bold), new Point(Theme.S(x[i]), Theme.S(10)), Theme.Muted, TextFormatFlags.NoPrefix);
            if (shown == null) return;
            if (shown.Models.Count == 0)
            {
                TextRenderer.DrawText(g, "No answers recorded this week.", Theme.Body(), new Point(Theme.S(20), Theme.S(36)), Theme.Muted);
                return;
            }
            double all = Math.Max(1, shown.Week.Weighted);
            double? percent = shown.WeekNow ?? shown.Limits.SevenDay;
            for (int r = 0; r < shown.Models.Count; r++)
            {
                Tally t = shown.Models[r].Value;
                string[] cells =
                {
                    Fmt.Model(shown.Models[r].Key), t.Messages.ToString("N0"), Fmt.Tokens(t.Input + t.CacheWrite), Fmt.Tokens(t.CacheRead), Fmt.Tokens(t.Output),
                    (t.Weighted / all * 100).ToString("0") + "%", percent.HasValue ? "about " + (t.Weighted / all * percent.Value).ToString("0") : "--",
                };
                for (int i = 0; i < cells.Length; i++)
                    TextRenderer.DrawText(g, cells[i], Theme.Body(), new Point(Theme.S(x[i]), Theme.S(33 + r * 19)), Theme.Text, TextFormatFlags.NoPrefix);
            }
        }
    }

    /// <summary>
    /// Which conversations use the most, how much context each re-reads per answer, and how much of it came from turns
    /// another session started. Sessions that message each other are where usage climbs fastest: every message starts a
    /// full turn on the other side.
    /// </summary>
    sealed class SessionsPage : Page
    {
        sealed class Data { public List<Usage.SessionUse> Day, Five; }

        // An answer that re-reads more than this much context is better served by a fresh session with a handoff note.
        const long LongContext = 250000;
        const int Rows = 10;

        readonly Label dayLine, fiveLine, advice;
        readonly Panel table;
        readonly Btn rules;
        Data shown;

        public SessionsPage(MainForm main) : base(main, "Sessions", "The conversations that used the most in the last 24 hours, and how much came from sessions messaging each other.")
        {
            Panel top = Ui.Card(this, Left0, Top0, Wide, 92);
            Ui.Label(top, "All conversations", 20, 12, 240, 22, Theme.Body(13f, FontStyle.Bold));
            dayLine = Ui.Label(top, "", 20, 38, Wide - 40, 22);
            fiveLine = Ui.Label(top, "", 20, 60, Wide - 40, 22, null, Theme.Muted);

            table = Ui.Card(this, Left0, Top0 + 106, Wide, 46 + Rows * 19);
            table.Paint += PaintTable;

            Panel bottom = Ui.Card(this, Left0, Top0 + 106 + 46 + Rows * 19 + 14, Wide, 84);
            advice = Ui.Label(bottom, "", 20, 10, Wide - 230, 64, Theme.Body(12f), Theme.Text);
            rules = Ui.Button(bottom, "Show the rules", Wide - 20 - 170, 24, 170, 36, delegate
            {
                Entry first = Catalog.Entries.FirstOrDefault(e => e.Cat == "rules-sessions");
                if (first != null) Main.Choose(first);
            }, true);
        }

        public override void Reload()
        {
            Work(() => new Data { Day = Usage.SessionsBetween(DateTime.Now.AddHours(-24), DateTime.Now), Five = Usage.SessionsBetween(DateTime.Now.AddHours(-5), DateTime.Now) }, Show);
        }

        static string Summary(List<Usage.SessionUse> list, string span)
        {
            var all = new Tally(); var peers = new Tally();
            foreach (var u in list) { all.Add(u.All); peers.Add(u.FromPeers); }
            if (all.Messages == 0) return span + ": no answers recorded.";
            return span + ": " + Fmt.Tokens(all.Weighted) + " weighted tokens, " + list.Count + " conversation" + (list.Count == 1 ? "" : "s") +
                ", " + Fmt.Tokens(all.AllInput / (double)all.Messages) + " context per answer, " +
                (peers.Weighted / all.Weighted * 100).ToString("0") + "% started by other sessions.";
        }

        void Show(Data d)
        {
            shown = d;
            dayLine.Text = Summary(d.Day, "Last 24 hours");
            fiveLine.Text = Summary(d.Five, "Last 5 hours");
            var heavy = d.Day.Where(u => u.All.AllInput / Math.Max(1, u.All.Messages) > LongContext).Select(u => u.Name).Distinct().ToList();
            var chatty = d.Day.Where(u => u.FromPeers.Turns >= 10 && u.FromPeers.Weighted > u.All.Weighted / 2).Select(u => u.Name).Distinct().ToList();
            var parts = new List<string>();
            if (heavy.Count > 0) parts.Add("Long context: " + string.Join(", ", heavy) + ". A fresh session with a handoff note re-reads far less on every answer.");
            if (chatty.Count > 0) parts.Add("Mostly driven by other sessions: " + string.Join(", ", chatty) + ". Fewer, larger messages between them cost less.");
            advice.Text = parts.Count > 0 ? string.Join("  ", parts) : "Nothing stands out: no conversation re-reads more than " + Fmt.Tokens(LongContext) + " per answer or runs mostly on messages from other sessions.";
            table.Invalidate();
        }

        void PaintTable(object sender, PaintEventArgs e)
        {
            var g = e.Graphics;
            string[] heads = { "Conversation, last 24 hours", "Answers", "Context per answer", "Share", "From others", "Their turns" };
            int[] x = { 20, 250, 330, 470, 540, 640 };
            for (int i = 0; i < heads.Length; i++)
                TextRenderer.DrawText(g, heads[i], Theme.Body(12f, FontStyle.Bold), new Point(Theme.S(x[i]), Theme.S(10)), Theme.Muted, TextFormatFlags.NoPrefix);
            if (shown == null) return;
            if (shown.Day.Count == 0)
            {
                TextRenderer.DrawText(g, "No answers recorded in the last 24 hours.", Theme.Body(), new Point(Theme.S(20), Theme.S(36)), Theme.Muted);
                return;
            }
            double all = Math.Max(1, shown.Day.Sum(u => u.All.Weighted));
            var rows = shown.Day.Take(Rows).ToList();
            for (int r = 0; r < rows.Count; r++)
            {
                Usage.SessionUse u = rows[r];
                double perAnswer = u.All.AllInput / (double)Math.Max(1, u.All.Messages);
                string[] cells =
                {
                    u.Name, u.All.Messages.ToString("N0"), Fmt.Tokens(perAnswer), (u.All.Weighted / all * 100).ToString("0") + "%",
                    (u.FromPeers.Weighted / Math.Max(1, u.All.Weighted) * 100).ToString("0") + "%", u.FromPeers.Turns + " of " + u.All.Turns,
                };
                for (int i = 0; i < cells.Length; i++)
                {
                    Color colour = i == 2 && perAnswer > LongContext ? Theme.Warn : Theme.Text;
                    var cell = new Rectangle(Theme.S(x[i]), Theme.S(33 + r * 19), Theme.S((i + 1 < x.Length ? x[i + 1] : Wide - 20) - x[i] - 8), Theme.S(19));
                    TextRenderer.DrawText(g, cells[i], Theme.Body(), cell, colour, TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
                }
            }
        }
    }

    /// <summary>
    /// Takes the figures Claude shows on its own usage screen (in the app or on the phone). Claude writes the all-models
    /// figure to this PC only now and then, and never the single-model figure or the reset time, so typing them in once
    /// gives the estimates a true starting point.
    /// </summary>
    sealed class EfficiencyPage : Page
    {
        sealed class Data { public EfficiencyResult Result; public Tally Week; }

        readonly Label score, parts, measured, about;
        readonly Meter meter;
        readonly ListBox list;
        readonly Btn go;
        List<Factor> factors = new List<Factor>();

        public EfficiencyPage(MainForm main) : base(main, "Efficiency", "An estimate of how your settings and rules compare with Claude's defaults. 50 is a fresh install.")
        {
            Panel a = Ui.Card(this, Left0, Top0, Wide, 122);
            score = Ui.Label(a, "", 20, 12, 100, 56, Theme.Head(42f));
            Ui.Label(a, "out of 100", 22, 68, 100, 20, null, Theme.Muted);
            meter = new Meter { Bounds = new Rectangle(Theme.S(140), Theme.S(24), Theme.S(Wide - 164), Theme.S(36)) };
            a.Controls.Add(meter);
            parts = Ui.Label(a, "", 140, 66, Wide - 164, 20);
            measured = Ui.Label(a, "", 20, 94, Wide - 40, 20, null, Theme.Muted);

            list = Ui.List(this, Left0, 228, Wide, 292, 44, DrawFactor);
            list.SelectedIndexChanged += delegate { Pick(); };

            Panel b = Ui.Card(this, Left0, 534, Wide, 104);
            about = Ui.Label(b, "", 20, 12, Wide - 210, 82);
            go = Ui.Button(b, "Take me there", Wide - 20 - 150, 34, 150, 36, delegate
            {
                var f = list.SelectedItem as Factor;
                if (f != null && f.Entry != null) Main.Choose(f.Entry);
            }, true);
        }

        public override void Reload()
        {
            Work(() => new Data { Result = Efficiency.Saved(), Week = Usage.Total(Usage.Between(DateTime.Now.AddDays(-7), DateTime.Now)) }, d =>
            {
                EfficiencyResult r = d.Result;
                score.Text = r.Score.ToString();
                score.ForeColor = Meter.ColourFor(r.Score);
                meter.Value = r.Score;
                parts.Text = "Token use " + r.TokenScore + "     ·     Protection against stalls " + r.StallScore;
                measured.Text = d.Week.AllInput == 0 ? "Nothing measured in the last 7 days yet." :
                    "Measured, last 7 days: " + (100.0 * d.Week.CacheRead / d.Week.AllInput).ToString("0") + "% of input came from the cache; output was " +
                    (100.0 * d.Week.Output / (d.Week.AllInput + d.Week.Output)).ToString("0.0") + "% of all tokens.";

                // What costs points first, then safe gains (largest first), then gains that trade quality, then what is already earned.
                var ordered = r.Factors.Where(f => f.Points < -0.05).OrderBy(f => f.Points)
                    .Concat(r.Factors.Where(f => f.Available > 0.05 && f.Points >= -0.05).OrderBy(f => f.TradeOff).ThenByDescending(f => f.Available))
                    .Concat(r.Factors.Where(f => f.Available <= 0.05 && f.Points > 0.05).OrderByDescending(f => f.Points)).ToList();
                factors = ordered;
                Ui.Refill(list, ordered, f => f.Label);
            });
        }

        void Pick()
        {
            var f = list.SelectedItem as Factor;
            if (f == null) return;
            go.Visible = f.Entry != null;
            about.Text = f.Entry != null ? f.Entry.Text + (f.TradeOff ? "  This one trades quality for tokens: try it on routine work first." : "") :
                f.Label.StartsWith("Size") ? "Your rules file is read in full at the start of every session. Rules that earn their place are worth it; long explanations and history are not. Trim by hand on the Scripts page."
                : "Every connected MCP server sends the list of its tools with each request. Disconnect the ones you do not use, in Claude's own connector settings.";
        }

        void DrawFactor(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0) return;
            var f = (Factor)list.Items[e.Index];
            bool chosen = (e.State & DrawItemState.Selected) != 0;
            using (var b = new SolidBrush(chosen ? Theme.Mix(Theme.Field, Theme.Accent, 0.16f) : Theme.Field)) e.Graphics.FillRectangle(b, e.Bounds);
            string points; Color colour;
            if (f.Points < -0.05) { points = f.Points.ToString("0.#"); colour = Theme.Bad; }
            else if (f.Available > 0.05) { points = "+" + f.Available.ToString("0.#") + (f.TradeOff ? " trade-off" : " available"); colour = f.TradeOff ? Theme.Muted : Theme.Accent; }
            else { points = "+" + f.Points.ToString("0.#") + " earned"; colour = Theme.Good; }
            var r = e.Bounds;
            TextRenderer.DrawText(e.Graphics, f.Label + (f.Stall ? "   (stalls)" : ""), Theme.Body(13f, FontStyle.Bold), new Rectangle(r.X + Theme.S(14), r.Y + Theme.S(4), r.Width - Theme.S(180), Theme.S(20)), Theme.Text, TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
            TextRenderer.DrawText(e.Graphics, f.Detail, Theme.Body(12f), new Rectangle(r.X + Theme.S(14), r.Y + Theme.S(23), r.Width - Theme.S(180), Theme.S(18)), Theme.Muted, TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
            TextRenderer.DrawText(e.Graphics, points, Theme.Body(13f, FontStyle.Bold), new Rectangle(r.Right - Theme.S(170), r.Y, Theme.S(156), r.Height), colour, TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            using (var pen = new Pen(Theme.Line)) e.Graphics.DrawLine(pen, r.X, r.Bottom - 1, r.Right, r.Bottom - 1);
        }
    }

    sealed class ClosingsPage : Page
    {
        readonly ListBox list;
        readonly TextBox detail;

        public ClosingsPage(MainForm main) : base(main, "Closings", "Every time Claude closed or lost its connection, and what the evidence says.")
        {
            list = Ui.List(this, Left0, Top0, 340, 500, 48, DrawIncident);
            list.SelectedIndexChanged += delegate { Pick(); };
            detail = Ui.Field(this, Left0 + 354, Top0, Wide - 354, 500, true);
            detail.ReadOnly = true; detail.ScrollBars = ScrollBars.Vertical; detail.Font = Theme.Body(13f);
            Ui.Button(this, "Open the report", Left0 + 354, 604, 150, 34, delegate
            {
                if (!File.Exists(Incidents.ReportPath)) File.WriteAllText(Incidents.ReportPath, Incidents.Report(Incidents.Recent(200)));
                Ui.Open(Incidents.ReportPath);
            });
            Ui.Button(this, "Copy for Claude", Left0 + 354 + 162, 604, 150, 34, delegate
            {
                var i = list.SelectedItem as Incident;
                if (i == null) return;
                Clipboard.SetText(Incidents.Report(new List<Incident> { i }) + "\nThe full report is at: " + Incidents.ReportPath + "\n");
                Ask.Tell(FindForm(), "Copied", "This closing and the path of the full report are on the clipboard. Paste them into a chat with Claude to have it look into the cause.");
            });
        }

        public override void Reload()
        {
            Work(() => Incidents.Recent(200), found =>
            {
                if (found.Count == list.Items.Count && found.Count > 0 && found[0].When == ((Incident)list.Items[0]).When) return;
                Ui.Refill(list, found, i => i.When.Ticks.ToString());
                if (found.Count == 0) detail.Text = "Nothing yet.\r\n\r\nWhen Claude closes, " + Brand.Name + " reads its exit code and the Windows event logs, works out the cause, and lists it here.";
            });
        }

        void Pick()
        {
            var i = list.SelectedItem as Incident;
            if (i == null) return;
            detail.Text = i.Title + "\r\n" + Clock.Stamp(i.When) + "\r\nConfidence: " + i.Confidence + "\r\n" + i.Lasted +
                          "\r\n\r\nEvidence\r\n" + string.Join("\r\n", i.Evidence.Select(e => "  -  " + e));
        }

        void DrawIncident(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0) return;
            var i = (Incident)list.Items[e.Index];
            bool chosen = (e.State & DrawItemState.Selected) != 0;
            using (var b = new SolidBrush(chosen ? Theme.Mix(Theme.Field, Theme.Accent, 0.16f) : Theme.Field)) e.Graphics.FillRectangle(b, e.Bounds);
            var r = e.Bounds;
            TextRenderer.DrawText(e.Graphics, i.Title, Theme.Body(13f, FontStyle.Bold), new Rectangle(r.X + Theme.S(12), r.Y + Theme.S(5), r.Width - Theme.S(20), Theme.S(20)), Theme.Text, TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
            TextRenderer.DrawText(e.Graphics, Clock.Short(i.When) + "   ·   " + (i.CauseId == Incident.Offline ? "offline " : "ran ") + Incidents.Span(i.RanMinutes), Theme.Body(12f), new Rectangle(r.X + Theme.S(12), r.Y + Theme.S(25), r.Width - Theme.S(20), Theme.S(18)), Theme.Muted, TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
            using (var pen = new Pen(Theme.Line)) e.Graphics.DrawLine(pen, r.X, r.Bottom - 1, r.Right, r.Bottom - 1);
        }
    }

    sealed class OptionsPage : Page
    {
        // Every card has the same rows: the title, then a control every 32 pixels.
        const int Col = 364, Gap = 26, TopH = 248, LowH = 188, Row0 = 46, Step = 32;
        static int RowY(int n) { return Row0 + n * Step; }

        readonly Toggle startup;
        readonly Label sample, updateNote;
        readonly Btn check, install;
        readonly Panel dot;

        public OptionsPage(MainForm main) : base(main, "Settings", "How " + Brand.Name + " itself behaves. Saved as you change them.")
        {
            int right = Left0 + Col + Gap, lower = Top0 + TopH + 14;

            Panel a = Card(Left0, Top0, TopH, "Watching Claude");
            Ui.Label(a, "Look for Claude every", 20, RowY(0) + 2, 150, 24);
            Number(a, 172, RowY(0), 56, "checkSeconds", 5, 3600);
            Ui.Label(a, "seconds", 236, RowY(0) + 2, 100, 24);
            Flag(a, "Reopen Claude when it closes", RowY(1), "reopenClaude");
            Flag(a, "Open Claude when " + Brand.Name + " starts", RowY(2), "openClaudeAtStart");
            Flag(a, "Turn remote chats back on after a restart", RowY(3), "restoreRemote");
            startup = Ui.Check(a, "Start " + Brand.Name + " with Windows", 20, RowY(4), Col - 40, false, delegate
            {
                bool want = startup.On;
                Work(() => Startup.Set(want), ok => { if (!ok) { startup.On = !want; Ask.Tell(FindForm(), "Not changed", "Windows did not accept the startup task. The reason is in today's log."); } });
            });
            Ui.Label(a, "Runs from a Windows scheduled task, on its own.", 49, RowY(4) + 28, Col - 70, 20, Theme.Body(12f), Theme.Muted);

            // Which Claude the person uses: only those are looked for, read and shown.
            Panel c = Card(right, Top0, TopH, "Usage");
            Toggle useDesktop = null, useCode = null;
            EventHandler chose = delegate
            {
                Config.Set("claudeApps", useDesktop.On && useCode.On ? "both" : useDesktop.On ? "desktop" : useCode.On ? "code" : "none");
                LiveUsage.CheckNow();
            };
            useDesktop = Ui.Check(c, "Claude desktop app", 20, RowY(0), 230, ClaudeApps.Chosen("desktop"), chose);
            useCode = Ui.Check(c, "Claude Code (terminal)", 20, RowY(1), 230, ClaudeApps.Chosen("code"), chose);
            Found(c, RowY(0), ClaudeFound.Desktop());
            Found(c, RowY(1), ClaudeFound.CodeExe() != null);
            Ui.Label(c, "Read usage every", 20, RowY(2) + 2, 130, 24);
            Number(c, 152, RowY(2), 56, "usageMinutes", 1, 1440);
            Ui.Label(c, "minutes", 216, RowY(2) + 2, 80, 24);
            Ui.Label(c, "Week starts", 20, RowY(3) + 2, 90, 24);
            var days = new[] { "Follow Claude's weekly reset" }.Concat(System.Globalization.CultureInfo.InvariantCulture.DateTimeFormat.DayNames).ToArray();
            var dayBox = Ui.Combo(c, 112, RowY(3) - 1, Col - 132, days, (int)Config.Int("weekStartsDay") + 1);
            dayBox.SelectedIndexChanged += delegate { Config.Set("weekStartsDay", (long)dayBox.SelectedIndex - 1); };
            Ui.Tip(dayBox, "The weekday and hour are used only when Claude has not reported a reset time.");
            Ui.Label(c, "At hour", 20, RowY(4) + 2, 60, 24);
            Number(c, 84, RowY(4), 56, "weekStartsHour", 0, 23);
            Ui.Label(c, "Call out model", 156, RowY(4) + 2, 100, 24);
            TextBox focus = Ui.Field(c, 258, RowY(4), Col - 278, 26);
            focus.Text = Config.Text("focusModel");
            focus.Leave += delegate { Config.Set("focusModel", focus.Text.Trim().ToLowerInvariant()); };
            Ui.Tip(focus, "The model whose own weekly share the Usage page shows beside all models, for example fable or opus.");

            Panel b = Card(Left0, lower, LowH, "Alerts and tray");
            Flag(b, "Tell me when Claude closes or is reopened", RowY(0), "notify");
            Toggle warn = null;
            warn = Ui.Check(b, "Warn me when a limit reaches", 20, RowY(1), 220, Config.Flag("limitWarn"), delegate { Config.Set("limitWarn", warn.On); });
            warn.Name = "limitWarn";
            Number(b, 244, RowY(1), 50, "limitWarnAt", 1, 100);
            Ui.Label(b, "%", 300, RowY(1) + 2, 24, 24);
            Ui.Tip(warn, "Once for each session window and each week, as a note from the tray icon.");
            Flag(b, "Show the weekly figure in the tray tooltip", RowY(2), "trayUsage");
            Ui.Label(b, "Tray icon opens", 20, RowY(3) + 2, 120, 24);
            Choice(b, 142, RowY(3) - 1, Col - 162, new[] { "overview", "usage", "efficiency", "settings" }, new[] { "Overview", "Usage", "Efficiency", "Scripts" }, "trayOpens");

            // The program itself: its updates from the GitHub release, and the files it keeps.
            Panel f = Card(right, lower, LowH, Brand.Name + " " + Brand.Version, 150);
            Ui.Button(f, "GitHub", Col - 20 - 84 - 8 - 76, 10, 76, 28, delegate { Ui.Open(Brand.Repo); });
            Ui.Button(f, "Support", Col - 20 - 84, 10, 84, 28, delegate { using (var w = new DonateForm()) w.ShowDialog(FindForm()); }, true);
            Ui.Label(f, "Updates", 20, RowY(0) + 2, 60, 24);
            Choice(f, 84, RowY(0) - 1, Col - 104, new[] { "off", "notify", "auto" }, new[] { "Do not look", "Look every hour and tell me", "Look every hour and install" }, "updates");
            // One button: Check now, or Install while a newer version is waiting. The status sits beside it.
            check = Ui.Button(f, "Check now", 20, RowY(1) - 2, 110, 30, delegate { Updates.CheckNow(); });
            install = Ui.Button(f, "Install", 20, RowY(1) - 2, 110, 30, delegate
            {
                Release found = Updates.Available;
                if (found != null && Ask.Yes(FindForm(), "Install Version " + Updates.Name(found.Number) + " now?", Brand.Name + " closes for a few seconds, installs the new version and opens again. Your options and data are kept. Claude is not touched.", "Install"))
                    Updates.InstallNow();
            }, true);
            updateNote = Ui.Label(f, "", 142, RowY(1) - 2, Col - 162, 30, Theme.Body(12f), Theme.Muted);
            updateNote.TextAlign = ContentAlignment.MiddleLeft;
            dot = new Panel { Bounds = new Rectangle(Theme.S(142), Theme.S(RowY(1) + 8), Theme.S(10), Theme.S(10)), BackColor = f.BackColor };
            dot.Paint += delegate(object s, PaintEventArgs e) { Theme.Smooth(e.Graphics); using (var brush = new SolidBrush(Theme.Good)) e.Graphics.FillEllipse(brush, 0, 0, dot.Width - 1, dot.Height - 1); };
            f.Controls.Add(dot);
            Ui.Label(f, "Keep logs for", 20, RowY(2) + 2, 96, 24);
            Number(f, 118, RowY(2), 56, "logKeepDays", 1, 3650);
            Ui.Label(f, "days", 182, RowY(2) + 2, 40, 24);
            Ui.Button(f, "Data folder", Col - 20 - 112, RowY(2) - 2, 112, 30, delegate { Ui.Open(Paths.Data); });

            // Every date and time the program shows or logs follows these three choices.
            Panel t = Ui.Card(this, Left0, lower + LowH + 14, Wide, 132);
            Ui.Label(t, "Dates and times", 20, 14, 300, 22, Theme.Body(13f, FontStyle.Bold));
            Ui.Label(t, "Date", 20, RowY(0) + 2, 40, 24);
            Choice(t, 62, RowY(0) - 1, 170, Clock.DateFormats, new[] { "As Windows has it", "MM/DD/YYYY", "DD/MM/YYYY", "YYYY-MM-DD" }, "dateFormat");
            Ui.Label(t, "Clock", 252, RowY(0) + 2, 44, 24);
            Choice(t, 298, RowY(0) - 1, 170, new[] { "system", "12", "24" }, new[] { "As Windows has it", "12-hour (AM/PM)", "24-hour" }, "clock");
            Ui.Label(t, "Zone", 488, RowY(0) + 2, 40, 24);
            var zones = TimeZoneInfo.GetSystemTimeZones();
            ComboBox zone = Ui.Combo(t, 530, RowY(0) - 1, Wide - 550, new[] { "This PC's time zone" }.Concat(zones.Select(z => z.DisplayName)).ToArray(),
                1 + zones.ToList().FindIndex(z => z.Id == Config.Text("timeZone")));
            zone.SelectedIndexChanged += delegate { Config.Set("timeZone", zone.SelectedIndex == 0 ? "system" : zones[zone.SelectedIndex - 1].Id); Reload(); };
            sample = Ui.Label(t, "", 20, RowY(1) + 6, Wide - 40, 22);
            Ui.Label(t, "Used everywhere a date or time appears: the windows, the closing report and the log. The zone is always shown.", 20, RowY(2), Wide - 40, 20, Theme.Body(12f), Theme.Muted);
        }

        Panel Card(int x, int y, int height, string title, int titleWidth = Col - 40)
        {
            Panel card = Ui.Card(this, x, y, Col, height);
            Ui.Label(card, title, 20, 14, titleWidth, 22, Theme.Body(13f, FontStyle.Bold));
            return card;
        }

        static void Found(Control card, int y, bool found)
        {
            Label l = Ui.Label(card, found ? "found" : "not found", Col - 20 - 90, y + 2, 90, 22, Theme.Body(12f), found ? Theme.Good : Theme.Muted);
            l.TextAlign = ContentAlignment.MiddleRight;
        }

        public override void Reload()
        {
            Work(() => Startup.Enabled, on => startup.On = on);
            sample.Text = "Example:  " + Clock.Stamp(DateTime.Now) + "      short:  " + Clock.Short(DateTime.Now);
            Release found = Updates.Available;
            install.Visible = dot.Visible = found != null;
            check.Visible = found == null;
            updateNote.Left = Theme.S(found != null ? 160 : 142);
            updateNote.Text = found != null && !Updates.Note.EndsWith("...") ? Updates.Headline(found) : Updates.Note;
        }

        void Flag(Control parent, string text, int y, string key)
        {
            Toggle t = null;
            t = Ui.Check(parent, text, 20, y, Col - 40, Config.Flag(key), delegate { Config.Set(key, t.On); Watcher.CheckNow(); });
            t.Name = key;
        }

        /// <summary>A whole-number field tied to a config key. The value is saved when it is valid and the field is left.</summary>
        void Number(Control parent, int x, int y, int w, string key, int min, int max)
        {
            TextBox box = Ui.Field(parent, x, y, w, 26);
            box.Name = key;
            box.Text = Config.Int(key).ToString();
            box.TextAlign = HorizontalAlignment.Center;
            box.Leave += delegate
            {
                long v;
                if (long.TryParse(box.Text, out v) && v >= min && v <= max) { Config.Set(key, v); Watcher.CheckNow(); if (key == "usageMinutes") LiveUsage.CheckNow(); }
                else box.Text = Config.Int(key).ToString();
            };
        }

        void Choice(Control parent, int x, int y, int w, string[] values, string[] names, string key)
        {
            ComboBox box = Ui.Combo(parent, x, y, w, names, Array.IndexOf(values, Config.Text(key)));
            box.Name = key;
            box.SelectedIndexChanged += delegate { Config.Set(key, values[box.SelectedIndex]); Reload(); };
        }
    }
}
