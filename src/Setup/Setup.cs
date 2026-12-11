using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;

namespace ClaudeMonitor
{
    /// <summary>What the person chose in the wizard, or the defaults for a silent install.</summary>
    sealed class Choices
    {
        public string Folder = Install.Existing() ?? Install.DefaultFolder;
        public bool Startup = true, StartMenu = true, Desktop = false, Reopen = true, OpenWhenDone = true, KeepDefaults = true;
        public int CheckSeconds = 20;
        public bool UseDesktop = ClaudeFound.Desktop() || ClaudeFound.CodeExe() == null, UseCode = ClaudeFound.CodeExe() != null;
        public string Palette;      // light or dark once the person has picked one; null leaves the program following Windows
        public string Updates;      // auto or notify; null leaves what an earlier installation had
        public bool Update;         // started by the program to replace itself: the person's options, shortcuts and startup stay as they are

        /// <summary>Whether the installation already in the folder installs its updates by itself.</summary>
        public bool AutomaticNow
        {
            get
            {
                string config = Path.Combine(Folder, "data", "config.json");
                return File.Exists(config) && System.Text.RegularExpressions.Regex.IsMatch(File.ReadAllText(config), "\"updates\"\\s*:\\s*\"auto\"");
            }
        }
    }

    static class Installer
    {
        static byte[] Payload()
        {
            using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("payload"))
            using (var m = new MemoryStream()) { s.CopyTo(m); return m.ToArray(); }
        }

        public static long PayloadKb { get { return Payload().Length / 1024; } }

        static int Run(string file, string arguments, int waitMs = 20000)
        {
            using (var p = Process.Start(new ProcessStartInfo(file, arguments) { UseShellExecute = false, CreateNoWindow = true }))
                return p.WaitForExit(waitMs) ? p.ExitCode : -1;
        }

        /// <summary>Waits up to eight seconds for the running program to offer one of its signals, and optionally raises it.</summary>
        static bool Answers(string signal, bool raise)
        {
            for (int i = 0; i < 20; i++)
            {
                EventWaitHandle found;
                if (EventWaitHandle.TryOpenExisting(signal, out found))
                {
                    if (raise) found.Set();
                    found.Dispose();
                    return true;
                }
                Thread.Sleep(400);
            }
            return false;
        }

        /// <summary>Does the installation. <paramref name="say"/> receives one line per step. Throws with a plain message when a step fails.</summary>
        public static void Do(Choices c, Action<string> say)
        {
            string exe = Path.Combine(c.Folder, Install.ExeName);

            say("Closing a running copy, if there is one...");
            EventWaitHandle running;
            if (EventWaitHandle.TryOpenExisting("ClaudeMonitor.Quit", out running)) { running.Set(); running.Dispose(); Thread.Sleep(1800); }

            say("Copying the program...");
            Directory.CreateDirectory(c.Folder);
            byte[] payload = Payload();
            for (int attempt = 0; ; attempt++)
            {
                try { File.WriteAllBytes(exe, payload); break; }
                catch (IOException) when (attempt < 5) { Thread.Sleep(700); }     // the old copy may need a moment to let go of its file
            }

            if (!c.Update)
            {
                say("Saving your choices...");
                Run(exe, "--set reopenClaude=" + (c.Reopen ? "true" : "false") + " checkSeconds=" + c.CheckSeconds +
                         (c.Palette == null ? "" : " theme=" + c.Palette) + (c.Updates == null ? "" : " updates=" + c.Updates) +
                         " claudeApps=" + (c.UseDesktop && c.UseCode ? "both" : c.UseDesktop ? "desktop" : c.UseCode ? "code" : "none"));
                if (c.KeepDefaults)
                {
                    say("Keeping a copy of your Claude settings as your defaults...");
                    Run(exe, "--keep-defaults");
                }
            }

            say("Creating shortcuts...");
            if (c.StartMenu) Install.Shortcut(Install.StartMenuLink, exe, "--open"); else File.Delete(Install.StartMenuLink);
            if (c.Desktop) Install.Shortcut(Install.DesktopLink, exe, "--open"); else File.Delete(Install.DesktopLink);
            Install.Register(c.Folder, payload.Length / 1024);

            if (!c.Update)
            {
                say(c.Startup ? "Setting it to start with Windows..." : "Leaving Windows startup alone...");
                if (Run(exe, "--startup " + (c.Startup ? "on" : "off")) != 0 && c.Startup)
                    throw new InvalidOperationException("Windows did not accept the startup task. The program is installed; switch startup on later from its Settings page.");
            }

            say("Starting " + Brand.Name + "...");
            // Through its task, or through Explorer: either way the program belongs to Windows, not to this installer.
            // The task is tried first whenever it may exist; if the program is not up a few seconds later, Explorer starts it.
            if (!((c.Startup || c.Update) && Run("schtasks.exe", "/Run /TN \"" + Brand.TaskName + "\"") == 0 && Answers("ClaudeMonitor.Show", false)))
                Process.Start(new ProcessStartInfo("explorer.exe", "\"" + exe + "\"") { UseShellExecute = false }).Dispose();
            if (c.OpenWhenDone) Answers("ClaudeMonitor.Show", true);
            say("Done.");
        }
    }

    /// <summary>The installer: five pages in the program's own look.</summary>
    sealed class Wizard : Form
    {
        const int W = 680, H = 470, Band = 190, X = Band + 30, CW = W - Band - 60;
        static readonly string[] Steps = { "Welcome", "Where", "Options", "Claude Code", "Support", "Install" };

        readonly Choices choices = new Choices();
        readonly Panel[] pages = new Panel[6];
        Panel band;
        Btn back, next, cancel;
        ThemeSwitch palette;
        TextBox folder, seconds, log;
        Toggle startup, startMenu, desktop, reopen, open, keep, automatic, useDesktop, useCode;
        Label doneTitle;
        int step;
        bool finished;

        public Wizard()
        {
            Theme.Window(this, Brand.Name + " Setup", W, H);
            Build();
            Shown += delegate { next.Focus(); };
        }

        /// <summary>Creates every control in the palette in use. Called again when the person flips the Light / Dark switch.</summary>
        void Build()
        {
            SuspendLayout();
            while (Controls.Count > 0) Controls[0].Dispose();
            BackColor = Theme.Back; ForeColor = Theme.Text;
            if (IsHandleCreated) Theme.TitleBar(this);

            band = new Panel { Bounds = new Rectangle(0, 0, Theme.S(Band), Theme.S(H)), BackColor = Theme.Panel };
            band.Paint += PaintBand;
            palette = new ThemeSwitch { Location = new Point(Theme.S(24), Theme.S(150)) };
            // Deferred to the next message: the switch that was clicked is itself thrown away by the rebuild.
            palette.Picked += dark => BeginInvoke((MethodInvoker)delegate { choices.Palette = dark ? "dark" : "light"; Recolour(dark); next.Focus(); });
            band.Controls.Add(palette);
            Controls.Add(band);

            for (int i = 0; i < pages.Length; i++)
            {
                pages[i] = new Panel { Bounds = new Rectangle(Theme.S(Band), 0, Theme.S(W - Band), Theme.S(H - 64)), BackColor = Theme.Back, Visible = false };
                Controls.Add(pages[i]);
            }
            BuildWelcome(pages[0]); BuildWhere(pages[1]); BuildOptions(pages[2]); BuildCode(pages[3]); BuildSupport(pages[4]); BuildInstall(pages[5]);

            cancel = Ui.Button(this, "Cancel", Band + 30, H - 50, 96, 34, delegate { Close(); });
            back = Ui.Button(this, "Back", W - 30 - 120 - 10 - 96, H - 50, 96, 34, delegate { Go(step - 1); });
            next = Ui.Button(this, "Next", W - 30 - 120, H - 50, 120, 34, delegate { Next(); }, true);
            ResumeLayout();
            Go(step);
        }

        /// <summary>Copies what is on the pages into the choices, so a rebuild shows the same answers.</summary>
        void Keep()
        {
            int every;
            choices.Folder = folder.Text.Trim();
            choices.UseDesktop = useDesktop.On; choices.UseCode = useCode.On;
            if (int.TryParse(seconds.Text, out every)) choices.CheckSeconds = every;
            choices.Startup = startup.On; choices.Reopen = reopen.On; choices.KeepDefaults = keep.On;
            choices.StartMenu = startMenu.On; choices.Desktop = desktop.On; choices.OpenWhenDone = open.On;
            choices.Updates = automatic.On ? "auto" : "notify";
        }

        static Label Title(Control page, string text, string about)
        {
            Ui.Label(page, text, 30, 26, CW, 36, Theme.Head(24f));
            return Ui.Label(page, about, 30, 66, CW, 44, null, Theme.Muted);
        }

        void BuildWelcome(Panel p)
        {
            Ui.Label(p, (Brand.Name + "  " + Brand.Version).ToUpperInvariant(), 30, 22, CW, 18, Theme.Body(10.5f, FontStyle.Bold), Theme.Accent);
            Ui.Label(p, "See where your Claude usage goes, and make every token count.", 30, 42, CW, 64, Theme.Head(22f));

            var preview = new Panel { Bounds = new Rectangle(Theme.S(30), Theme.S(114), Theme.S(CW), Theme.S(86)), BackColor = Theme.Back };
            preview.Paint += PaintPreview;
            p.Controls.Add(preview);

            string[,] points =
            {
                { "Live usage", "Session, weekly and per-model limits, every 2 minutes." },
                { "Efficiency score", "How your setup compares with Claude's defaults." },
                { "Shape how Claude works", "Edit its settings and rules, every option explained." },
            };
            for (int i = 0; i < 3; i++)
            {
                int y = 214 + i * 46, kind = i;
                var icon = new Panel { Bounds = new Rectangle(Theme.S(30), Theme.S(y + 2), Theme.S(32), Theme.S(32)), BackColor = Theme.Back };
                icon.Paint += delegate(object s, PaintEventArgs e) { PaintIcon(e.Graphics, icon.ClientRectangle, kind); };
                p.Controls.Add(icon);
                Ui.Label(p, points[i, 0], 74, y, CW - 44, 20, Theme.Body(13f, FontStyle.Bold));
                Ui.Label(p, points[i, 1], 74, y + 19, CW - 44, 20, Theme.Body(12f), Theme.Muted);
            }
            Ui.Label(p, "An independent tool by " + Brand.Author + ", not made by Anthropic.", 30, 360, CW, 20, Theme.Body(11.5f), Theme.Muted);
        }

        /// <summary>A small example of what the program shows: three figures with their bars, in a card.</summary>
        static void PaintPreview(object sender, PaintEventArgs e)
        {
            var g = e.Graphics;
            var box = ((Control)sender).ClientRectangle;
            Theme.Smooth(g);
            using (var path = Theme.Round(new RectangleF(0.5f, 0.5f, box.Width - 1, box.Height - 1), Theme.S(10f)))
            {
                using (var b = new SolidBrush(Theme.Panel)) g.FillPath(b, path);
                using (var pen = new Pen(Theme.Line)) g.DrawPath(pen, path);
            }
            string[] names = { "Session", "Week, all models", "Efficiency" };
            int[] values = { 18, 62, 79 };
            int pad = Theme.S(16), column = (box.Width - pad * 2) / 3;
            for (int i = 0; i < 3; i++)
            {
                int x = pad + i * column, w = column - Theme.S(18);
                TextRenderer.DrawText(g, names[i], Theme.Body(11f), new Rectangle(x, Theme.S(10), w, Theme.S(18)), Theme.Muted, TextFormatFlags.Left | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
                TextRenderer.DrawText(g, values[i] + (i < 2 ? "%" : ""), Theme.Body(21f, FontStyle.Bold), new Rectangle(x - Theme.S(2), Theme.S(28), w, Theme.S(30)), i == 2 ? Theme.Good : Theme.Text, TextFormatFlags.Left | TextFormatFlags.NoPrefix);
                var track = new RectangleF(x, Theme.S(64), w, Theme.S(6));
                using (var b = new SolidBrush(Theme.Line)) using (var path = Theme.Round(track, track.Height / 2)) g.FillPath(b, path);
                var fill = new RectangleF(track.X, track.Y, track.Width * values[i] / 100f, track.Height);
                using (var b = new SolidBrush(i == 2 ? Theme.Good : Theme.Accent)) using (var path = Theme.Round(fill, fill.Height / 2)) g.FillPath(b, path);
            }
            TextRenderer.DrawText(g, "EXAMPLE", Theme.Body(8.5f, FontStyle.Bold), new Rectangle(0, Theme.S(5), box.Width - Theme.S(10), Theme.S(14)), Theme.Muted, TextFormatFlags.Right | TextFormatFlags.NoPrefix);
        }

        /// <summary>The marks beside the three points: a gauge, bars, and sliders, cream on a coral tile.</summary>
        static void PaintIcon(Graphics g, Rectangle r, int kind)
        {
            Theme.Smooth(g);
            using (var path = Theme.Round(new RectangleF(0, 0, r.Width - 1, r.Height - 1), Theme.S(8f)))
            using (var b = new SolidBrush(Theme.Accent)) g.FillPath(b, path);
            float cx = r.Width / 2f, cy = r.Height / 2f, u = Theme.S(1f);
            using (var pen = new Pen(Theme.OnAccent, 2.2f * u) { StartCap = System.Drawing.Drawing2D.LineCap.Round, EndCap = System.Drawing.Drawing2D.LineCap.Round })
            using (var dot = new SolidBrush(Theme.OnAccent))
            {
                if (kind == 0)          // bars rising
                    for (int i = 0; i < 3; i++) { float x = cx - 7 * u + i * 7 * u, top = cy + 6 * u - (i + 1) * 4 * u; g.DrawLine(pen, x, cy + 7 * u, x, top); }
                else if (kind == 1)     // a gauge with its needle
                {
                    g.DrawArc(pen, cx - 9 * u, cy - 6 * u, 18 * u, 18 * u, 180, 180);
                    g.DrawLine(pen, cx, cy + 3 * u, cx + 5 * u, cy - 3 * u);
                    g.FillEllipse(dot, cx - 2 * u, cy + 1 * u, 4 * u, 4 * u);
                }
                else                    // two sliders
                    for (int i = 0; i < 2; i++)
                    {
                        float y = cy - 4 * u + i * 8 * u, knob = i == 0 ? cx + 3 * u : cx - 4 * u;
                        g.DrawLine(pen, cx - 9 * u, y, cx + 9 * u, y);
                        g.FillEllipse(dot, knob - 3 * u, y - 3 * u, 6 * u, 6 * u);
                    }
            }
        }

        void BuildWhere(Panel p)
        {
            Title(p, "Where to install", "The program is one small file. Its data (history, reports, logs) is kept in a folder beside it.");
            Ui.Label(p, "Folder", 30, 128, 200, 22, Theme.Body(13f, FontStyle.Bold));
            folder = Ui.Field(p, 30, 154, CW - 110, 28);
            folder.Text = choices.Folder;
            Ui.Button(p, "Browse...", 30 + CW - 100, 153, 100, 30, delegate
            {
                using (var pick = new FolderBrowserDialog { Description = "Choose the folder for " + Brand.Name, SelectedPath = Directory.Exists(folder.Text) ? folder.Text : "" })
                    if (pick.ShowDialog(this) == DialogResult.OK)
                        folder.Text = Path.GetFileName(pick.SelectedPath).Equals(Brand.Name, StringComparison.OrdinalIgnoreCase) ? pick.SelectedPath : Path.Combine(pick.SelectedPath, Brand.Name);
            });
            Ui.Label(p, "Space needed: about " + Math.Max(1, Installer.PayloadKb / 1024.0).ToString("0.#") + " MB.  Needs .NET Framework 4.8, which Windows 10 and 11 already have.", 30, 196, CW, 40, Theme.Body(12f), Theme.Muted);
            if (Install.Existing() != null)
                Ui.Label(p, "An earlier installation was found in this folder. It will be updated; your data and options are kept.", 30, 238, CW, 40, null, Theme.Text);
            Ui.Label(p, "Which Claude do you use?", 30, 290, CW, 22, Theme.Body(13f, FontStyle.Bold));
            useDesktop = Ui.Check(p, "Claude desktop app" + (ClaudeFound.Desktop() ? "  (found)" : ""), 30, 318, CW, choices.UseDesktop);
            useCode = Ui.Check(p, "Claude Code (terminal)" + (ClaudeFound.CodeExe() != null ? "  (found)" : ""), 30, 350, CW, choices.UseCode);
        }

        void BuildOptions(Panel p)
        {
            Title(p, "Options", "All of these can be changed later on the program's Settings page.");
            startup = Ui.Check(p, "Start " + Brand.Name + " with Windows", 30, 116, CW, choices.Startup);
            reopen = Ui.Check(p, "Reopen Claude when it closes", 30, 148, CW, choices.Reopen);
            Ui.Label(p, "Look for Claude every", 59, 182, 150, 24);
            seconds = Ui.Field(p, 210, 180, 56, 26);
            seconds.Text = choices.CheckSeconds.ToString(); seconds.TextAlign = HorizontalAlignment.Center;
            Ui.Label(p, "seconds", 274, 182, 100, 24);
            keep = Ui.Check(p, "Keep a copy of my Claude settings as they are now (my defaults)", 30, 216, CW, choices.KeepDefaults);
            automatic = Ui.Check(p, "Install updates automatically (looks at GitHub every hour)", 30, 248, CW, choices.Updates == null ? choices.AutomaticNow : choices.Updates == "auto");
            startMenu = Ui.Check(p, "Add a Start menu shortcut", 30, 290, CW, choices.StartMenu);
            desktop = Ui.Check(p, "Add a desktop shortcut", 30, 322, CW, choices.Desktop);
            open = Ui.Check(p, "Open " + Brand.Name + " when setup finishes", 30, 354, CW, choices.OpenWhenDone);
        }

        /// <summary>Why Claude Code matters for the usage figures, whether it is here, and where to get it.</summary>
        void BuildCode(Panel p)
        {
            Title(p, "Claude Code for live usage", "Needed to show your usage as it happens. Install it and sign in before or after this setup: the order makes no difference.");
            Ui.Label(p, "The Claude desktop app on its own is not enough. It saves your usage figures only now and then, only after its tray menu has been opened, and never Fable's own figure.", 30, 118, CW, 62);
            Ui.Label(p, "Claude Code, the terminal Claude, gives " + Brand.Name + " your session, weekly and Fable figures every 2 minutes once it is signed in. You sign in to it yourself, in its own screens; " + Brand.Name + " never signs in for you.", 30, 186, CW, 82);
            bool found = ClaudeFound.CodeExe() != null;
            var dot = new Panel { Bounds = new Rectangle(Theme.S(31), Theme.S(285), Theme.S(10), Theme.S(10)), BackColor = Theme.Back };
            dot.Paint += delegate(object s, PaintEventArgs e) { Theme.Smooth(e.Graphics); using (var b = new SolidBrush(found ? Theme.Good : Theme.Warn)) e.Graphics.FillEllipse(b, 0, 0, dot.Width - 1, dot.Height - 1); };
            p.Controls.Add(dot);
            Ui.Label(p, found ? "Claude Code is detected on this PC. Sign in to it once, if you have not already." : "Claude Code was not found on this PC.", 50, 278, CW - 20, 44, Theme.Body(13f, FontStyle.Bold));
            Ui.Button(p, "Get Claude Code", 30, 332, 170, 34, delegate { Ui.Open(Brand.ClaudeCodeSetup); }, !found);
            Ui.Label(p, "Opens Anthropic's install page in your browser.", 212, 332, CW - 182, 36, Theme.Body(12f), Theme.Muted);
        }

        void BuildSupport(Panel p)
        {
            Title(p, "Support the project", Brand.Name + " is free, with no ads and no tracking. If you would like to give something, these open in your browser. If not, press Next.");
            Ui.DonateRow(p, 30, 138, CW);
            Ui.Label(p, "Giving is optional and changes nothing about what the program does.", 30, 204, CW, 22, Theme.Body(12f), Theme.Muted);
        }

        void BuildInstall(Panel p)
        {
            doneTitle = Title(p, "Ready to install", "Press Install to begin.");
            log = Ui.Field(p, 30, 124, CW, 230, true);
            log.ReadOnly = true; log.Font = Theme.Body(12.5f); log.TabStop = false;
        }

        void Go(int to)
        {
            if (to < 0 || to >= pages.Length) return;
            pages[step].Visible = false;
            step = to;
            pages[step].Visible = true;
            back.Visible = step > 0 && !finished;
            next.Text = finished ? "Finish" : step == 5 ? "Install" : "Next";
            if (step == 5 && !finished)
                log.Text = "Folder:  " + choices.Folder + "\r\n" + (choices.Startup ? "Starts with Windows.\r\n" : "Does not start with Windows.\r\n") +
                           (choices.Reopen ? "Reopens Claude when it closes, checking every " + choices.CheckSeconds + " seconds.\r\n" : "Does not reopen Claude.\r\n") +
                           "Reads usage from " + (choices.UseDesktop && choices.UseCode ? "the desktop app and Claude Code" : choices.UseDesktop ? "the desktop app" : choices.UseCode ? "Claude Code" : "neither Claude") + ".\r\n" +
                           (choices.Updates == "auto" ? "Updates are installed automatically.\r\n" : "Tells you when an update is available.\r\n") +
                           "Shortcuts:  " + (choices.StartMenu ? "Start menu" : "") + (choices.StartMenu && choices.Desktop ? ", " : "") + (choices.Desktop ? "desktop" : "") + (!choices.StartMenu && !choices.Desktop ? "none" : "") + "\r\n";
            band.Invalidate();
        }

        void Next()
        {
            if (finished) { Close(); return; }
            if (step == 1)
            {
                Keep();
                try { choices.Folder = Path.GetFullPath(folder.Text.Trim()); }
                catch (Exception e) when (e is ArgumentException || e is NotSupportedException || e is PathTooLongException) { Ask.Tell(this, "That folder name will not work", e.Message); return; }
            }
            if (step == 2)
            {
                int every;
                if (!int.TryParse(seconds.Text, out every) || every < 5 || every > 3600) { Ask.Tell(this, "Check the interval", "Enter a whole number of seconds from 5 to 3600."); return; }
                Keep();
            }
            if (step < 5) { Go(step + 1); return; }

            next.Enabled = back.Enabled = cancel.Enabled = false;
            palette.Visible = false;        // the pages are not rebuilt once the work has begun
            doneTitle.Text = "Installing...";
            log.Text = "";
            var worker = new Thread(() =>
            {
                string error = null;
                try { Installer.Do(choices, line => BeginInvoke((MethodInvoker)delegate { log.AppendText(line + "\r\n"); })); }
                catch (Exception e) { error = e.Message; }
                BeginInvoke((MethodInvoker)delegate { Finished(error); });
            }) { IsBackground = true, Name = "install" };
            worker.SetApartmentState(ApartmentState.STA);       // the shortcut writer is a COM object
            worker.Start();
        }

        void Finished(string error)
        {
            finished = true;
            foreach (Control c in pages[5].Controls)
                if (c is Label && c != doneTitle) c.Text = error == null ? "Look for its icon near the clock. A click opens it." : "Setup stopped at the step shown last.";
            doneTitle.Text = error == null ? Brand.Name + " is installed" : "Something went wrong";
            if (error != null) log.AppendText("\r\n" + error + "\r\n");
            next.Enabled = true; cancel.Visible = false;
            Go(5);
        }

        void PaintBand(object sender, PaintEventArgs e)
        {
            var g = e.Graphics;
            Theme.Smooth(g);
            Logo.Draw(g, new RectangleF(Theme.S(24), Theme.S(28), Theme.S(52), Theme.S(52)));
            TextRenderer.DrawText(g, "Claude", Theme.Head(21f), new Point(Theme.S(22), Theme.S(90)), Theme.Text, TextFormatFlags.NoPrefix);
            TextRenderer.DrawText(g, "Monitor", Theme.Body(14f), new Point(Theme.S(24), Theme.S(118)), Theme.Muted, TextFormatFlags.NoPrefix);
            for (int i = 0; i < Steps.Length; i++)
            {
                int y = Theme.S(204 + i * 34);
                bool now = i == step, past = i < step || finished;
                float d = Theme.S(10f);
                var dot = new RectangleF(Theme.S(26), y + Theme.S(5), d, d);
                if (now || past) using (var b = new SolidBrush(now && !finished ? Theme.Accent : Theme.Good)) g.FillEllipse(b, dot);
                else using (var pen = new Pen(Theme.Muted, Theme.S(1.4f))) g.DrawEllipse(pen, dot);
                TextRenderer.DrawText(g, Steps[i], Theme.Body(13f, now ? FontStyle.Bold : FontStyle.Regular), new Point(Theme.S(46), y), now ? Theme.Text : Theme.Muted, TextFormatFlags.NoPrefix);
            }
            TextRenderer.DrawText(g, "Version " + Brand.Version, Theme.Body(11.5f), new Point(Theme.S(24), Theme.S(H - 36)), Theme.Muted, TextFormatFlags.NoPrefix);
            using (var pen = new Pen(Theme.Line)) g.DrawLine(pen, band.Width - 1, 0, band.Width - 1, band.Height);
        }

        /// <summary>Switches the palette and builds the pages again with the answers given so far.</summary>
        void Recolour(bool dark) { Keep(); Theme.Use(dark); Build(); }

        /// <summary>Draws each page to a PNG at twice normal size, without installing anything.</summary>
        public static void Snapshots(string folderPath)
        {
            Directory.CreateDirectory(folderPath);
            using (var w = new Wizard())
            {
                w.folder.Text = @"C:\Users\You\" + Brand.Name;
                w.choices.Folder = w.folder.Text;
                w.StartPosition = FormStartPosition.Manual;
                w.Location = Ui.Away;
                w.ShowInTaskbar = false;
                w.Show();
                for (int i = 0; i < 6; i++)
                {
                    w.Go(i);
                    for (int k = 0; k < 12; k++) { Application.DoEvents(); Thread.Sleep(20); }
                    Ui.Shot(w, Path.Combine(folderPath, "setup-" + (i + 1) + "-" + Steps[i].ToLowerInvariant().Replace(" ", "-") + ".png"));
                }
                // The same window after the Light / Dark switch is flipped.
                w.Recolour(true);
                w.Go(2);
                for (int k = 0; k < 12; k++) { Application.DoEvents(); Thread.Sleep(20); }
                Ui.Shot(w, Path.Combine(folderPath, "setup-3-options-dark.png"));
                w.Go(0);
                for (int k = 0; k < 12; k++) { Application.DoEvents(); Thread.Sleep(20); }
                Ui.Shot(w, Path.Combine(folderPath, "setup-1-welcome-dark.png"));
                w.Recolour(false);
                w.Go(5);
                w.log.Text = "Closing a running copy, if there is one...\r\nCopying the program...\r\nSaving your choices...\r\nKeeping a copy of your Claude settings as your defaults...\r\nCreating shortcuts...\r\nSetting it to start with Windows...\r\nStarting " + Brand.Name + "...\r\nDone.\r\n";
                w.Finished(null);
                for (int k = 0; k < 12; k++) { Application.DoEvents(); Thread.Sleep(20); }
                Ui.Shot(w, Path.Combine(folderPath, "setup-7-done.png"));
            }
        }
    }

    static class SetupProgram
    {
        /// <summary>
        /// With no arguments the wizard opens. For unattended use:
        ///   /silent  [/dir "folder"]  [/nostartup]  [/desktop]  [/noopen]  [/light or /dark]  [/autoupdate]
        ///   /silent /update  [/noopen]     what the program runs to replace itself with a newer version
        /// </summary>
        [STAThread]
        static int Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) Theme.Scale = g.DpiX / 96f;
            Theme.Use(Theme.SystemPrefersDark());

            int shots = Array.IndexOf(args, "--snapshot");
            if (shots >= 0 && shots + 1 < args.Length) { Theme.Scale = 2f; Theme.Use(false); Wizard.Snapshots(args[shots + 1]); return 0; }

            var flags = new HashSet<string>(args.Select(a => a.ToLowerInvariant()));
            if (flags.Contains("/silent"))
            {
                var c = new Choices
                {
                    Startup = !flags.Contains("/nostartup"), Desktop = flags.Contains("/desktop"), OpenWhenDone = !flags.Contains("/noopen"),
                    Palette = flags.Contains("/dark") ? "dark" : flags.Contains("/light") ? "light" : null,
                    Updates = flags.Contains("/autoupdate") ? "auto" : null, Update = flags.Contains("/update"),
                };
                if (c.Update) { c.StartMenu = File.Exists(Install.StartMenuLink); c.Desktop = File.Exists(Install.DesktopLink); }
                int dir = Array.FindIndex(args, a => a.Equals("/dir", StringComparison.OrdinalIgnoreCase));
                if (dir >= 0 && dir + 1 < args.Length) c.Folder = Path.GetFullPath(args[dir + 1]);
                try { Installer.Do(c, delegate { }); return 0; }
                catch (Exception e) { File.WriteAllText(Path.Combine(Path.GetTempPath(), "ClaudeMonitorSetup.log"), e.ToString()); return 1; }
            }
            Application.Run(new Wizard());
            return 0;
        }
    }
}
