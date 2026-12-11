using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;

namespace ClaudeMonitor
{
    /// <summary>One filled shape of a vector mark: a colour and an SVG path.</summary>
    sealed class SvgShape
    {
        public readonly Color Fill;
        public readonly GraphicsPath Path;
        public SvgShape(string fill, string data) { Fill = Theme.Hex(fill); Path = Svg.Parse(data); }
    }

    /// <summary>
    /// Reads the path language of SVG (the "d" attribute) into a GDI+ path, so a logo supplied as an SVG file can be
    /// drawn sharp at any size. Handles the commands M L H V C S Q A Z in both absolute and relative form.
    /// </summary>
    static class Svg
    {
        /// <summary>Draws shapes whose coordinates live in <paramref name="view"/> so that they fill <paramref name="box"/>, keeping proportion.</summary>
        public static void Draw(Graphics g, RectangleF box, RectangleF view, IEnumerable<SvgShape> shapes)
        {
            float k = Math.Min(box.Width / view.Width, box.Height / view.Height);
            GraphicsState saved = g.Save();
            g.TranslateTransform(box.X + (box.Width - view.Width * k) / 2, box.Y + (box.Height - view.Height * k) / 2);
            g.ScaleTransform(k, k);
            g.TranslateTransform(-view.X, -view.Y);
            foreach (SvgShape shape in shapes)
                using (var brush = new SolidBrush(shape.Fill)) g.FillPath(brush, shape.Path);
            g.Restore(saved);
        }

        public static GraphicsPath Parse(string d)
        {
            var path = new GraphicsPath(FillMode.Winding);
            int i = 0;
            char command = 'M';
            PointF at = PointF.Empty, start = PointF.Empty, control = PointF.Empty;
            bool smooth = false;        // the last segment was a curve, so S continues from its control point

            while (true)
            {
                while (i < d.Length && (char.IsWhiteSpace(d[i]) || d[i] == ',')) i++;
                if (i >= d.Length) break;
                if (char.IsLetter(d[i])) command = d[i++];
                bool relative = char.IsLower(command);
                Func<float> n = () => Number(d, ref i);
                Func<PointF> p = () => { float x = n(), y = n(); return relative ? new PointF(at.X + x, at.Y + y) : new PointF(x, y); };
                bool curved = false;

                switch (char.ToUpperInvariant(command))
                {
                    case 'M':
                        at = start = p();
                        path.StartFigure();
                        command = relative ? 'l' : 'L';     // further pairs after a move are lines
                        break;
                    case 'L': { PointF to = p(); path.AddLine(at, to); at = to; break; }
                    case 'H': { float x = n(); var to = new PointF(relative ? at.X + x : x, at.Y); path.AddLine(at, to); at = to; break; }
                    case 'V': { float y = n(); var to = new PointF(at.X, relative ? at.Y + y : y); path.AddLine(at, to); at = to; break; }
                    case 'C': { PointF a = p(), b = p(), to = p(); path.AddBezier(at, a, b, to); control = b; at = to; curved = true; break; }
                    case 'S':
                    {
                        PointF a = smooth ? new PointF(2 * at.X - control.X, 2 * at.Y - control.Y) : at, b = p(), to = p();
                        path.AddBezier(at, a, b, to); control = b; at = to; curved = true;
                        break;
                    }
                    case 'Q':
                    {
                        // A quadratic curve written as the cubic that traces the same line.
                        PointF q = p(), to = p();
                        path.AddBezier(at, new PointF(at.X + 2 * (q.X - at.X) / 3, at.Y + 2 * (q.Y - at.Y) / 3), new PointF(to.X + 2 * (q.X - to.X) / 3, to.Y + 2 * (q.Y - to.Y) / 3), to);
                        at = to;
                        break;
                    }
                    case 'A':
                    {
                        float rx = n(), ry = n(), turn = n();
                        bool large = Flag(d, ref i), sweep = Flag(d, ref i);
                        PointF to = p();
                        Arc(path, at, to, rx, ry, turn, large, sweep);
                        at = to;
                        break;
                    }
                    case 'Z':
                        path.CloseFigure();
                        at = start;
                        break;
                    default:
                        throw new FormatException("SVG path command '" + command + "' is not supported");
                }
                smooth = curved;
            }
            return path;
        }

        static float Number(string d, ref int i)
        {
            while (i < d.Length && (char.IsWhiteSpace(d[i]) || d[i] == ',')) i++;
            int from = i;
            if (i < d.Length && (d[i] == '-' || d[i] == '+')) i++;
            bool dot = false;
            while (i < d.Length && (char.IsDigit(d[i]) || (d[i] == '.' && !dot)))
            {
                if (d[i] == '.') dot = true;
                i++;
            }
            if (i < d.Length && (d[i] == 'e' || d[i] == 'E'))
            {
                i++;
                if (i < d.Length && (d[i] == '-' || d[i] == '+')) i++;
                while (i < d.Length && char.IsDigit(d[i])) i++;
            }
            if (i == from) throw new FormatException("a number is expected at position " + from + " of an SVG path");
            return float.Parse(d.Substring(from, i - from), CultureInfo.InvariantCulture);
        }

        /// <summary>An arc's two flags are single digits and may be written with nothing between them.</summary>
        static bool Flag(string d, ref int i)
        {
            while (i < d.Length && (char.IsWhiteSpace(d[i]) || d[i] == ',')) i++;
            return d[i++] == '1';
        }

        /// <summary>
        /// Adds an elliptical arc given the way SVG gives it (two end points, two radii, a rotation and two flags) by
        /// finding the ellipse's centre and laying Bezier curves along it, a quarter turn at most each.
        /// </summary>
        static void Arc(GraphicsPath path, PointF from, PointF to, float rx, float ry, float degrees, bool large, bool sweep)
        {
            rx = Math.Abs(rx); ry = Math.Abs(ry);
            if (rx < 1e-6 || ry < 1e-6 || from == to) { path.AddLine(from, to); return; }
            double phi = degrees * Math.PI / 180, cos = Math.Cos(phi), sin = Math.Sin(phi);
            double dx = (from.X - to.X) / 2.0, dy = (from.Y - to.Y) / 2.0;
            double x1 = cos * dx + sin * dy, y1 = -sin * dx + cos * dy;
            double grow = x1 * x1 / (rx * rx) + y1 * y1 / (ry * ry);
            if (grow > 1) { rx *= (float)Math.Sqrt(grow); ry *= (float)Math.Sqrt(grow); }       // radii too small to reach: scaled up, as the standard says
            double top = rx * rx * ry * ry - rx * rx * y1 * y1 - ry * ry * x1 * x1, bottom = rx * rx * y1 * y1 + ry * ry * x1 * x1;
            double factor = (large == sweep ? -1 : 1) * Math.Sqrt(Math.Max(0, top / bottom));
            double cx1 = factor * rx * y1 / ry, cy1 = -factor * ry * x1 / rx;
            double cx = cos * cx1 - sin * cy1 + (from.X + to.X) / 2.0, cy = sin * cx1 + cos * cy1 + (from.Y + to.Y) / 2.0;
            double a0 = Math.Atan2((y1 - cy1) / ry, (x1 - cx1) / rx), a1 = Math.Atan2((-y1 - cy1) / ry, (-x1 - cx1) / rx), span = a1 - a0;
            if (sweep && span < 0) span += 2 * Math.PI;
            if (!sweep && span > 0) span -= 2 * Math.PI;

            int pieces = (int)Math.Ceiling(Math.Abs(span) / (Math.PI / 2) - 1e-9);
            double step = span / pieces, handle = 4.0 / 3.0 * Math.Tan(step / 4);
            Func<double, double, PointF> point = (x, y) => new PointF((float)(cx + cos * x - sin * y), (float)(cy + sin * x + cos * y));
            for (int k = 0; k < pieces; k++)
            {
                double s = a0 + k * step, e = s + step;
                PointF p0 = point(rx * Math.Cos(s), ry * Math.Sin(s)), p3 = point(rx * Math.Cos(e), ry * Math.Sin(e));
                PointF p1 = point(rx * (Math.Cos(s) - handle * Math.Sin(s)), ry * (Math.Sin(s) + handle * Math.Cos(s)));
                PointF p2 = point(rx * (Math.Cos(e) + handle * Math.Sin(e)), ry * (Math.Sin(e) - handle * Math.Cos(e)));
                path.AddBezier(k == 0 ? from : p0, p1, p2, k == pieces - 1 ? to : p3);
            }
        }
    }
}
