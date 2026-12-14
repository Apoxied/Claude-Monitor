using System;
using System.Drawing;
using System.Windows.Forms;

namespace ClaudeMonitor
{
    /// <summary>A 0 to 100 bar with a tick where Claude's defaults sit.</summary>
    sealed class Meter : Control
    {
        int value = -1;                             // nothing known yet: only the empty track is drawn
        public int Baseline = 50;                   // where the tick is drawn; below 0 draws none
        public bool LessIsBetter;                   // a limit being used up, rather than a score
        public string BaselineLabel = "Claude defaults";

        public int Value
        {
            get { return value; }
            set { int v = Math.Max(0, Math.Min(100, value)); if (v != this.value) { this.value = v; Invalidate(); } }
        }

        public Meter()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
        }

        public static Color ColourFor(int v) { return v < 40 ? Theme.Bad : v < 60 ? Theme.Warn : Theme.Good; }
        static Color ColourForUse(int v) { return v < 60 ? Theme.Good : v < 85 ? Theme.Warn : Theme.Bad; }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            Theme.Smooth(g);
            int barH = Theme.S(12), labelH = Theme.S(18);
            var track = new RectangleF(0.5f, 0.5f, Width - 1, barH);
            using (var path = Theme.Round(track, barH / 2f))
            using (var b = new SolidBrush(Theme.Dark ? Theme.Field : Theme.Line)) g.FillPath(b, path);
            float w = Math.Max(barH, (Width - 1) * value / 100f);
            if (value > 0)      // the colour of a figure that is not known yet would be a guess
                using (var path = Theme.Round(new RectangleF(0.5f, 0.5f, w, barH), barH / 2f))
                using (var b = new SolidBrush(LessIsBetter ? ColourForUse(value) : ColourFor(value))) g.FillPath(b, path);

            if (Height < barH + labelH || Baseline < 0) return;
            float x = (Width - 1) * Baseline / 100f;
            using (var p = new Pen(Theme.Muted, Theme.S(1.5f))) g.DrawLine(p, x, 0, x, barH + Theme.S(4));
            Size t = TextRenderer.MeasureText(g, BaselineLabel, Theme.Body(11f));
            int tx = (int)Math.Max(0, Math.Min(Width - t.Width, x - t.Width / 2f));
            TextRenderer.DrawText(g, BaselineLabel, Theme.Body(11f), new Point(tx, barH + Theme.S(5)), Theme.Muted, TextFormatFlags.NoPrefix);
        }
    }
}
