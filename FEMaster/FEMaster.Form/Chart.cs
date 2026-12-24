using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace FEMaster.Form
{
    /// <summary>A line chart of values over time or along a line; a value that is not a number makes a gap. Shows the value under the pointer.</summary>
    internal sealed class Chart : Control
    {
        private string title = "";
        private IReadOnlyList<(double Time, double Value)> points = Array.Empty<(double, double)>();
        private double? marked, pointed;

        public Chart()
        {
            DoubleBuffered = ResizeRedraw = true;
            BackColor = Theme.Panel;
            ForeColor = Theme.Text;
            TabStop = false;
        }

        public void Display(string text, IReadOnlyList<(double Time, double Value)> values)
        {
            (title, points, pointed) = (text, values, null);
            AccessibleName = text;
            Invalidate();
        }

        /// <summary>Marks a moment with a vertical line.</summary>
        public void Mark(double? time)
        {
            marked = time;
            Invalidate();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            pointed = e.X;
            Invalidate();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            pointed = null;
            Invalidate();
        }

        /// <summary>The value at a place, between the points around it; two values where the line jumps.</summary>
        public static double[] ValuesAt(IReadOnlyList<(double Time, double Value)> points, double at)
        {
            var exact = points.Where(p => p.Time == at && !double.IsNaN(p.Value)).Select(p => p.Value).Distinct().ToArray();
            if (exact.Length > 0) return exact;
            for (int i = 1; i < points.Count; i++)
            {
                var (a, b) = (points[i - 1], points[i]);
                if (a.Time < at && at < b.Time && !double.IsNaN(a.Value + b.Value)) return new[] { a.Value + (at - a.Time) / (b.Time - a.Time) * (b.Value - a.Value) };
            }
            return Array.Empty<double>();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            float unit = DeviceDpi / 96f, line = Font.Height;
            using (var dim = new SolidBrush(Theme.Dim))
            using (var text = new SolidBrush(ForeColor))
            using (var grid = new Pen(Theme.Border))
            using (var curve = new Pen(Theme.Outline, 1.6f * unit) { LineJoin = LineJoin.Round })
            using (var now = new Pen(Theme.Highlight, 1.4f * unit))
            using (var dash = new Pen(Theme.Dim, unit) { DashStyle = DashStyle.Dash })
            {
                g.DrawString(title, Font, text, 6 * unit, 2 * unit);
                var numbers = points.Where(p => !double.IsNaN(p.Value)).Select(p => p.Value).ToList();
                if (numbers.Count < 2) return;

                double low = numbers.Min(), high = numbers.Max(), first = points[0].Time, last = points[^1].Time;
                string top = high.ToString("G4"), bottom = low.ToString("G4"), end = last.ToString("G4");
                if (high == low) (low, high) = (low - 1, high + 1);
                if (last == first) return;

                float left = 12 * unit + Math.Max(g.MeasureString(top, Font).Width, g.MeasureString(bottom, Font).Width);
                var area = RectangleF.FromLTRB(left, line + 8 * unit, Width - 10 * unit, Height - line - 4 * unit);
                if (area.Width < 10 || area.Height < 10) return;
                float X(double t) => (float)(area.Left + (t - first) / (last - first) * area.Width);
                float Y(double v) => (float)(area.Bottom - (v - low) / (high - low) * area.Height);

                g.DrawRectangle(grid, area.X, area.Y, area.Width, area.Height);
                if (low < 0 && high > 0) g.DrawLine(grid, area.Left, Y(0), area.Right, Y(0));
                g.DrawString(top, Font, dim, 4 * unit, area.Top - line / 2);
                g.DrawString(bottom, Font, dim, 4 * unit, area.Bottom - line / 2);
                g.DrawString(first.ToString("G4"), Font, dim, area.Left, area.Bottom + 1);
                g.DrawString(end, Font, dim, area.Right - g.MeasureString(end, Font).Width, area.Bottom + 1);

                g.SmoothingMode = SmoothingMode.AntiAlias;
                for (int i = 0; i < points.Count; i++)
                {
                    var part = points.Skip(i).TakeWhile(p => !double.IsNaN(p.Value)).Select(p => new PointF(X(p.Time), Y(p.Value))).ToArray();
                    if (part.Length > 1) g.DrawLines(curve, part);
                    i += part.Length;
                }
                if (marked is { } m) g.DrawLine(now, X(m), area.Top, X(m), area.Bottom);
                if (pointed is not { } mouse || mouse < area.Left - 5 * unit || mouse > area.Right + 5 * unit) return;

                // points of the line that are near the pointer count exactly, so jumps can be read
                double at = Math.Clamp(first + (mouse - area.Left) / area.Width * (last - first), first, last);
                var near = points.MinBy(p => Math.Abs(p.Time - at)).Time;
                if (Math.Abs(X(near) - mouse) < 3 * unit) at = near;
                var here = ValuesAt(points, at);
                g.DrawLine(dash, X(at), area.Top, X(at), area.Bottom);
                foreach (double v in here) g.FillEllipse(text, X(at) - 3 * unit, Y(v) - 3 * unit, 6 * unit, 6 * unit);
                string reading = $"{at:G5}:   {(here.Length == 0 ? "-" : string.Join("  |  ", here.Select(v => v.ToString("G5"))))}";
                g.DrawString(reading, Font, text, area.Right - g.MeasureString(reading, Font).Width, 2 * unit);
            }
        }
    }
}
