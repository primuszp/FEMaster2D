using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace FEMaster.Form.Drawing
{
    /// <summary>
    /// A bitmap whose pixels are written directly. GDI+ needs a call per polygon and cannot
    /// interpolate a color scale, which made large meshes slow.
    /// </summary>
    internal sealed class RasterLayer : IDisposable
    {
        private readonly int[] pixels;
        private GCHandle handle;

        public int Width { get; }
        public int Height { get; }
        public Bitmap Bitmap { get; }

        public RasterLayer(int width, int height)
        {
            Width = width;
            Height = height;
            pixels = new int[width * height];
            handle = GCHandle.Alloc(pixels, GCHandleType.Pinned);
            Bitmap = new Bitmap(width, height, width * 4, PixelFormat.Format32bppPArgb, handle.AddrOfPinnedObject());
        }

        public void Clear() => Array.Clear(pixels, 0, pixels.Length);

        /// <summary>
        /// Fills a triangle with colors looked up from an opaque color scale; va..vc are positions (0..1) on it.
        /// </summary>
        public void FillTriangle(PointF a, PointF b, PointF c, double va, double vb, double vc, int[] scale)
        {
            double det = ((double)b.X - a.X) * ((double)c.Y - a.Y) - ((double)c.X - a.X) * ((double)b.Y - a.Y);
            if (det == 0 || double.IsNaN(det)) return;
            double dvdx = ((vb - va) * ((double)c.Y - a.Y) - (vc - va) * ((double)b.Y - a.Y)) / det;
            double dvdy = ((vc - va) * ((double)b.X - a.X) - (vb - va) * ((double)c.X - a.X)) / det;

            int top = FirstCenter(Math.Min(a.Y, Math.Min(b.Y, c.Y)), Height);
            int bottom = FirstCenter(Math.Max(a.Y, Math.Max(b.Y, c.Y)), Height);
            for (int y = top; y < bottom; y++)
            {
                double yc = y + 0.5, left = double.MaxValue, right = double.MinValue;
                Span(a, b, yc, ref left, ref right);
                Span(b, c, yc, ref left, ref right);
                Span(c, a, yc, ref left, ref right);

                int x = FirstCenter(left, Width), end = FirstCenter(right, Width);
                double v = va + (x + 0.5 - a.X) * dvdx + (yc - a.Y) * dvdy;
                for (int p = y * Width + x; x < end; x++, p++, v += dvdx)
                    pixels[p] = scale[Math.Clamp((int)(v * (scale.Length - 1) + 0.5), 0, scale.Length - 1)];
            }
        }

        // First pixel whose center is at or after the coordinate, limited to the layer.
        private static int FirstCenter(double coordinate, int limit)
            => (int)Math.Clamp(Math.Ceiling(coordinate - 0.5), 0, limit);

        private static void Span(PointF p, PointF q, double y, ref double left, ref double right)
        {
            if (p.Y > q.Y) (p, q) = (q, p); // same result for both triangles at an edge, so no gaps
            if (y < p.Y || y >= q.Y) return;
            double x = p.X + (y - p.Y) * ((double)q.X - p.X) / ((double)q.Y - p.Y);
            left = Math.Min(left, x);
            right = Math.Max(right, x);
        }

        /// <summary>Draws an anti-aliased line one pixel wide.</summary>
        public void DrawLine(PointF from, PointF to, Color color)
        {
            double x0 = from.X, y0 = from.Y, x1 = to.X, y1 = to.Y;
            bool steep = Math.Abs(y1 - y0) > Math.Abs(x1 - x0);
            if (steep) { (x0, y0) = (y0, x0); (x1, y1) = (y1, x1); }
            if (x0 > x1) { (x0, x1) = (x1, x0); (y0, y1) = (y1, y0); }

            double slope = x1 > x0 ? (y1 - y0) / (x1 - x0) : 0;
            int limit = steep ? Height : Width, across = steep ? Width : Height;
            int start = FirstCenter(x0, limit), end = FirstCenter(x1, limit);
            for (int i = start; i < end; i++)
            {
                double y = y0 + (i + 0.5 - x0) * slope - 0.5;
                if (y <= -1 || y >= across) continue;
                int j = (int)Math.Floor(y);
                double part = y - j;
                if (steep) { Blend(j, i, color, 1 - part); Blend(j + 1, i, color, part); }
                else { Blend(i, j, color, 1 - part); Blend(i, j + 1, color, part); }
            }
        }

        private void Blend(int x, int y, Color color, double coverage)
        {
            if ((uint)x >= (uint)Width || (uint)y >= (uint)Height) return;
            ref int pixel = ref pixels[y * Width + x];
            int alpha = (int)(coverage * color.A), rest = 255 - alpha;
            pixel = (alpha + ((pixel >> 24) & 255) * rest / 255) << 24
                  | (color.R * alpha + ((pixel >> 16) & 255) * rest) / 255 << 16
                  | (color.G * alpha + ((pixel >> 8) & 255) * rest) / 255 << 8
                  | (color.B * alpha + (pixel & 255) * rest) / 255;
        }

        public void Dispose()
        {
            Bitmap.Dispose();
            if (handle.IsAllocated) handle.Free();
        }
    }
}
