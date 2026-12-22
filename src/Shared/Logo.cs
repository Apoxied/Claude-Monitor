using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;

namespace ClaudeMonitor
{
    /// <summary>The program's mark and the three payment marks, all drawn as vectors so they stay sharp at any size.</summary>
    static class Logo
    {
        /// <summary>A coral tile holding a watch ring, open at the top right, around a six-point spark.</summary>
        /// <summary>A gear in outline: eight square teeth round a ring, with a hole in the middle.</summary>
        public static void Gear(Graphics g, RectangleF r, Color colour)
        {
            float cx = r.X + r.Width / 2, cy = r.Y + r.Height / 2, outer = r.Width / 2, inner = outer * 0.74f, half = (float)Math.PI / 16;
            var points = new System.Collections.Generic.List<PointF>();
            for (int i = 0; i < 8; i++)
            {
                double a = i * Math.PI / 4;
                foreach (var corner in new[] { new { Angle = a - 2 * half, R = inner }, new { Angle = a - half, R = outer }, new { Angle = a + half, R = outer }, new { Angle = a + 2 * half, R = inner } })
                    points.Add(new PointF(cx + corner.R * (float)Math.Cos(corner.Angle), cy + corner.R * (float)Math.Sin(corner.Angle)));
            }
            using (var pen = new Pen(colour, outer * 0.2f) { LineJoin = System.Drawing.Drawing2D.LineJoin.Round })
            {
                g.DrawPolygon(pen, points.ToArray());
                float hole = outer * 0.3f;
                g.DrawEllipse(pen, cx - hole, cy - hole, hole * 2, hole * 2);
            }
        }

        public static void Draw(Graphics g, RectangleF r, bool attention = false)
        {
            Theme.Smooth(g);
            float s = Math.Min(r.Width, r.Height);
            var tile = new RectangleF(r.X + (r.Width - s) / 2, r.Y + (r.Height - s) / 2, s, s);
            using (var path = Theme.Round(tile, s * 0.24f))
            using (var fill = new SolidBrush(attention ? Theme.Hex("8A8780") : Theme.Hex("D97757")))
                g.FillPath(fill, path);

            var cream = Theme.Hex("FAF9F5");
            float cx = tile.X + s / 2, cy = tile.Y + s / 2;
            using (var pen = new Pen(cream, Math.Max(1.2f, s * 0.085f)) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            {
                float ring = s * 0.31f;
                g.DrawArc(pen, cx - ring, cy - ring, ring * 2, ring * 2, -20, 300);
            }
            using (var brush = new SolidBrush(cream))
            {
                if (s < 22) { float d = s * 0.11f; g.FillEllipse(brush, cx - d, cy - d, d * 2, d * 2); return; }
                // Six tapered rays. Each is a thin kite from the centre to its tip.
                for (int i = 0; i < 6; i++)
                {
                    double a = Math.PI / 6 + i * Math.PI / 3;
                    float len = s * (i % 2 == 0 ? 0.185f : 0.14f), half = s * 0.034f;
                    float tx = cx + (float)Math.Cos(a) * len, ty = cy + (float)Math.Sin(a) * len;
                    float nx = (float)-Math.Sin(a) * half, ny = (float)Math.Cos(a) * half;
                    float bx = cx - (float)Math.Cos(a) * len, by = cy - (float)Math.Sin(a) * len;
                    g.FillPolygon(brush, new[] { new PointF(tx, ty), new PointF(cx + nx, cy + ny), new PointF(bx, by), new PointF(cx - nx, cy - ny) });
                }
            }
        }

        public static Bitmap Bitmap(int size, bool attention = false)
        {
            var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp)) Draw(g, new RectangleF(0, 0, size, size), attention);
            return bmp;
        }

        [DllImport("user32.dll")]
        static extern bool DestroyIcon(IntPtr handle);

        public static Icon Icon(int size, bool attention = false)
        {
            using (var bmp = Bitmap(size, attention))
            {
                IntPtr h = bmp.GetHicon();
                try { return (Icon)System.Drawing.Icon.FromHandle(h).Clone(); }
                finally { DestroyIcon(h); }
            }
        }

        /// <summary>Writes a multi-size .ico whose entries are PNG images (understood by Windows Vista and later).</summary>
        public static void WriteIco(string path, params int[] sizes)
        {
            var images = new byte[sizes.Length][];
            for (int i = 0; i < sizes.Length; i++)
                using (var bmp = Bitmap(sizes[i]))
                using (var ms = new MemoryStream()) { bmp.Save(ms, ImageFormat.Png); images[i] = ms.ToArray(); }

            using (var w = new BinaryWriter(File.Create(path)))
            {
                w.Write((short)0); w.Write((short)1); w.Write((short)sizes.Length);
                int offset = 6 + 16 * sizes.Length;
                for (int i = 0; i < sizes.Length; i++)
                {
                    w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i])); w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
                    w.Write((byte)0); w.Write((byte)0); w.Write((short)1); w.Write((short)32);
                    w.Write(images[i].Length); w.Write(offset);
                    offset += images[i].Length;
                }
                foreach (var image in images) w.Write(image);
            }
        }

        // ---- payment marks: the three logos as supplied in SVG, kept as their view box and filled paths ----

        sealed class Mark { public RectangleF View; public SvgShape[] Shapes; }

        static readonly Dictionary<string, Mark> Marks = new Dictionary<string, Mark>();

        static Mark MarkFor(string name)
        {
            Mark mark;
            if (Marks.TryGetValue(name, out mark)) return mark;
            switch (name)
            {
                case "PayPal":
                    mark = new Mark { View = new RectangleF(7.056f, 3f, 37.351f, 45f), Shapes = new[] {
                        new SvgShape("002991", "M38.914 13.35c0 5.574-5.144 12.15-12.927 12.15H18.49l-.368 2.322L16.373 39H7.056l5.605-36h15.095c5.083 0 9.082 2.833 10.555 6.77a9.687 9.687 0 0 1 .603 3.58z"),
                        new SvgShape("60CDFF", "M44.284 23.7A12.894 12.894 0 0 1 31.53 34.5h-5.206L24.157 48H14.89l1.483-9 1.75-11.178.367-2.322h7.497c7.773 0 12.927-6.576 12.927-12.15 3.825 1.974 6.055 5.963 5.37 10.35z"),
                        new SvgShape("008CFF", "M38.914 13.35C37.31 12.511 35.365 12 33.248 12h-12.64L18.49 25.5h7.497c7.773 0 12.927-6.576 12.927-12.15z") } };
                    break;
                case "Venmo":
                    mark = new Mark { View = new RectangleF(25.33f, 25.334f, 461.33f, 461.33f), Shapes = new[] {
                        new SvgShape("008CFF", "M25.329 25.334h461.332v461.332H25.33z"),
                        new SvgShape("FFFFFF", "M364.178 131.79c8.97 14.762 13.013 29.966 13.013 49.172 0 61.26-52.48 140.84-95.074 196.72h-97.285l-39.016-232.48 85.185-8.06 20.627 165.426c19.275-31.29 43.062-80.464 43.062-113.989 0-18.35-3.155-30.85-8.085-41.142l77.573-15.648z") } };
                    break;
                default:
                    mark = new Mark { View = new RectangleF(0, 0, 48, 48), Shapes = new[] {
                        new SvgShape("F76754", "M24 48C37.2548 48 48 37.2548 48 24C48 10.7452 37.2548 0 24 0C10.7452 0 0 10.7452 0 24C0 37.2548 10.7452 48 24 48Z"),
                        new SvgShape("002C49", "M12.8 34.4H16.8V13.6H12.8V34.4Z"),
                        new SvgShape("FFFFFF", "M27.2125 13.6C31.6168 13.6 35.2 17.194 35.2 21.612C35.2 26.0166 31.6168 29.6 27.2125 29.6C22.7944 29.6 19.2 26.0166 19.2 21.612C19.2 17.194 22.7944 13.6 27.2125 13.6Z") } };
                    break;
            }
            return Marks[name] = mark;
        }

        /// <summary>Draws one payment mark (PayPal, Venmo or Patreon) to fill a box, keeping its proportions.</summary>
        public static void DrawPay(Graphics g, string name, RectangleF box)
        {
            Theme.Smooth(g);
            Mark mark = MarkFor(name);
            Svg.Draw(g, box, mark.View, mark.Shapes);
        }
    }
}
