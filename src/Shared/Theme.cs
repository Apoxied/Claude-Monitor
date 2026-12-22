using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace ClaudeMonitor
{
    /// <summary>Colours, fonts and the one scale factor every size in the program goes through.</summary>
    static class Theme
    {
        public static float Scale = 1f;

        /// <summary>The least distance between text and the edge of the box it sits in, before scaling. Every field, list row and drop-down keeps it.</summary>
        public const int Pad = 8;

        public static bool Dark;
        public static Color Back, Panel, Field, Line, Text, Muted, Accent, OnAccent, Good, Bad, Warn;

        static readonly Dictionary<string, Font> Fonts = new Dictionary<string, Font>();

        public static void Use(bool dark)
        {
            Dark = dark;
            if (dark)
            {
                Back = Hex("262624"); Panel = Hex("30302E"); Field = Hex("1F1E1D"); Line = Hex("45443F");
                Text = Hex("F0EEE6"); Muted = Hex("A3A199");
            }
            else
            {
                Back = Hex("FAF9F5"); Panel = Hex("F0EEE6"); Field = Hex("FFFFFF"); Line = Hex("DDDACE");
                Text = Hex("1F1E1D"); Muted = Hex("6F6D66");
            }
            Accent = Hex("D97757"); OnAccent = Hex("FFFFFF");
            Good = Hex("5E9F72"); Bad = Hex("C4553F"); Warn = Hex("C9932F");
        }

        static Color[] Palette { get { return new[] { Back, Panel, Field, Line, Text, Muted, Accent, OnAccent, Good, Bad, Warn }; } }

        /// <summary>
        /// Switches the palette and repaints, where they stand, the windows that were built in the other one: every colour
        /// of the old palette becomes its counterpart in the new, so nothing on screen is closed or loses its place.
        /// </summary>
        public static void Use(bool dark, IEnumerable<Control> open)
        {
            Color[] built = Palette;
            Use(dark);
            foreach (Control window in open) Recolour(window, built);
            if (Changed != null) Changed();
        }

        /// <summary>Raised after open windows were repainted in a new palette, for the few colours that are mixed from it rather than taken from it.</summary>
        public static event Action Changed;

        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
        static extern int SetWindowTheme(IntPtr hwnd, string app, string ids);

        /// <summary>Gives a standard control's scroll bars the look of the palette in use.</summary>
        public static void ScrollBars(Control c)
        {
            if (c.IsHandleCreated) SetWindowTheme(c.Handle, Dark ? "DarkMode_Explorer" : "Explorer", null);
        }

        static void Recolour(Control c, Color[] built)
        {
            Color[] now = Palette;
            // White is both the light field and the text on the accent, and near-black both the dark field and the light
            // text, so a background is looked up from the surfaces first and a text colour from the line colour on.
            int back = Array.IndexOf(built, c.BackColor), fore = Array.IndexOf(built, c.ForeColor, 3);
            if (back >= 0) c.BackColor = now[back];
            if (fore >= 0) c.ForeColor = now[fore];
            var form = c as Form;
            if (form != null && form.IsHandleCreated) TitleBar(form);
            if (c is ListBox || c is TextBoxBase || c is ComboBox) ScrollBars(c);
            foreach (Control child in c.Controls) Recolour(child, built);
            c.Invalidate();
        }

        /// <summary>True when Windows is set to dark apps. Read from the registry because .NET 4.8 has no API for it.</summary>
        public static bool SystemPrefersDark()
        {
            try
            {
                object v = Microsoft.Win32.Registry.GetValue(
                    @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1);
                return v is int && (int)v == 0;
            }
            catch { return false; }
        }

        public static Color Hex(string rgb)
        {
            return Color.FromArgb(Convert.ToInt32(rgb.Substring(0, 2), 16), Convert.ToInt32(rgb.Substring(2, 2), 16), Convert.ToInt32(rgb.Substring(4, 2), 16));
        }

        public static Color Mix(Color a, Color b, float t)
        {
            return Color.FromArgb((int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));
        }

        public static int S(int v) { return (int)Math.Round(v * Scale); }
        public static float S(float v) { return v * Scale; }

        /// <summary>Fonts are sized in pixels so the scale factor alone decides how large they draw.</summary>
        /// <summary>The height of a font's line above its baseline, in pixels.</summary>
        public static float Ascent(Font f) { FontFamily ff = f.FontFamily; return f.Size * ff.GetCellAscent(f.Style) / ff.GetEmHeight(f.Style); }

        /// <summary>The height of a capital letter, in pixels: about seven tenths of the type size in the fonts used here.</summary>
        public static float Cap(Font f) { return f.Size * 0.70f; }

        /// <summary>
        /// Where the top of a line of text goes so that its capitals sit in the middle of a band. Centring the whole line
        /// box leaves the room for descenders below the letters, so text looks low in a button and high in a field.
        /// </summary>
        public static int TextTop(Font f, int top, int height) { return (int)Math.Round(top + height / 2f + Cap(f) / 2f - Ascent(f)); }

        /// <summary>One line of text with its capitals centred from top to bottom in the area; flags place it from side to side.</summary>
        public static void Write(Graphics g, string text, Font font, Rectangle area, Color colour, TextFormatFlags flags)
        {
            var line = new Rectangle(area.X, TextTop(font, area.Y, area.Height), area.Width, font.Height + S(4));
            TextRenderer.DrawText(g, text, font, line, colour, (flags & ~TextFormatFlags.VerticalCenter & ~TextFormatFlags.Bottom) | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
        }

        static Font Get(string family, float px, FontStyle style)
        {
            string key = family + "|" + px + "|" + style;
            Font f;
            if (!Fonts.TryGetValue(key, out f))
                Fonts[key] = f = new Font(family, px * Scale, style, GraphicsUnit.Pixel);
            return f;
        }

        public static Font Body(float px = 13f, FontStyle style = FontStyle.Regular) { return Get("Segoe UI", px, style); }
        public static Font Head(float px = 22f) { return Get("Georgia", px, FontStyle.Regular); }
        public static Font Mono(float px = 13f) { return Get("Consolas", px, FontStyle.Regular); }

        public static GraphicsPath Round(RectangleF r, float radius)
        {
            float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
            var p = new GraphicsPath();
            if (d <= 0.5f) { p.AddRectangle(r); return p; }
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        public static void Smooth(Graphics g)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        }

        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        /// <summary>Gives a window the dark title bar when the dark palette is in use (attribute 20, Windows 10 2004 and later).</summary>
        public static void TitleBar(Form f)
        {
            int on = Dark ? 1 : 0;
            try { DwmSetWindowAttribute(f.Handle, 20, ref on, 4); } catch { }
        }

        /// <summary>The settings every window of the program shares.</summary>
        public static void Window(Form f, string title, int width, int height)
        {
            f.Text = title;
            f.AutoScaleMode = AutoScaleMode.None;
            f.ClientSize = new Size(S(width), S(height));
            f.BackColor = Back;
            f.ForeColor = Text;
            f.Font = Body();
            f.FormBorderStyle = FormBorderStyle.FixedSingle;
            f.MaximizeBox = false;
            f.StartPosition = FormStartPosition.CenterScreen;
            f.Icon = Logo.Icon(32);
            f.HandleCreated += delegate { TitleBar(f); };
        }
    }
}
