using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Linq;
using FEMaster.Core;
using FEMaster.Form.Drawing;

namespace FEMaster.Form
{
    /// <summary>Toolbar icons, drawn at the size the display needs.</summary>
    internal static class Icons
    {
        // Characters of the "Segoe MDL2 Assets" font, part of Windows 10 and later.
        public const char New = '\uE7C3', Open = '\uE838', Save = '\uE74E', Undo = '\uE7A7', Redo = '\uE7A6', Run = '\uE768', Fit = '\uE9A6';

        public static Bitmap Symbol(char symbol, int size, Color? color = null) => Draw(size, g =>
        {
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            using (var font = new Font("Segoe MDL2 Assets", 21, GraphicsUnit.Pixel))
            using (var brush = new SolidBrush(color ?? Theme.Text))
            using (var center = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                g.DrawString(symbol.ToString(), font, brush, new RectangleF(0, 0, 32, 34), center);
        });

        public static Bitmap Mode(EditMode mode, int size) => Draw(size, g =>
        {
            PointF down = new PointF(0, 1), left = new PointF(-1, 0);
            using (var pen = new Pen(Theme.Outline, 2))
            using (var fill = new SolidBrush(Color.FromArgb(70, Theme.Outline)))
            {
                switch (mode)
                {
                    case EditMode.Select:
                        using (var white = new SolidBrush(Theme.Text))
                            g.FillPolygon(white, Points(9, 4, 9, 25, 14, 20, 18, 28, 21, 26, 17, 19, 24, 19));
                        break;
                    case EditMode.Polygon:
                        Shape(Points(5, 26, 9, 8, 20, 5, 27, 15, 20, 26));
                        break;
                    case EditMode.Rectangle:
                        Shape(Points(5, 8, 27, 8, 27, 24, 5, 24));
                        break;
                    case EditMode.Circle:
                        g.FillEllipse(fill, 5, 5, 22, 22);
                        g.DrawEllipse(pen, 5, 5, 22, 22);
                        break;
                    case EditMode.Material:
                        g.FillRectangle(fill, 4, 6, 24, 20);
                        g.DrawRectangle(pen, 4, 6, 24, 20);
                        using (var other = new SolidBrush(Theme.Heat)) g.FillEllipse(other, 10, 10, 12, 12);
                        break;
                    case EditMode.Section:
                        g.FillRectangle(fill, 4, 4, 24, 24);
                        using (var line = new Pen(Theme.Highlight, 2) { DashStyle = DashStyle.Dash }) g.DrawLine(line, 16, 2, 16, 30);
                        using (var line = new Pen(Theme.Text, 1.8f)) g.DrawCurve(line, Points(17, 6, 26, 12, 19, 20, 24, 27));
                        break;
                    case EditMode.Fixed:
                        g.FillRectangle(fill, 5, 5, 22, 14);
                        Glyphs.Ground(g, new PointF(4, 20), new PointF(28, 20), down, Theme.Support, 1.2f);
                        break;
                    case EditMode.FixX:
                        g.FillRectangle(fill, 17, 4, 11, 24);
                        Glyphs.Support(g, new PointF(18, 16), left, true, Theme.Support);
                        break;
                    case EditMode.FixY:
                        g.FillRectangle(fill, 4, 4, 24, 11);
                        Glyphs.Support(g, new PointF(16, 14), down, true, Theme.Support);
                        break;
                    case EditMode.Move:
                        g.FillRectangle(fill, 4, 17, 24, 11);
                        Glyphs.Ground(g, new PointF(4, 16), new PointF(28, 16), new PointF(0, -1), Theme.Support, 1.1f);
                        Glyphs.Arrow(g, new PointF(16, 11), down, 17, Theme.Highlight, 1.4f);
                        break;
                    case EditMode.Force:
                        g.FillRectangle(fill, 4, 20, 24, 8);
                        Glyphs.Arrow(g, new PointF(16, 3), down, 17, Theme.Load, 1.4f);
                        break;
                    case EditMode.Pressure:
                        g.FillRectangle(fill, 4, 20, 24, 8);
                        foreach (int x in new[] { 6, 16, 26 }) Glyphs.Arrow(g, new PointF(x, 5), down, 15, Theme.Load);
                        using (var red = new Pen(Theme.Load, 1.8f)) g.DrawLine(red, 5, 5, 27, 5);
                        break;
                    case EditMode.Temperature:
                        g.FillRectangle(fill, 4, 20, 24, 8);
                        using (var warm = new Pen(Theme.Heat, 2.4f)) g.DrawLine(warm, 4, 20, 28, 20);
                        using (var warm = new SolidBrush(Theme.Heat))
                        {
                            g.FillRectangle(warm, 14.5f, 3, 3, 10);
                            g.FillEllipse(warm, 12, 10, 8, 8);
                        }
                        break;
                    case EditMode.Air:
                        g.FillRectangle(fill, 4, 20, 24, 8);
                        using (var warm = new Pen(Theme.Heat, 2.2f))
                        {
                            g.DrawLine(warm, 4, 20, 28, 20);
                            g.DrawEllipse(warm, 13, 4, 6, 6);
                            foreach (int x in new[] { 7, 16, 25 }) g.DrawBezier(warm, x, 18, x - 3, 16, x + 3, 15, x, 13);
                        }
                        break;
                    case EditMode.Infinite:
                        g.FillRectangle(fill, 4, 4, 24, 9);
                        foreach (int x in new[] { 6, 16, 26 }) Glyphs.Arrow(g, new PointF(x, 14), down, 14, Theme.Support);
                        break;
                }

                void Shape(PointF[] points)
                {
                    g.FillPolygon(fill, points);
                    g.DrawPolygon(pen, points);
                }
            }
        });

        public static Bitmap Mesh(int size) => Draw(size, g =>
        {
            using (var pen = new Pen(Theme.Outline, 1.5f))
                foreach (var t in new[]
                {
                    Points(4, 26, 16, 26, 10, 16), Points(16, 26, 28, 26, 22, 16), Points(10, 16, 22, 16, 16, 26), Points(10, 16, 22, 16, 16, 6)
                }) g.DrawPolygon(pen, t);
        });

        public static Bitmap Curve(int size) => Draw(size, g =>
        {
            using (var axes = new Pen(Theme.Dim, 1.5f))
            using (var line = new Pen(Theme.Highlight, 2.4f))
            {
                g.DrawLines(axes, Points(4, 4, 4, 28, 29, 28));
                g.DrawCurve(line, Points(5, 17, 10, 8, 16, 16, 22, 24, 28, 14));
            }
        });

        public static Bitmap Snap(int size) => Draw(size, g =>
        {
            using (var pen = new Pen(Theme.Dim, 1))
            using (var dot = new SolidBrush(Theme.Highlight))
            {
                foreach (int i in new[] { 6, 16, 26 })
                {
                    g.DrawLine(pen, i, 3, i, 29);
                    g.DrawLine(pen, 3, i, 29, i);
                }
                g.FillEllipse(dot, 12, 12, 8, 8);
            }
        });

        /// <summary>Sketch of a problem type on a 140 x 90 area.</summary>
        public static Bitmap Problem(ProblemTypes type, float scale)
        {
            var bitmap = new Bitmap((int)(140 * scale), (int)(90 * scale));
            using (var g = Graphics.FromImage(bitmap))
            using (var pen = new Pen(Theme.Outline, 1.5f))
            using (var face = new SolidBrush(Color.FromArgb(120, Theme.Outline)))
            using (var side = new SolidBrush(Color.FromArgb(50, Theme.Outline)))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.ScaleTransform(scale, scale);
                if (type == ProblemTypes.Axisymmetric)
                {
                    g.FillEllipse(side, 25, 8, 90, 24);
                    g.DrawEllipse(pen, 25, 8, 90, 24);
                    g.DrawEllipse(pen, 52, 15, 36, 10);
                    g.DrawLine(pen, 25, 20, 25, 68);
                    g.DrawLine(pen, 115, 20, 115, 68);
                    g.DrawArc(pen, 25, 56, 90, 24, 0, 180);
                    g.FillRectangle(face, 88, 20, 27, 48); // the section that is drawn
                    g.DrawRectangle(pen, 88, 20, 27, 48);
                    using (var axis = new Pen(Theme.Highlight, 1.4f) { DashStyle = DashStyle.DashDot }) g.DrawLine(axis, 70, 1, 70, 88);
                }
                else
                {
                    float d = type == ProblemTypes.PlaneStress ? 8 : 44; // thin plate or long body
                    var front = Points(20, 34, 74, 34, 74, 80, 20, 80);
                    var top = Points(20, 34, 20 + d, 34 - d * 0.6f, 74 + d, 34 - d * 0.6f, 74, 34);
                    var end = Points(74, 34, 74 + d, 34 - d * 0.6f, 74 + d, 80 - d * 0.6f, 74, 80);
                    g.FillPolygon(side, top); g.DrawPolygon(pen, top);
                    g.FillPolygon(side, end); g.DrawPolygon(pen, end);
                    g.FillPolygon(face, front); g.DrawPolygon(pen, front);
                }
            }
            return bitmap;
        }

        private static PointF[] Points(params float[] xy)
            => Enumerable.Range(0, xy.Length / 2).Select(i => new PointF(xy[2 * i], xy[2 * i + 1])).ToArray();

        // The drawing area is always 32 x 32 units.
        private static Bitmap Draw(int size, Action<Graphics> draw)
        {
            var bitmap = new Bitmap(size, size);
            using (var g = Graphics.FromImage(bitmap))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.ScaleTransform(size / 32f, size / 32f);
                draw(g);
            }
            return bitmap;
        }
    }
}
