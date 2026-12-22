using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace ClaudeMonitor
{
    static class Program
    {
        const string ShowSignal = "ClaudeMonitor.Show", QuitSignal = "ClaudeMonitor.Quit";

        [STAThread]
        static int Main(string[] args)
        {
            int data = Array.IndexOf(args, "--data");
            if (data >= 0 && data + 1 < args.Length) Paths.Data = Path.GetFullPath(args[data + 1]);

            // Claude runs this as its status line command: read its JSON, answer with one line, leave.
            if (args.Contains("--statusline"))
            {
                try
                {
                    string input = new StreamReader(Console.OpenStandardInput(), Encoding.UTF8).ReadToEnd();
                    byte[] line = Encoding.UTF8.GetBytes(Limits.FromStatusLine(input) + "\n");
                    using (Stream output = Console.OpenStandardOutput()) output.Write(line, 0, line.Length);
                    return 0;
                }
                catch (Exception e) { Log.Write("statusline", e.GetType().Name + ": " + e.Message); return 1; }
            }
            if (args.Contains("--startup")) return Startup.Set(args.Contains("on")) ? 0 : 1;
            if (args.Contains("--keep-defaults")) return Defaults.Exist || Defaults.Keep() > 0 ? 0 : 1;
            // The installer hands over the person's choices as  --set name=value ...
            if (args.Contains("--set"))
            {
                foreach (string pair in args.Where(a => a.Contains("=")))
                {
                    Config.SetFromText(pair.Substring(0, pair.IndexOf('=')), pair.Substring(pair.IndexOf('=') + 1));
                }
                return 0;
            }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) Theme.Scale = g.DpiX / 96f;
            ApplyTheme();

            if (args.Contains("--selfcheck")) return Checks.Run();
            int shots = Array.IndexOf(args, "--snapshot");
            if (shots >= 0 && shots + 1 < args.Length)
            {
                // Pictures are drawn at twice the size unless --scale says otherwise (1 shows a screen at 100 %).
                int at = Array.IndexOf(args, "--scale");
                float scale;
                Theme.Scale = at >= 0 && at + 1 < args.Length && float.TryParse(args[at + 1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out scale) ? scale : 2f;
                return Checks.Snapshots(args[shots + 1]);
            }
            if (args.Contains("--uninstall")) return Uninstall();

            bool first;
            using (var only = new Mutex(true, "ClaudeMonitor.OneInstance", out first))
            {
                if (!first)
                {
                    // Already running: ask that copy to show its window.
                    EventWaitHandle running;
                    if (EventWaitHandle.TryOpenExisting(ShowSignal, out running)) { running.Set(); running.Dispose(); }
                    return 0;
                }
                Application.Run(new Tray(args.Contains("--open")));
            }
            return 0;
        }

        /// <summary>The look the person asked for: their own choice, or Windows' when they chose to follow it.</summary>
        static bool WantsDark
        {
            get { string choice = Config.Text("theme"); return choice == "dark" || (choice == "system" && Theme.SystemPrefersDark()); }
        }

        public static void ApplyTheme()
        {
            Theme.Use(WantsDark);
        }

        /// <summary>Removes the program: its task, shortcuts and entry in Windows, then its folder once this process has ended.</summary>
        static int Uninstall()
        {
            if (!Ask.Yes(null, "Remove " + Brand.Name + "?", "This removes the program, its startup task and its shortcuts. Claude and Claude's own files are not touched.", "Remove")) return 1;
            bool keepData = !Ask.Yes(null, "Delete its data too?", "The data folder holds the usage history, the closing reports, the logs and the backups of files you edited.", "Delete the data", "Keep the data");
            EventWaitHandle running;
            if (EventWaitHandle.TryOpenExisting(QuitSignal, out running)) { running.Set(); running.Dispose(); Thread.Sleep(1500); }
            Startup.Set(false);
            Install.Unregister();
            // The folder cannot be deleted while this exe runs from it, so a hidden command waits two seconds and does it.
            string remove = keepData
                ? "del /q \"" + Paths.App + "\\*.*\""
                : "rmdir /s /q \"" + Paths.App + "\"";
            Process.Start(new ProcessStartInfo("cmd.exe", "/c ping -n 3 127.0.0.1 >nul & " + remove) { CreateNoWindow = true, UseShellExecute = false, WorkingDirectory = Path.GetTempPath() });
            return 0;
        }

        /// <summary>The tray icon, its menu, and the workers behind it.</summary>
        internal sealed class Tray : ApplicationContext
        {
            readonly NotifyIcon icon = new NotifyIcon();
            readonly Control ui = new Control();            // gives worker threads a way onto the UI thread
            readonly Icon running, stopped;
            readonly EventWaitHandle show = new EventWaitHandle(false, EventResetMode.AutoReset, ShowSignal),
                                     quit = new EventWaitHandle(false, EventResetMode.AutoReset, QuitSignal);
            MainForm window;
            Version announced;

            public ContextMenuStrip Menu { get { return icon.ContextMenuStrip; } }

            /// <param name="open">Show the main window at once.</param>
            /// <param name="pictureOnly">Build the menu and nothing else: no icon, no workers.</param>
            public Tray(bool open, bool pictureOnly = false)
            {
                icon.ContextMenuStrip = BuildMenu();
                if (pictureOnly) return;
                ui.CreateControl();
                IntPtr force = ui.Handle;
                int size = SystemInformation.SmallIconSize.Width;
                running = Logo.Icon(size); stopped = Logo.Icon(size, true);
                icon.Icon = stopped;
                icon.Text = Brand.Name;
                icon.MouseClick += delegate(object s, MouseEventArgs e) { if (e.Button == MouseButtons.Left) Open(TrayPage()); };
                icon.Visible = true;

                Log.Prune((int)Config.Int("logKeepDays"));
                Log.Write("app", Brand.Name + " " + Brand.Version + " (build " + Brand.Build + ") started");
                Watcher.Changed += delegate { OnUi(Refresh); };
                Watcher.Closed += incident => OnUi(delegate { if (Config.Flag("notify")) icon.ShowBalloonTip(6000, "Claude closed", incident.Title + ".", ToolTipIcon.Info); });
                SystemEvents.SessionEnding += (s, e) => Watcher.SessionEnding = e.Reason == SessionEndReasons.Logoff ? "the user is signing out" : "the PC is shutting down or restarting";
                // Windows was switched between light and dark while the program follows it.
                SystemEvents.UserPreferenceChanged += (s, e) => OnUi(delegate { if (WantsDark != Theme.Dark) Restyle(); });
                SystemEvents.PowerModeChanged += (s, e) => { if (e.Mode == PowerModes.Resume) Watcher.LastResume = DateTime.Now; };
                Usage.Updated += () => OnUi(LimitsChanged);
                LiveUsage.Changed += () => OnUi(LimitsChanged);
                Watcher.Start();
                Usage.Start();
                Updates.Changed += () => OnUi(Announce);
                Updates.Start();
                LiveUsage.Start();
                Connection.Changed += text => OnUi(delegate { Refresh(); if (Config.Flag("notify")) icon.ShowBalloonTip(6000, "Claude's connection", text, ToolTipIcon.Info); });
                Connection.Start();
                RemoteChats.Start();
                if (Config.Text("updateTried") == Updates.Current.ToString())
                {
                    Config.Set("updateTried", "");
                    if (Config.Flag("notify")) icon.ShowBalloonTip(6000, Brand.Name + " was updated", "Version " + Updates.Name(Updates.Current) + " is now running.", ToolTipIcon.Info);
                }

                var signals = new Thread(() =>
                {
                    while (true)
                    {
                        int which = WaitHandle.WaitAny(new WaitHandle[] { show, quit });
                        if (which == 0) OnUi(() => Open<OverviewPage>()); else { OnUi(Quit); return; }
                    }
                }) { IsBackground = true, Name = "signals" };
                signals.Start();
                if (open) Open<OverviewPage>();
            }

            void OnUi(Action action)
            {
                try { if (!ui.IsDisposed) ui.BeginInvoke(action); } catch (InvalidOperationException) { }
            }

            /// <summary>Says once per version that an update is waiting. With automatic updates the installer is already on its way, so nothing is said.</summary>
            void Announce()
            {
                Release found = Updates.Available;
                if (found == null || found.Number.Equals(announced) || Config.Text("updates") == "auto" || !Config.Flag("notify")) return;
                announced = found.Number;
                icon.ShowBalloonTip(8000, Updates.Headline(found), "Open " + Brand.Name + " and choose Settings to install it.", ToolTipIcon.Info);
            }

            void Refresh()
            {
                ClaudeState s = Watcher.State;
                icon.Icon = s.Running ? running : stopped;
                string note = s.Running && Connection.Down ? "Claude has no connection." : s.Note, text = Brand.Name + ": " + note;
                Limits l = Config.Flag("trayUsage") ? Limits.Read() : null;
                if (l != null && l.SevenDay.HasValue) text = Brand.Name + ": week " + l.SevenDay.Value.ToString("0") + "% used. " + note;
                icon.Text = text.Length > 63 ? text.Substring(0, 60) + "..." : text;     // Windows refuses longer tray text
            }

            /// <summary>Fresh limits: the tooltip follows them, and a limit that reached the chosen level is said once per window.</summary>
            void LimitsChanged()
            {
                Refresh();
                if (!Config.Flag("limitWarn")) return;
                Limits l = Limits.Read();
                Warn("session", l.FiveHour, l.FiveHourResets);
                Warn("week", l.SevenDay, l.SevenDayResets);
            }

            void Warn(string which, double? used, DateTime? resets)
            {
                long at = Config.Int("limitWarnAt");
                if (!used.HasValue || used.Value < at) return;
                // One warning per limit window: the window is known by when it resets, or failing that by the day.
                string window = which + "@" + (resets.HasValue ? resets.Value.ToString("yyyyMMddHH") : DateTime.Today.ToString("yyyyMMdd"));
                string warned = Config.Text("limitWarned");
                if (("|" + warned + "|").Contains("|" + window + "|")) return;
                Config.Set("limitWarned", string.Join("|", warned.Split('|').Where(w => w.Length > 0 && !w.StartsWith(which + "@")).Concat(new[] { window })));
                string when = resets.HasValue ? " It resets " + Clock.Short(resets.Value) + "." : "";
                icon.ShowBalloonTip(8000, (which == "week" ? "Weekly limit " : "Session limit ") + used.Value.ToString("0") + "% used", "You asked to be told at " + at + "%." + when, ToolTipIcon.Warning);
                Log.Write("limits", which + " limit at " + used.Value.ToString("0") + "%, warned");
            }

            /// <summary>The page a click on the tray icon opens, as chosen in Options.</summary>
            static Type TrayPage()
            {
                switch (Config.Text("trayOpens"))
                {
                    case "usage": return typeof(UsagePage);
                    case "efficiency": return typeof(EfficiencyPage);
                    case "settings": return typeof(SettingsPage);
                    default: return typeof(OverviewPage);
                }
            }

            void Open<T>() where T : Page { Open(typeof(T)); }

            void Open(Type page)
            {
                if (window == null || window.IsDisposed)
                {
                    window = new MainForm();
                    window.Restyle += () => OnUi(Restyle);
                    window.Show();
                }
                if (window.WindowState == FormWindowState.Minimized) window.WindowState = FormWindowState.Normal;
                window.Activate();
                window.Show(page);
            }

            /// <summary>
            /// The look changed, by the person's choice or because Windows changed and the program follows it. Every open
            /// window is repainted where it stands, with its page, scroll position and unsaved text untouched; only the tray
            /// menu, which is not on screen, is built again.
            /// </summary>
            void Restyle()
            {
                Theme.Use(WantsDark, Application.OpenForms.Cast<Form>().ToList());
                ContextMenuStrip old = icon.ContextMenuStrip;
                icon.ContextMenuStrip = BuildMenu();
                old.Dispose();
            }

            ContextMenuStrip BuildMenu()
            {
                var menu = new ContextMenuStrip { Font = Theme.Body(), ShowImageMargin = false, ShowCheckMargin = true, Renderer = new ToolStripProfessionalRenderer(new MenuColours()) };
                menu.BackColor = Theme.Field; menu.ForeColor = Theme.Text;
                var open = menu.Items.Add("Open " + Brand.Name, null, delegate { Open<OverviewPage>(); });
                open.Font = Theme.Body(13f, FontStyle.Bold);
                menu.Items.Add("Usage", null, delegate { Open<UsagePage>(); });
                menu.Items.Add("Efficiency", null, delegate { Open<EfficiencyPage>(); });
                menu.Items.Add("Scripts", null, delegate { Open<SettingsPage>(); });
                menu.Items.Add("Why Claude closed", null, delegate { Open<ClosingsPage>(); });
                menu.Items.Add(new ToolStripSeparator());
                var pause = (ToolStripMenuItem)menu.Items.Add("Pause reopening for 1 hour", null, delegate
                {
                    Config.Set("pausedUntil", Config.Paused ? "" : DateTime.Now.AddHours(1).ToString("s"));
                    Watcher.CheckNow();
                });
                var startup = (ToolStripMenuItem)menu.Items.Add("Start with Windows", null, delegate(object s, EventArgs e)
                {
                    bool want = !((ToolStripMenuItem)s).Checked;
                    ThreadPool.QueueUserWorkItem(delegate { Startup.Set(want); });
                });
                menu.Items.Add(new ToolStripSeparator());
                var update = menu.Items.Add("Check for updates", null, delegate { Open<OptionsPage>(); if (Updates.Available == null) Updates.CheckNow(); });
                menu.Items.Add("Support " + Brand.Name, null, delegate { using (var w = new DonateForm()) w.ShowDialog(); });
                menu.Items.Add("Quit", null, delegate { Quit(); });
                menu.Opening += delegate
                {
                    pause.Checked = Config.Paused;
                    Release found = Updates.Available;
                    update.Text = found == null ? "Check for updates" : Updates.Headline(found);
                    update.ForeColor = found == null ? Theme.Text : Theme.Good;
                    ThreadPool.QueueUserWorkItem(delegate { bool on = Startup.Enabled; OnUi(() => startup.Checked = on); });
                };
                return menu;
            }

            void Quit()
            {
                Log.Write("app", "quit");
                Watcher.Stop(); Usage.Stop(); Updates.Stop(); LiveUsage.Stop(); Connection.Stop(); RemoteChats.Stop();
                icon.Visible = false;
                icon.Dispose();
                ExitThread();
            }
        }

        /// <summary>The tray menu in the program's colours.</summary>
        public sealed class MenuColours : ProfessionalColorTable
        {
            public override Color MenuItemSelected { get { return Theme.Mix(Theme.Field, Theme.Accent, 0.22f); } }
            public override Color MenuItemBorder { get { return Theme.Mix(Theme.Field, Theme.Accent, 0.22f); } }
            public override Color MenuBorder { get { return Theme.Line; } }
            public override Color ToolStripDropDownBackground { get { return Theme.Field; } }
            public override Color ImageMarginGradientBegin { get { return Theme.Field; } }
            public override Color ImageMarginGradientMiddle { get { return Theme.Field; } }
            public override Color ImageMarginGradientEnd { get { return Theme.Field; } }
            public override Color SeparatorDark { get { return Theme.Line; } }
            public override Color SeparatorLight { get { return Theme.Field; } }
            public override Color CheckBackground { get { return Theme.Mix(Theme.Field, Theme.Accent, 0.35f); } }
            public override Color CheckSelectedBackground { get { return Theme.Mix(Theme.Field, Theme.Accent, 0.35f); } }
            public override Color CheckPressedBackground { get { return Theme.Mix(Theme.Field, Theme.Accent, 0.35f); } }
        }
    }
}
