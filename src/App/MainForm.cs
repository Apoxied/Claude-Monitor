using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace ClaudeMonitor
{
    /// <summary>One screen of the main window. A page builds itself once and reloads its numbers when asked.</summary>
    abstract class Page : Panel
    {
        public const int Left0 = 28, Wide = 754, Top0 = 92;
        protected readonly MainForm Main;
        protected readonly Label About;
        public readonly string Title;

        protected Page(MainForm main, string title, string about)
        {
            Main = main; Title = title;
            Bounds = new Rectangle(Theme.S(MainForm.NavWidth), 0, Theme.S(MainForm.Width0 - MainForm.NavWidth), Theme.S(MainForm.Height0));
            BackColor = Theme.Back;
            Ui.Label(this, title, Left0, 20, 260, 38, Theme.Head(25f));
            About = Ui.Label(this, about, Left0, 60, Wide, 22, null, Theme.Muted);
        }

        /// <summary>Fetches fresh numbers on a worker thread and shows them.</summary>
        public abstract void Reload();

        /// <summary>Runs a job off the UI thread and hands its result back to it. Nothing happens if the window has closed meanwhile.</summary>
        protected void Work<T>(Func<T> job, Action<T> show)
        {
            ThreadPool.QueueUserWorkItem(delegate
            {
                T result;
                try { result = job(); }
                catch (Exception e) { Log.Write("ui", Title + ": " + e.GetType().Name + ": " + e.Message); return; }
                if (IsDisposed || !IsHandleCreated) return;
                try { BeginInvoke((MethodInvoker)delegate { if (!IsDisposed) show(result); }); }
                catch (InvalidOperationException) { }
            });
        }
    }

    /// <summary>The main window: a column of page names on the left, the chosen page on the right.</summary>
    sealed class MainForm : Form
    {
        public const int Width0 = 1000, Height0 = 720, NavWidth = 190;

        readonly List<Page> pages = new List<Page>();
        readonly List<NavItem> items = new List<NavItem>();

        /// <summary>A line of the page list: a page, or Support, which opens the window with the ways to give.</summary>
        sealed class NavItem { public string Title; public Page Page; public bool Gear; }
        readonly Panel nav;
        readonly System.Windows.Forms.Timer clock = new System.Windows.Forms.Timer { Interval = 30000 };
        Page current;
        int hot = -1;
        readonly ThemeSwitch palette;

        public SettingsPage Settings { get; private set; }

        /// <summary>Raised when the person picks the other palette. Whoever owns the window repaints the open windows in it.</summary>
        public event Action Restyle;

        /// <summary>Saves a palette choice (system, light or dark); every open window is repainted in it where it stands.</summary>
        public void ChoosePalette(string choice)
        {
            Config.Set("theme", choice);
            if (Restyle != null) Restyle();
        }

        public MainForm()
        {
            Theme.Window(this, Brand.Name, Width0, Height0);
            MinimizeBox = true;

            nav = new Panel { Bounds = new Rectangle(0, 0, Theme.S(NavWidth), Theme.S(Height0)), BackColor = Theme.Panel };
            nav.Paint += PaintNav;
            nav.MouseMove += delegate(object s, MouseEventArgs e) { int i = NavIndex(e.Y); if (i != hot) { hot = i; nav.Invalidate(); } };
            nav.MouseLeave += delegate { hot = -1; nav.Invalidate(); };
            nav.MouseDown += delegate(object s, MouseEventArgs e)
            {
                int i = NavIndex(e.Y);
                if (i >= 0 && items[i].Page != null) Show(items[i].Page);
                else if (i >= 0) using (var w = new DonateForm()) w.ShowDialog(this);
                else if (Updates.Available != null && e.Y >= Theme.S(FootTop + 40)) Show<OptionsPage>();
            };
            nav.Cursor = Cursors.Hand;
            palette = new ThemeSwitch { Size = new Size(Theme.S(ThemeSwitch.TrackWidth), Theme.S(30)) };
            palette.Picked += dark => ChoosePalette(dark ? "dark" : "light");
            nav.Controls.Add(palette);
            Controls.Add(nav);
            PlaceFoot();

            pages.Add(new OverviewPage(this));
            pages.Add(new UsagePage(this));
            pages.Add(new SessionsPage(this));
            pages.Add(new EfficiencyPage(this));
            pages.Add(Settings = new SettingsPage(this));
            pages.Add(new ClosingsPage(this));
            pages.Add(new OptionsPage(this));
            foreach (Page p in pages) { p.Visible = false; Controls.Add(p); }
            // The page list: every page, with Support just above Settings, which wears a gear.
            foreach (Page p in pages.Take(pages.Count - 1)) items.Add(new NavItem { Title = p.Title, Page = p });
            items.Add(new NavItem { Title = "Support" });
            items.Add(new NavItem { Title = pages.Last().Title, Page = pages.Last(), Gear = true });

            Watcher.Changed += OnWorkerNews;
            Usage.Updated += OnWorkerNews;
            Updates.Changed += OnWorkerNews;
            LiveUsage.Changed += OnWorkerNews;
            Connection.Changed += OnConnection;
            clock.Tick += delegate { if (current != null) current.Reload(); };
            clock.Start();
            FormClosed += delegate { Watcher.Changed -= OnWorkerNews; Usage.Updated -= OnWorkerNews; Updates.Changed -= OnWorkerNews; LiveUsage.Changed -= OnWorkerNews; Connection.Changed -= OnConnection; clock.Dispose(); Usage.Watched = false; };
            Usage.Watched = true;
            Usage.ReadNow();
            Show(pages[0]);
        }

        void OnConnection(string text) { OnWorkerNews(); }

        void OnWorkerNews()
        {
            if (IsDisposed || !IsHandleCreated) return;
            try { BeginInvoke((MethodInvoker)delegate { PlaceFoot(); nav.Invalidate(); if (current != null && !(current is SettingsPage)) current.Reload(); }); }
            catch (InvalidOperationException) { }
        }

        public void Show(Page page)
        {
            PlaceFoot();
            if (current == page) { page.Reload(); return; }
            if (current is SettingsPage && !Settings.MayLeave()) return;
            if (current != null) current.Visible = false;
            current = page;
            page.Visible = true;
            page.Reload();
            nav.Invalidate();
        }

        public void Show<T>() where T : Page { Show(typeof(T)); }
        public void Show(Type page) { Show(pages.Find(p => p.GetType() == page)); }

        /// <summary>Opens the Scripts page on the file an entry belongs to, with that entry chosen.</summary>
        public void Choose(Entry entry)
        {
            Show(Settings);
            if (current == Settings) Settings.Choose(entry);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (current is SettingsPage && !Settings.MayLeave()) e.Cancel = true;
            base.OnFormClosing(e);
        }

        const int NavTop = 84, NavRow = 40;

        /// <summary>
        /// Top of the foot of the page list: the version at the left with the Light / Dark switch at its right, and below
        /// them, when there is one, the update that is waiting. Without an update the foot sits lower.
        /// </summary>
        static int FootTop { get { return Height0 - (Updates.Available != null ? 108 : 52); } }

        void PlaceFoot() { palette.Location = new Point(Theme.S(NavWidth - 18 - ThemeSwitch.TrackWidth), Theme.S(FootTop)); }

        int NavIndex(int y)
        {
            int i = (y - Theme.S(NavTop)) / Theme.S(NavRow);
            return y >= Theme.S(NavTop) && i < items.Count ? i : -1;
        }

        void PaintNav(object sender, PaintEventArgs e)
        {
            var g = e.Graphics;
            Theme.Smooth(g);
            Logo.Draw(g, new RectangleF(Theme.S(20), Theme.S(22), Theme.S(40), Theme.S(40)));
            // The two lines of the name are centred on the logo: from the top of the C to the foot of Monitor.
            Font name = Theme.Head(19f), word = Theme.Body(13f);
            float gap = Theme.S(22f), baseline = Theme.S(42f) + (Theme.Cap(name) - gap) / 2;
            TextRenderer.DrawText(g, "Claude", name, new Point(Theme.S(68), (int)Math.Round(baseline - Theme.Ascent(name))), Theme.Text, TextFormatFlags.NoPrefix);
            TextRenderer.DrawText(g, "Monitor", word, new Point(Theme.S(70), (int)Math.Round(baseline + gap - Theme.Ascent(word))), Theme.Muted, TextFormatFlags.NoPrefix);
            for (int i = 0; i < items.Count; i++)
            {
                NavItem item = items[i];
                var row = new RectangleF(Theme.S(10), Theme.S(NavTop + i * NavRow), Theme.S(NavWidth - 20), Theme.S(NavRow - 4));
                bool chosen = item.Page != null && item.Page == current;
                if (chosen || i == hot)
                    using (var path = Theme.Round(row, Theme.S(8f)))
                    using (var b = new SolidBrush(chosen ? Theme.Mix(Theme.Panel, Theme.Accent, 0.22f) : Theme.Mix(Theme.Panel, Theme.Text, 0.06f)))
                        g.FillPath(b, path);
                Font font = Theme.Body(13.5f, chosen ? FontStyle.Bold : FontStyle.Regular);
                Rectangle text = Rectangle.Round(new RectangleF(row.X + Theme.S(14), row.Y, row.Width - Theme.S(14), row.Height));
                Theme.Write(g, item.Title, font, text, Theme.Text, TextFormatFlags.Left);
                if (!item.Gear) continue;
                // The mark sits after the word, its middle level with the middle of the capitals.
                float size = Theme.S(14f), x = text.X + TextRenderer.MeasureText(g, item.Title, font, Size.Empty, TextFormatFlags.NoPadding).Width + Theme.S(9);
                float y = Theme.TextTop(font, text.Y, text.Height) + Theme.Ascent(font) - Theme.Cap(font) / 2;
                var box = new RectangleF(x, y - size / 2, size, size);
                Logo.Gear(g, box, Theme.Muted);
            }
            int foot = FootTop;
            TextRenderer.DrawText(g, "Version " + Brand.Version, Theme.Body(12f), new Point(Theme.S(20), Theme.S(foot - 1)), Theme.Text, TextFormatFlags.NoPrefix);
            TextRenderer.DrawText(g, "build " + Brand.Build, Theme.Body(11f), new Point(Theme.S(20), Theme.S(foot + 15)), Theme.Muted, TextFormatFlags.NoPrefix);
            Release found = Updates.Available;
            if (found != null)
            {
                using (var b = new SolidBrush(Theme.Good)) g.FillEllipse(b, Theme.S(21f), Theme.S(foot + 52f), Theme.S(10f), Theme.S(10f));
                TextRenderer.DrawText(g, "Update available", Theme.Body(12.5f, FontStyle.Bold), new Point(Theme.S(37), Theme.S(foot + 46)), Theme.Text, TextFormatFlags.NoPrefix);
                TextRenderer.DrawText(g, "(Version " + Updates.Name(found.Number) + ")", Theme.Body(11.5f), new Point(Theme.S(20), Theme.S(foot + 68)), Theme.Muted, TextFormatFlags.NoPrefix);
            }
            using (var pen = new Pen(Theme.Line)) g.DrawLine(pen, nav.Width - 1, 0, nav.Width - 1, nav.Height);
        }
    }

    /// <summary>The small window with the three ways to give.</summary>
    sealed class DonateForm : Form
    {
        public DonateForm()
        {
            Theme.Window(this, "Support " + Brand.Name, 460, 268);
            ShowInTaskbar = false; MinimizeBox = false;
            var mark = new Panel { Bounds = new Rectangle(Theme.S(28), Theme.S(26), Theme.S(44), Theme.S(44)), BackColor = Theme.Back };
            mark.Paint += delegate(object s, PaintEventArgs e) { Logo.Draw(e.Graphics, mark.ClientRectangle); };
            Controls.Add(mark);
            Ui.Label(this, "Support " + Brand.Name, 86, 24, 350, 30, Theme.Head(21f));
            Ui.Label(this, "Made by " + Brand.Author + ". Free, with no ads and no tracking.", 86, 54, 350, 20, null, Theme.Muted);
            Ui.Label(this, "If it saves you time, a small gift keeps it maintained. Pick whichever you already use; each button opens that service in your browser.", 28, 92, 404, 60);
            Ui.DonateRow(this, 28, 158, 404);
            Ui.Button(this, "Close", 460 - 28 - 100, 220, 100, 32, delegate { Close(); });
        }
    }
}
