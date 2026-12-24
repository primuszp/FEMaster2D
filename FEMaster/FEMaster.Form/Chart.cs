using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace FEMaster.Form
{
    /// <summary>A line chart of values over time.</summary>
    internal sealed class Chart : Control
    {
        private string title = "";
        private IReadOnlyList<(double Time, double Value)> points = Array.Empty<(double, double)>();
        private double? marked;

        public Chart()
        {
            DoubleBuffered = ResizeRedraw = true;
            BackColor = Theme.Panel;
            ForeColor = Theme.Text;
            TabStop = false;
        }

        public void Display(string text, IReadOnlyList<(double Time, double Value)> values)
        {
            (title, points) = (text, values);
            AccessibleName = text;
            Invalidate();
        }

        /// <summary>Marks a moment with a vertical line.</summary>
        public void Mark(double? time)
        {
            marked = time;
            Invalidate();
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
            {
                g.DrawString(title, Font, text, 6 * unit, 2 * unit);
                if (points.Count < 2) return;

                double low = points.Min(p => p.Value), high = points.Max(p => p.Value), first = points[0].Time, last = points[^1].Time;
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
                g.DrawLines(curve, points.Select(p => new PointF(X(p.Time), Y(p.Value))).ToArray());
                if (marked is { } m) g.DrawLine(now, X(m), area.Top, X(m), area.Bottom);
            }
        }
    }
}
