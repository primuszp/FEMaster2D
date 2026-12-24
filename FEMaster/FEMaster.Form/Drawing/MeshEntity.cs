using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using FEMaster.Core;

namespace FEMaster.Form.Drawing
{
    public class MeshEntity : Drawable, IDisposable
    {
        private static readonly int[] UndeformedFill = { Theme.MeshFill.ToArgb() };
        private static readonly int[] DeformedFill = { Color.Turquoise.ToArgb() };

        private Model model;
        private RasterLayer layer;
        private float uiScale = 1;
        private object layerKey;
        private (object, object) edgesOf;
        private (int A, int B)[] edges;

        public ResultType ShowResult    { get; set; } = ResultType.VonMises;
        public double DeformationZoom   { get; set; } = 1.0;
        public bool ShowUndeformed      { get; set; } = true;
        public bool ShowDeformed        { get; set; } = true;
        public bool ShowNodeNumbers     { get; set; } = false;
        public bool ShowElementEdges    { get; set; } = true;

        /// <summary>Highlighted nodes. Assign a new set to change it.</summary>
        public IReadOnlyCollection<int> SelectedNodes { get; set; } = Array.Empty<int>();

        public int SelectedElement { get; set; } = -1;

        /// <summary>Screen position of the nodes as last drawn, then of their copies where materials slide.</summary>
        public PointF[] NodeScreen { get; private set; } = Array.Empty<PointF>();

        private bool DrawsDeformed => model.HasResults && ShowDeformed;

        public MeshEntity(Model model) { this.model = model; }

        public void UpdateModel(Model m)
        {
            if (!ReferenceEquals(m.Elements, model.Elements)) SelectedElement = -1;
            if (m.NodesNo != model.NodesNo) NodeScreen = Array.Empty<PointF>(); // until the next drawing
            model = m;
            Invalidate();
        }

        /// <param name="visible">Size of the part in view; the body may be much larger.</param>
        public void AutoScaleDeformationZoom(double visible = double.PositiveInfinity)
        {
            if (!model.HasResults) return;
            double maxDisp = model.TimeSteps.Max(s => s.LargestDisplacement); // one scale for all moments
            double span = Math.Max(
                model.Nodes.Max(n => n.X) - model.Nodes.Min(n => n.X),
                model.Nodes.Max(n => n.Y) - model.Nodes.Min(n => n.Y));
            DeformationZoom = maxDisp > 0 ? Math.Min(span, visible) * 0.05 / maxDisp : 1;
        }

        public override void Draw(Canvas canvas)
        {
            canvas.Add(0, g =>
            {
                if (canvas.ViewSize.Width < 1 || canvas.ViewSize.Height < 1) return;

                // Everything the picture depends on; mouse movement alone changes none of it.
                var key = ((canvas.ViewKey, canvas.UiScale), model, model.Deformations, SelectedNodes, SelectedElement,
                    (ShowResult, DeformationZoom, ShowUndeformed, ShowDeformed, ShowNodeNumbers, ShowElementEdges));
                if (!key.Equals(layerKey))
                {
                    RenderLayer(canvas);
                    layerKey = key;
                }
                g.DrawImageUnscaled(layer.Bitmap, 0, 0);
            });
        }

        private void RenderLayer(Canvas canvas)
        {
            if (layer == null || layer.Width != canvas.ViewSize.Width || layer.Height != canvas.ViewSize.Height)
            {
                layer?.Dispose();
                layer = new RasterLayer(canvas.ViewSize.Width, canvas.ViewSize.Height);
            }
            layer.Clear();

            var original = Project(canvas, 0);
            NodeScreen = DrawsDeformed ? Project(canvas, DeformationZoom) : original;

            if (ShowUndeformed)
            {
                var fills = model.Regions.Select((_, i) => new[] { Theme.RegionFill(i).ToArgb() }).ToArray();
                FillMesh(original, null, UndeformedFill, fills);
                DrawEdges(original, Theme.MeshLine);
            }

            double min = 0, max = 0;
            bool hasScale = model.HasResults && ShowResult != ResultType.None;
            if (hasScale || DrawsDeformed)
            {
                var values = hasScale ? model.GetCornerValues(ShowResult, out min, out max) : null;
                if (DrawsDeformed)
                {
                    if (values != null)
                        for (int i = 0; i < values.Length; i++) values[i] = max > min ? (values[i] - min) / (max - min) : 0.5;
                    FillMesh(NodeScreen, values, values == null ? DeformedFill : ColorMap.Scale);
                    if (ShowElementEdges) DrawEdges(NodeScreen, Color.FromArgb(150, 60, 60, 60));
                }
            }

            using (var g = Graphics.FromImage(layer.Bitmap))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.ScaleTransform(uiScale = canvas.UiScale, uiScale);
                if (SelectedElement >= 0) DrawSelectedElement(g);
                DrawSupports(g);
                DrawLoads(g);
                DrawSelectedNodes(g);
                if (ShowNodeNumbers) DrawNodeNumbers(g);
                if (hasScale) DrawColorBar(g, min, max);
            }
        }

        private PointF[] Project(Canvas canvas, double zoom)
        {
            var points = new PointF[model.EntriesNo];
            for (int i = 0; i < points.Length; i++)
            {
                var node = model.Nodes[model.Split?.OriginOf(i) ?? i];
                points[i] = canvas.WorldToScreen((node.X + model.GetDeformationX(i) * zoom, node.Y + model.GetDeformationY(i) * zoom));
            }
            return points;
        }

        private void FillMesh(PointF[] points, double[] corners, int[] scale, int[][] regions = null)
        {
            for (int i = 0; i < model.ElementsNo; i++)
            {
                int a = model.EntryOf(i * 3), b = model.EntryOf(i * 3 + 1), c = model.EntryOf(i * 3 + 2);
                int region = regions?.Length > 0 ? model.MaterialOf(i) - model.Layers.Length - 1 : -1;
                if (corners == null) layer.FillTriangle(points[a], points[b], points[c], 0, 0, 0, region >= 0 ? regions[region] : scale);
                else layer.FillTriangle(points[a], points[b], points[c], corners[i * 3], corners[i * 3 + 1], corners[i * 3 + 2], scale);
            }
        }

        private void DrawEdges(PointF[] points, Color color)
        {
            if (edgesOf != (model.Elements, model.Split))
            {
                // each inner edge is drawn once, not once per element
                var unique = new HashSet<(int, int)>();
                for (int i = 0; i < model.ElementsNo * 3; i += 3)
                {
                    Add(model.EntryOf(i), model.EntryOf(i + 1));
                    Add(model.EntryOf(i + 1), model.EntryOf(i + 2));
                    Add(model.EntryOf(i + 2), model.EntryOf(i));
                }
                edges = unique.ToArray();
                edgesOf = (model.Elements, model.Split);

                void Add(int a, int b) => unique.Add(a < b ? (a, b) : (b, a));
            }
            foreach (var (a, b) in edges) layer.DrawLine(points[a], points[b], color);
        }

        // Position of a node for symbols and text, which are drawn enlarged by the display scaling.
        private PointF SymbolAt(int node) => new PointF(NodeScreen[node].X / uiScale, NodeScreen[node].Y / uiScale);

        private bool IsVisible(PointF p) => p.X > -40 && p.Y > -40 && p.X < layer.Width / uiScale + 40 && p.Y < layer.Height / uiScale + 40;

        // ── Hit testing ──────────────────────────────────────────────────────

        public int FindElement(PointF p)
        {
            if (NodeScreen.Length != model.EntriesNo) return -1;
            for (int i = model.ElementsNo - 1; i >= 0; i--)
            {
                PointF a = NodeScreen[model.EntryOf(i * 3)], b = NodeScreen[model.EntryOf(i * 3 + 1)], c = NodeScreen[model.EntryOf(i * 3 + 2)];
                if (PointInTriangle(p.X, p.Y, a.X, a.Y, b.X, b.Y, c.X, c.Y)) return i;
            }
            return -1;
        }

        /// <summary>Nearest node within the given number of pixels, or -1.</summary>
        public int FindNode(PointF p, float radius)
        {
            int best = -1;
            float limit = radius * radius;
            for (int i = 0; i < Math.Min(NodeScreen.Length, model.NodesNo); i++)
            {
                float dx = NodeScreen[i].X - p.X, dy = NodeScreen[i].Y - p.Y;
                if (dx * dx + dy * dy > limit) continue;
                limit = dx * dx + dy * dy;
                best = i;
            }
            return best;
        }

        private static bool PointInTriangle(double px, double py,
            double ax, double ay, double bx, double by, double cx, double cy)
        {
            double d1 = Cross(px, py, ax, ay, bx, by);
            double d2 = Cross(px, py, bx, by, cx, cy);
            double d3 = Cross(px, py, cx, cy, ax, ay);
            bool hasNeg = d1 < 0 || d2 < 0 || d3 < 0;
            bool hasPos = d1 > 0 || d2 > 0 || d3 > 0;
            return !(hasNeg && hasPos);
        }

        private static double Cross(double px, double py,
            double ax, double ay, double bx, double by)
            => (px - bx) * (ay - by) - (ax - bx) * (py - by);

        // ── Supports and loads of single nodes ───────────────────────────────

        private void DrawSupports(Graphics g)
        {
            // Every supported node gets a dot; symbols that would cover each other are left out.
            var taken = new HashSet<(int, int, int, int)>();
            using (var dot = new SolidBrush(Theme.Support))
            {
                foreach (var s in model.Supports)
                {
                    var p = SymbolAt(s.NodeNo - 1);
                    if (!IsVisible(p)) continue;
                    g.FillEllipse(dot, p.X - 2.5f, p.Y - 2.5f, 5, 5);
                    if (!taken.Add(((int)p.X / 16, (int)p.Y / 16, s.RestraintX, s.RestraintY))) continue;
                    if (s.RestraintY == 1) Glyphs.Support(g, p, new PointF(0, 1), s.RestraintX != 1, Theme.Support, 0.85f);
                    else if (s.RestraintX == 1) Glyphs.Support(g, p, new PointF(-1, 0), true, Theme.Support, 0.85f);
                }
            }
        }

        private void DrawLoads(Graphics g)
        {
            foreach (var l in model.PointLoads)
            {
                var p = SymbolAt(l.NodeNo - 1);
                double size = Math.Sqrt(l.Fx * l.Fx + l.Fy * l.Fy);
                if (size == 0 || !IsVisible(p)) continue;
                var along = new PointF((float)(l.Fx / size), (float)(-l.Fy / size));
                Glyphs.Arrow(g, Glyphs.Along(p, along, -26), along, 26, Theme.Load);
            }
        }

        // ── Selection and numbers ────────────────────────────────────────────

        private void DrawSelectedElement(Graphics g)
        {
            var pts = Enumerable.Range(SelectedElement * 3, 3).Select(i => SymbolAt(model.EntryOf(i))).ToArray();
            using (var fill = new SolidBrush(Color.FromArgb(80, 255, 220, 0)))
            using (var pen  = new Pen(Color.Gold, 2f))
            {
                g.FillPolygon(fill, pts);
                g.DrawPolygon(pen, pts);
            }
        }

        private void DrawSelectedNodes(Graphics g)
        {
            foreach (int i in SelectedNodes)
            {
                var p = SymbolAt(i);
                if (!IsVisible(p)) continue;
                g.FillRectangle(Brushes.Gold, p.X - 3, p.Y - 3, 6, 6);
                g.DrawRectangle(Pens.Black, p.X - 3, p.Y - 3, 6, 6);
            }
        }

        private void DrawNodeNumbers(Graphics g)
        {
            // One label per cell: overlapping numbers are unreadable and slow to draw.
            const int cellW = 26, cellH = 12;
            var taken = new HashSet<(int, int)>();
            using (var font  = new Font("Segoe UI", 10, GraphicsUnit.Pixel))
            using (var brush = new SolidBrush(Theme.Highlight))
            {
                for (int i = 0; i < model.NodesNo; i++)
                {
                    var pt = SymbolAt(i);
                    if (!IsVisible(pt) || !taken.Add(((int)pt.X / cellW, (int)pt.Y / cellH))) continue;
                    g.DrawString(model.Nodes[i].NodeNo.ToString(), font, brush, new PointF(pt.X + 3, pt.Y + 2));
                }
            }
        }

        // ── Colorbar ──────────────────────────────────────────────────────────

        private void DrawColorBar(Graphics g, double min, double max)
        {
            const int x1 = 20, x2 = 40, yTop = 50, yBottom = 300;
            const int barH = yBottom - yTop;
            int last = ColorMap.Scale.Length - 1;
            string name = Names.Of(ShowResult, model);
            var labels = Enumerable.Range(0, 5).Select(i => (max - (max - min) * i / 4).ToString("G4")).ToArray();

            // readable on every color of the body
            using (var font = new Font("Segoe UI", 11.3f, GraphicsUnit.Pixel))
            using (var back = new SolidBrush(Color.FromArgb(210, Theme.Panel)))
            {
                float width = Math.Max(g.MeasureString(name, font).Width - 3, x2 + 6 - x1 + labels.Max(l => g.MeasureString(l, font).Width));
                g.FillRectangle(back, x1 - 10, yTop - 32, width + 20, barH + 50);
            }

            for (int y = 0; y <= barH; y++)
                using (var brush = new SolidBrush(Color.FromArgb(ColorMap.Scale[last - y * last / barH])))
                    g.FillRectangle(brush, x1, yTop + y, x2 - x1, 1);

            using (var font = new Font("Segoe UI", 11.3f, GraphicsUnit.Pixel))
            {
                g.DrawString(name, font, Brushes.White, new PointF(x1 - 3, yTop - 24));
                for (int i = 0; i <= 4; i++)
                {
                    int y = yTop + barH * i / 4;
                    g.DrawLine(Pens.White, x2, y, x2 + 4, y);
                    g.DrawString(labels[i], font, Brushes.White, new PointF(x2 + 6, y - 8));
                }
            }
        }

        public void Dispose() => layer?.Dispose();
    }
}
