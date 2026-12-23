using System;
using System.Drawing;
using System.Drawing.Drawing2D;

namespace FEMaster.Form.Drawing
{
    /// <summary>Symbols of supports and loads, in screen coordinates of a display without scaling.</summary>
    internal static class Glyphs
    {
        public static PointF Along(PointF p, PointF direction, float distance)
            => new PointF(p.X + direction.X * distance, p.Y + direction.Y * distance);

        private static PointF Across(PointF d) => new PointF(-d.Y, d.X);

        /// <summary>
        /// Support triangle with its tip at p. The ground is in the given unit direction, which is also the fixed
        /// direction; with rollers the point can slide along the ground.
        /// </summary>
        public static void Support(Graphics g, PointF p, PointF direction, bool rollers, Color color, float scale = 1)
        {
            float height = 10 * scale, half = 7 * scale, r = 2.4f * scale;
            var side = Across(direction);
            var foot = Along(p, direction, height);

            // dark backing, so that the symbol stays readable on a colored result
            PointF end = Along(foot, direction, (rollers ? 13 : 7) * scale);
            using (var backing = new SolidBrush(Color.FromArgb(200, Theme.Canvas)))
                g.FillPolygon(backing, new[] { p, Along(foot, side, -half * 1.7f), Along(end, side, -half * 1.7f), Along(end, side, half * 1.7f), Along(foot, side, half * 1.7f) });

            using (var pen = new Pen(color, 1.6f * scale))
            using (var fill = new SolidBrush(Color.FromArgb(110, color)))
            {
                var triangle = new[] { p, Along(foot, side, -half), Along(foot, side, half) };
                g.FillPolygon(fill, triangle);
                g.DrawPolygon(pen, triangle);
                if (rollers)
                {
                    for (int i = -1; i <= 1; i += 2)
                    {
                        var c = Along(Along(foot, direction, r + 0.5f), side, i * half * 0.55f);
                        g.DrawEllipse(pen, c.X - r, c.Y - r, 2 * r, 2 * r);
                    }
                    foot = Along(foot, direction, 2 * r + 1.5f);
                }
            }
            Ground(g, Along(foot, side, -half * 1.4f), Along(foot, side, half * 1.4f), direction, color, scale);
        }

        /// <summary>Hatched line: fixed ground on the side of the given unit direction.</summary>
        public static void Ground(Graphics g, PointF a, PointF b, PointF direction, Color color, float scale = 1)
        {
            float dx = b.X - a.X, dy = b.Y - a.Y, length = (float)Math.Sqrt(dx * dx + dy * dy);
            if (length < 0.5f || length > 1e5f) return;
            var unit = new PointF(dx / length, dy / length);
            int count = Math.Max(1, (int)(length / (5 * scale)));

            using (var line = new Pen(color, 2f * scale))
            using (var hatch = new Pen(color, 1f * scale))
            {
                g.DrawLine(line, a, b);
                for (int i = 0; i < count; i++)
                {
                    var from = Along(a, unit, (i + 0.8f) * length / count);
                    g.DrawLine(hatch, from, Along(Along(from, direction, 6 * scale), unit, -4 * scale));
                }
            }
        }

        public static void Arrow(Graphics g, PointF tail, PointF direction, float length, Color color, float scale = 1)
        {
            float head = 8 * scale;
            var tip = Along(tail, direction, length);
            var neck = Along(tip, direction, -head);
            var side = Across(direction);
            using (var pen = new Pen(color, 1.8f * scale))
            using (var fill = new SolidBrush(color))
            {
                g.DrawLine(pen, tail, neck);
                g.FillPolygon(fill, new[] { tip, Along(neck, side, head * 0.45f), Along(neck, side, -head * 0.45f) });
            }
        }

        public static void Label(Graphics g, string text, PointF center, Color color)
        {
            using (var font = new Font("Segoe UI", 11.3f, GraphicsUnit.Pixel))
            using (var back = new SolidBrush(Color.FromArgb(200, Theme.Panel)))
            using (var brush = new SolidBrush(color))
            {
                var size = g.MeasureString(text, font);
                var box = new RectangleF(center.X - size.Width / 2, center.Y - size.Height / 2, size.Width, size.Height);
                g.FillRectangle(back, box);
                g.DrawString(text, font, brush, box.Location);
            }
        }
    }
}
