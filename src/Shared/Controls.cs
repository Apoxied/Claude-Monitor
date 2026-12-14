using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace ClaudeMonitor
{
    /// <summary>Facts about the program that appear in more than one place.</summary>
    static class Brand
    {
        public const string Name = "Claude Monitor";
        /// <summary>Set in Directory.Build.props and read back from the built file, so it is written in one place only.</summary>
        public static readonly string Version = ((System.Reflection.AssemblyInformationalVersionAttribute)Attribute.GetCustomAttribute(
            typeof(Brand).Assembly, typeof(System.Reflection.AssemblyInformationalVersionAttribute))).InformationalVersion;

        /// <summary>Counts the releases. The version above can stay the same from one release to the next; this never does.</summary>
        public static readonly int Build = typeof(Brand).Assembly.GetName().Version.Build;
        public const string Author = "Apoxied";
        public const string Repo = "https://github.com/Apoxied/Claude-Monitor";
        public const string TaskName = "Claude Monitor";
        /// <summary>Anthropic's page for installing Claude Code.</summary>
        public const string ClaudeCodeSetup = "https://code.claude.com/docs/en/setup";

        public static readonly string[][] Donate =
        {
            new[] { "PayPal", "https://www.paypal.me/Apoxied" },
            new[] { "Venmo", "https://venmo.com/Apoxied?txn=pay" },
            new[] { "Patreon", "https://patreon.com/Apoxied" },
        };
    }

    /// <summary>A flat rounded button. Primary buttons are filled with the accent; the rest are outlined.</summary>
    sealed class Btn : Control
    {
        public bool Primary;
        public string Mark;            // name of a payment mark drawn left of the text, or null
        bool hot, down;

        public Btn(string text, bool primary = false)
        {
            Text = text; Primary = primary;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.ResizeRedraw | ControlStyles.Selectable | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
            Cursor = Cursors.Hand;
            TabStop = true;
        }

        protected override void OnMouseEnter(EventArgs e) { hot = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { hot = down = false; Invalidate(); }
        protected override void OnMouseDown(MouseEventArgs e) { down = true; Focus(); Invalidate(); }
        protected override void OnMouseUp(MouseEventArgs e) { down = false; Invalidate(); }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); }
        protected override void OnTextChanged(EventArgs e) { Invalidate(); }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter) OnClick(EventArgs.Empty);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            Theme.Smooth(g);
            var r = new RectangleF(0.5f, 0.5f, Width - 1, Height - 1);
            Color fill = Primary ? Theme.Accent : Theme.Field;
            if (hot) fill = Theme.Mix(fill, Primary ? Color.Black : Theme.Accent, Primary ? 0.08f : 0.10f);
            if (down) fill = Theme.Mix(fill, Color.Black, 0.10f);
            if (!Enabled) fill = Theme.Panel;
            using (var path = Theme.Round(r, Theme.S(7f)))
            {
                using (var b = new SolidBrush(fill)) g.FillPath(b, path);
                Color edge = Focused ? Theme.Accent : (Primary && Enabled ? fill : Theme.Line);
                using (var p = new Pen(edge, Focused ? Theme.S(1.6f) : 1f)) g.DrawPath(p, path);
            }
            Color ink = !Enabled ? Theme.Muted : Primary ? Theme.OnAccent : Theme.Text;
            var area = ClientRectangle;
            if (Mark != null)
            {
                int m = Height - Theme.S(16);
                Size t = TextRenderer.MeasureText(g, Text, Font);
                int left = (Width - (m + Theme.S(8) + t.Width)) / 2;
                Logo.DrawPay(g, Mark, new RectangleF(left, (Height - m) / 2f, m, m));
                area = new Rectangle(left + m + Theme.S(8), 0, t.Width, Height);
            }
            Theme.Write(g, Text, Font, area, ink, TextFormatFlags.HorizontalCenter);
        }
    }

    /// <summary>
    /// A sliding switch: a pill-shaped track with a cream knob. A click slides the knob to the other end over a moment and
    /// then reports it; the owner decides, and the knob settles wherever the state then is.
    /// </summary>
    abstract class SlideSwitch : Control
    {
        public const int TrackWidth = 58;
        const int SlideMs = 170;
        protected static readonly Color Cream = Theme.Hex("FAF9F5");
        readonly Timer timer = new Timer { Interval = 15 };
        readonly Stopwatch watch = new Stopwatch();
        float at;           // where the knob is: 0 at the left end, 1 at the right

        /// <summary>True while the state puts the knob at the right end.</summary>
        protected abstract bool AtRight { get; }
        protected abstract Color LeftTrack { get; }
        protected abstract Color LeftEdge { get; }

        /// <summary>Raised when the knob has slid across; true when it went to the right end.</summary>
        protected event Action<bool> Slid;

        protected SlideSwitch()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
            Cursor = Cursors.Hand;
            Size = new Size(Theme.S(TrackWidth + 54), Theme.S(30));
            timer.Tick += delegate { Step(); };
            Theme.Changed += Settle;
            HandleCreated += delegate { Settle(); };
        }

        /// <summary>Puts the knob where the state is, unless it is sliding.</summary>
        public void Settle() { if (!timer.Enabled) { at = AtRight ? 1f : 0f; Invalidate(); } }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (timer.Enabled || !Enabled) return;
            watch.Restart();
            timer.Start();
        }

        void Step()
        {
            float t = Math.Min(1f, watch.ElapsedMilliseconds / (float)SlideMs), eased = t * t * (3 - 2 * t);
            at = AtRight ? 1 - eased : eased;
            Invalidate();
            if (t < 1) return;
            timer.Stop();
            if (Slid != null) Slid(!AtRight);
            Settle();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            Theme.Smooth(g);
            float w = Theme.S((float)TrackWidth), h = Height, inset = Theme.S(3f), knob = h - inset * 2;
            Color track = Theme.Mix(LeftTrack, Theme.Accent, at);
            using (var path = Theme.Round(new RectangleF(0.5f, 0.5f, w - 1, h - 1), h / 2f))
            {
                using (var b = new SolidBrush(track)) g.FillPath(b, path);
                using (var p = new Pen(Theme.Mix(LeftEdge, Theme.Accent, at))) g.DrawPath(p, path);
            }
            Marks(g, w, h, knob, inset, at, track);
            float knobX = inset + at * (w - knob - inset * 2);
            using (var b = new SolidBrush(Cream)) g.FillEllipse(b, knobX, inset, knob, knob);
            // Given more width than the track, the switch names its state beside it.
            string label = Label;
            if (label != null && Width > w + Theme.S(10))
                TextRenderer.DrawText(g, label, Theme.Body(12.5f), new Rectangle((int)w + Theme.S(10), 0, Width - (int)w - Theme.S(10), Height), Theme.Muted,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        }

        /// <summary>Draws whatever sits in the track beside the knob. Nothing by default.</summary>
        protected virtual void Marks(Graphics g, float w, float h, float knob, float inset, float at, Color track) { }

        /// <summary>The word shown beside the track when the switch is given room for it.</summary>
        protected virtual string Label { get { return null; } }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { Theme.Changed -= Settle; timer.Dispose(); }
            base.Dispose(disposing);
        }
    }

    /// <summary>The switch for the palette: a sun on coral while the look is light, a moon on charcoal while it is dark.</summary>
    sealed class ThemeSwitch : SlideSwitch
    {
        static readonly Color Night = Theme.Hex("45413C"), NightEdge = Theme.Hex("6A645C");

        /// <summary>Raised when the person picks the other palette; true for dark. Whoever listens repaints the open windows in it.</summary>
        public event Action<bool> Picked;

        public ThemeSwitch() { Slid += right => { if (Picked != null) Picked(!right); }; }

        protected override bool AtRight { get { return !Theme.Dark; } }
        protected override Color LeftTrack { get { return Night; } }
        protected override Color LeftEdge { get { return NightEdge; } }
        protected override string Label { get { return Theme.Dark ? "Dark" : "Light"; } }

        protected override void Marks(Graphics g, float w, float h, float knob, float inset, float at, Color track)
        {
            float middle = h / 2f, dark = 1 - at;
            // The sun sits where the knob is not while the look is light, and fades as the knob comes over.
            float room = w - knob - inset, sunX = room / 2f + Theme.S(1f), moonX = w - room / 2f - Theme.S(1f);
            using (var pen = new Pen(Color.FromArgb((int)(255 * at), Cream), Theme.S(1.6f)) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            {
                float core = Theme.S(3.2f), from = Theme.S(5.6f), to = Theme.S(8f);
                g.DrawEllipse(pen, sunX - core, middle - core, core * 2, core * 2);
                for (int i = 0; i < 8; i++)
                {
                    double angle = i * Math.PI / 4;
                    float cos = (float)Math.Cos(angle), sin = (float)Math.Sin(angle);
                    g.DrawLine(pen, sunX + cos * from, middle + sin * from, sunX + cos * to, middle + sin * to);
                }
            }
            // The moon is a disc with a bite of the track's own colour taken out of it.
            float disc = Theme.S(6.6f), bite = Theme.S(5.8f);
            using (var b = new SolidBrush(Color.FromArgb((int)(255 * dark), Cream))) g.FillEllipse(b, moonX - disc, middle - disc, disc * 2, disc * 2);
            using (var b = new SolidBrush(track)) g.FillEllipse(b, moonX - Theme.S(3.4f) - bite, middle - Theme.S(1.2f) - bite, bite * 2, bite * 2);
        }
    }

    /// <summary>An on/off switch in the same form: coral with the knob at the right when on, grey with it at the left when off.</summary>
    sealed class OnOffSwitch : SlideSwitch
    {
        bool on;

        /// <summary>Raised when the person slides it; true for on. The owner sets On to what was actually done.</summary>
        public event Action<bool> Picked;

        public OnOffSwitch() { Slid += right => { if (Picked != null) Picked(right); }; }

        public bool On { get { return on; } set { on = value; Settle(); } }

        protected override bool AtRight { get { return on; } }
        protected override Color LeftTrack { get { return Theme.Line; } }
        protected override Color LeftEdge { get { return Theme.Mix(Theme.Line, Theme.Text, 0.15f); } }
        protected override string Label { get { return on ? "On" : "Off"; } }
    }

    /// <summary>A tick box with its label, drawn in the theme.</summary>
    sealed class Toggle : Control
    {
        bool on, hot;
        public event EventHandler Changed;

        public bool On
        {
            get { return on; }
            set { if (on != value) { on = value; Invalidate(); } }
        }

        public Toggle(string text)
        {
            Text = text;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.Selectable | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
            Cursor = Cursors.Hand;
            TabStop = true;
        }

        void Flip() { on = !on; Invalidate(); if (Changed != null) Changed(this, EventArgs.Empty); }

        protected override void OnMouseEnter(EventArgs e) { hot = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { hot = false; Invalidate(); }
        protected override void OnMouseDown(MouseEventArgs e) { Focus(); Flip(); }
        protected override void OnKeyDown(KeyEventArgs e) { if (e.KeyCode == Keys.Space) Flip(); }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            Theme.Smooth(g);
            int box = Theme.S(18);
            var r = new RectangleF(0.5f, (Height - box) / 2f, box, box);
            using (var path = Theme.Round(r, Theme.S(4f)))
            {
                using (var b = new SolidBrush(on ? Theme.Accent : Theme.Field)) g.FillPath(b, path);
                using (var p = new Pen(on ? Theme.Accent : (hot || Focused ? Theme.Accent : Theme.Line), 1f)) g.DrawPath(p, path);
            }
            if (on)
                using (var p = new Pen(Theme.OnAccent, Theme.S(2f)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                    g.DrawLines(p, new[] {
                        new PointF(r.X + box * 0.24f, r.Y + box * 0.52f), new PointF(r.X + box * 0.43f, r.Y + box * 0.70f), new PointF(r.X + box * 0.76f, r.Y + box * 0.30f) });
            TextRenderer.DrawText(g, Text, Font, new Rectangle(box + Theme.S(9), 0, Width - box - Theme.S(9), Height), Theme.Text,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
        }
    }

    /// <summary>Small helpers for building windows by hand.</summary>
    static class Ui
    {
        public static Label Label(Control parent, string text, int x, int y, int w, int h, Font font = null, Color? colour = null)
        {
            var l = new Label
            {
                Text = text, AutoSize = false, Bounds = new Rectangle(Theme.S(x), Theme.S(y), Theme.S(w), Theme.S(h)),
                Font = font ?? Theme.Body(), ForeColor = colour ?? Theme.Text, BackColor = Color.Transparent, UseMnemonic = false,
            };
            parent.Controls.Add(l);
            return l;
        }

        public static Btn Button(Control parent, string text, int x, int y, int w, int h, EventHandler click, bool primary = false)
        {
            var b = new Btn(text, primary) { Bounds = new Rectangle(Theme.S(x), Theme.S(y), Theme.S(w), Theme.S(h)), Font = Theme.Body(13f, primary ? FontStyle.Bold : FontStyle.Regular) };
            if (click != null) b.Click += click;
            parent.Controls.Add(b);
            return b;
        }

        public static Toggle Check(Control parent, string text, int x, int y, int w, bool on, EventHandler changed = null)
        {
            var t = new Toggle(text) { Bounds = new Rectangle(Theme.S(x), Theme.S(y), Theme.S(w), Theme.S(26)), Font = Theme.Body(), On = on };
            if (changed != null) t.Changed += changed;
            parent.Controls.Add(t);
            return t;
        }

        public static TextBox Field(Control parent, int x, int y, int w, int h, bool multiline = false)
        {
            var t = new TextBox
            {
                Bounds = new Rectangle(Theme.S(x), Theme.S(y), Theme.S(w), Theme.S(h)), Multiline = multiline, BorderStyle = BorderStyle.FixedSingle,
                BackColor = Theme.Field, ForeColor = Theme.Text, Font = Theme.Body(),
            };
            Chrome(t);
            // Windows drops an edit box's margins whenever its font is set, so they are given again then.
            t.HandleCreated += delegate { Inset(t); };
            t.FontChanged += delegate { if (t.IsHandleCreated) Inset(t); };

            // An edit box places its text against its top edge, so every field sits in a frame that draws the border:
            // a one-line field is centred in it from top to bottom, a larger one keeps Theme.Pad above its first line.
            // Scroll bars, when a larger box has them, reach the frame's right and bottom edges.
            var frame = new Panel { Bounds = t.Bounds, BackColor = Theme.Field };
            frame.Paint += delegate(object s, PaintEventArgs e) { using (var pen = new Pen(t.Focused ? Theme.Accent : Theme.Line)) e.Graphics.DrawRectangle(pen, 0, 0, frame.Width - 1, frame.Height - 1); };
            t.Enter += delegate { frame.Invalidate(); };
            t.Leave += delegate { frame.Invalidate(); };
            frame.Click += delegate { t.Focus(); };
            int room = Theme.S(Theme.Pad);
            t.BorderStyle = BorderStyle.None;
            if (multiline) t.Bounds = new Rectangle(room, room, frame.Width - room - 1, frame.Height - room - 1);
            else
            {
                // The box is given the height its font needs (it settles on it only once its window exists) and centred.
                EventHandler centre = delegate
                {
                    int top = Math.Max(1, Theme.TextTop(t.Font, 0, frame.Height));
                    t.Bounds = new Rectangle(1, top, frame.Width - 2, Math.Min(t.PreferredHeight, frame.Height - 1 - top));
                };
                centre(null, EventArgs.Empty);
                t.HandleCreated += centre;
                t.FontChanged += centre;
            }
            frame.Controls.Add(t);
            parent.Controls.Add(frame);
            return t;
        }

        [DllImport("user32.dll")]
        static extern IntPtr SendMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam);

        /// <summary>
        /// Keeps a field's text Theme.Pad clear of its border with the edit box's own margins (EM_SETMARGINS): left and right
        /// in a one-line field, right only in a larger one, whose left and top room comes from the frame it sits in.
        /// </summary>
        static void Inset(TextBox t)
        {
            int pad = Theme.S(Theme.Pad);
            SendMessage(t.Handle, 0xD3, (IntPtr)(t.Multiline ? 2 : 3), (IntPtr)((t.Multiline ? 0 : pad) | (pad << 16)));
        }

        static readonly ToolTip Tips = new ToolTip { AutoPopDelay = 20000, InitialDelay = 350 };

        /// <summary>Explains a control when the pointer rests on it.</summary>
        public static void Tip(Control c, string text) { Tips.SetToolTip(c, text); }

        /// <summary>An owner-drawn list in the theme. The caller supplies the drawing of a row.</summary>
        public static ListBox List(Control parent, int x, int y, int w, int h, int rowHeight, DrawItemEventHandler draw)
        {
            var list = new ListBox
            {
                Bounds = new Rectangle(Theme.S(x), Theme.S(y), Theme.S(w), Theme.S(h)), DrawMode = DrawMode.OwnerDrawFixed, ItemHeight = Theme.S(rowHeight),
                BorderStyle = BorderStyle.FixedSingle, BackColor = Theme.Field, ForeColor = Theme.Text, IntegralHeight = false,
            };
            list.DrawItem += draw;
            Chrome(list);
            parent.Controls.Add(list);
            return list;
        }

        /// <summary>Gives a standard control's scroll bars the dark look when the dark palette is in use.</summary>
        static void Chrome(Control c)
        {
            c.HandleCreated += delegate { Theme.ScrollBars(c); };
        }

        /// <summary>
        /// Puts fresh items in a list without moving it: the row at the top and the chosen row stay where the person left
        /// them, so a page that refreshes while someone reads halfway down does not throw them back to the top.
        /// </summary>
        public static void Refill<T>(ListBox list, System.Collections.Generic.IList<T> items, Func<T, string> key)
        {
            string chosen = list.SelectedItem is T ? key((T)list.SelectedItem) : null;
            int top = list.TopIndex;
            list.BeginUpdate();
            list.Items.Clear();
            foreach (T item in items) list.Items.Add(item);
            int again = -1;
            for (int i = 0; chosen != null && i < items.Count && again < 0; i++) if (key(items[i]) == chosen) again = i;
            if (items.Count > 0) list.SelectedIndex = Math.Max(0, again);
            if (items.Count > 0) list.TopIndex = Math.Min(top, items.Count - 1);
            list.EndUpdate();
        }

        /// <summary>A drop-down list in the theme.</summary>
        public static ComboBox Combo(Control parent, int x, int y, int w, string[] items, int chosen)
        {
            var box = new Dropdown { Location = new Point(Theme.S(x), Theme.S(y)), Width = Theme.S(w) };
            box.Items.AddRange(items);
            if (items.Length > 0) box.SelectedIndex = Math.Max(0, Math.Min(items.Length - 1, chosen));
            parent.Controls.Add(box);
            return box;
        }

        /// <summary>A panel with a rounded outline and the panel colour.</summary>
        public static Panel Card(Control parent, int x, int y, int w, int h)
        {
            var p = new Panel { Bounds = new Rectangle(Theme.S(x), Theme.S(y), Theme.S(w), Theme.S(h)), BackColor = Theme.Back };
            p.Paint += delegate(object s, PaintEventArgs e)
            {
                Theme.Smooth(e.Graphics);
                using (var path = Theme.Round(new RectangleF(0.5f, 0.5f, p.Width - 1, p.Height - 1), Theme.S(10f)))
                {
                    using (var b = new SolidBrush(Theme.Panel)) e.Graphics.FillPath(b, path);
                    using (var pen = new Pen(Theme.Line)) e.Graphics.DrawPath(pen, path);
                }
            };
            parent.Controls.Add(p);
            return p;
        }

        public static void Open(string target)
        {
            try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); } catch { }
        }

        /// <summary>The three payment buttons in a row, used by the support window and the installer.</summary>
        public static void DonateRow(Control parent, int x, int y, int w)
        {
            int gap = 12, each = (w - gap * 2) / 3;
            for (int i = 0; i < Brand.Donate.Length; i++)
            {
                string url = Brand.Donate[i][1];
                var b = Button(parent, Brand.Donate[i][0], x + i * (each + gap), y, each, 46, delegate { Open(url); });
                b.Mark = Brand.Donate[i][0];
            }
        }

        [DllImport("user32.dll")]
        static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);

        /// <summary>Saves the client area of a shown window as a PNG. Flag 1 is client only, 2 asks the compositor for the real pixels.</summary>
        /// <summary>Where windows are opened to be drawn: far off every screen, so drawing them shows nothing to the person at the PC.</summary>
        public static readonly Point Away = new Point(-20000, -20000);

        public static void Shot(Form f, string path)
        {
            f.Refresh();
            Application.DoEvents();
            using (var bmp = new Bitmap(f.ClientSize.Width, f.ClientSize.Height, PixelFormat.Format32bppArgb))
            {
                using (var g = Graphics.FromImage(bmp))
                {
                    IntPtr hdc = g.GetHdc();
                    try { PrintWindow(f.Handle, hdc, 1 | 2); } finally { g.ReleaseHdc(hdc); }
                }
                bmp.Save(path, ImageFormat.Png);
            }
        }
    }

    /// <summary>A drop-down list drawn in the theme: outlined, and as tall as a button.</summary>
    sealed class Dropdown : ComboBox
    {
        public Dropdown()
        {
            DropDownStyle = ComboBoxStyle.DropDownList;
            FlatStyle = FlatStyle.Flat;
            DrawMode = DrawMode.OwnerDrawFixed;
            ItemHeight = Theme.S(22);
            BackColor = Theme.Field; ForeColor = Theme.Text; Font = Theme.Body();
        }

        protected override void OnDrawItem(DrawItemEventArgs e)
        {
            bool chosen = (e.State & DrawItemState.Selected) != 0 && (e.State & DrawItemState.ComboBoxEdit) == 0;
            using (var b = new SolidBrush(chosen ? Theme.Mix(Theme.Field, Theme.Accent, 0.22f) : Theme.Field)) e.Graphics.FillRectangle(b, e.Bounds);
            if (e.Index >= 0)
                Theme.Write(e.Graphics, GetItemText(Items[e.Index]), Font, new Rectangle(e.Bounds.X + Theme.S(Theme.Pad), e.Bounds.Y, e.Bounds.Width - Theme.S(Theme.Pad) * 2, e.Bounds.Height), Theme.Text,
                    TextFormatFlags.Left | TextFormatFlags.EndEllipsis);
        }

        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            if (m.Msg != 0x000F) return;        // after WM_PAINT, draw the outline, the divider and the arrow the flat style leaves out
            using (Graphics g = CreateGraphics())
            using (var pen = new Pen(Focused ? Theme.Accent : Theme.Line))
            using (var field = new SolidBrush(Theme.Field))
            using (var arrow = new Pen(Theme.Muted, Theme.S(1.6f)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            {
                Theme.Smooth(g);
                // The arrow has a zone of its own at the right, set off from the text by a short divider.
                int zone = Theme.S(30), gap = Theme.S(6);
                // Windows places the chosen text a pixel or two low; it is drawn again, centred in the whole field.
                g.FillRectangle(field, 1, 1, Width - 2, Height - 2);
                if (SelectedIndex >= 0)
                    Theme.Write(g, GetItemText(SelectedItem), Font, new Rectangle(Theme.S(Theme.Pad), 0, Width - zone - Theme.S(Theme.Pad) * 2, Height), Theme.Text,
                        TextFormatFlags.Left | TextFormatFlags.EndEllipsis);
                using (var divider = new Pen(Theme.Line)) g.DrawLine(divider, Width - zone, gap, Width - zone, Height - 1 - gap);
                float cx = Width - zone / 2f, cy = Height / 2f, r = Theme.S(4f);
                g.DrawLines(arrow, new[] { new PointF(cx - r, cy - r / 2), new PointF(cx, cy + r / 2), new PointF(cx + r, cy - r / 2) });
                g.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
            }
        }
    }

    /// <summary>A yes-or-no question in the program's own look.</summary>
    sealed class Ask : Form
    {
        Ask(string title, string text, string yes, string no)
        {
            // The window grows with its text, so a longer explanation is never cut off.
            int textH = Math.Max(78, (int)Math.Ceiling(TextRenderer.MeasureText(text, Theme.Body(), new Size(Theme.S(384), 0), TextFormatFlags.WordBreak).Height / Theme.Scale) + 6);
            int buttons = 62 + textH + 12;
            Theme.Window(this, Brand.Name, 440, buttons + 36 + 22);
            ShowInTaskbar = false; MinimizeBox = false;
            Ui.Label(this, title, 28, 22, 384, 34, Theme.Head(21f));
            Ui.Label(this, text, 28, 62, 384, textH, null, Theme.Muted);
            var ok = Ui.Button(this, yes, 440 - 28 - 140, buttons, 140, 36, delegate { DialogResult = DialogResult.Yes; }, true);
            if (no != null) Ui.Button(this, no, 440 - 28 - 140 - 12 - 110, buttons, 110, 36, delegate { DialogResult = DialogResult.No; });
            AcceptButton = null;
            Shown += delegate { ok.Focus(); };
        }

        public static bool Yes(IWin32Window owner, string title, string text, string yes = "Yes", string no = "Cancel")
        {
            using (var a = new Ask(title, text, yes, no)) return a.ShowDialog(owner) == DialogResult.Yes;
        }

        public static void Tell(IWin32Window owner, string title, string text)
        {
            using (var a = new Ask(title, text, "OK", null)) a.ShowDialog(owner);
        }

        /// <summary>Builds the dialog without showing it modally, for screenshots.</summary>
        public static Form Sample(string title, string text, string yes) { return new Ask(title, text, yes, "Cancel"); }
    }
}
