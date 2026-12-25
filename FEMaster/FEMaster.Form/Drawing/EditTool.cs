using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;
using FEMaster.Core;
using FEMaster.Form.Controls;

namespace FEMaster.Form.Drawing
{
    public enum EditMode
    {
        Select,
        Polygon,
        Rectangle,
        Circle,
        Material,
        Section,
        Fixed,
        FixX,
        FixY,
        Move,
        Force,
        Pressure,
        Infinite,
        Temperature,
        Air
    }

    /// <summary>
    /// Mouse editing: draws outlines, selects and drags nodes and outline points. Also draws the grid and outlines.
    /// </summary>
    public sealed partial class EditTool : Drawable
    {
        private float UiScale => viewport.DeviceDpi / 96f;
        private float HitRadius => 7 * UiScale;
        private const int CircleSides = 32;

        private readonly ModelEditor editor;
        private readonly MeshEntity mesh;
        private readonly Viewport viewport;

        private readonly List<(double X, double Y)> points = new List<(double X, double Y)>();
        private EditMode mode;
        private Point cursor, pressed;
        private bool isPressed, isDragging;
        private (int Contour, int Index)? draggedPoint;
        private int draggedNode = -1, hoverContour = -1;
        private (double X, double Y)[][] contoursOf;
        private (TriangleElement[] Elements, int Nodes) selectionOf;

        public bool ShowGrid { get; set; } = true;
        public bool SnapToGrid { get; set; } = true;

        public EditMode Mode
        {
            get => mode;
            set { mode = value; Cancel(); }
        }

        /// <summary>Selected node indices; the set is replaced, never modified.</summary>
        public HashSet<int> Selection { get; private set; } = new HashSet<int>();

        public int SelectedContour { get; private set; } = -1;

        /// <summary>The line along which results are shown; not a part of the model.</summary>
        public ((double X, double Y) A, (double X, double Y) B)? Section { get; private set; }

        public event Action SectionChanged;
        public event Action SelectionChanged;
        public event Action<string> EditFailed;

        public EditTool(ModelEditor editor, MeshEntity mesh, Viewport viewport)
        {
            this.editor = editor;
            this.mesh = mesh;
            this.viewport = viewport;
            editor.Changed += OnModelChanged;
        }

        #region Commands

        /// <summary>Drops the unfinished shape or drag.</summary>
        public void Cancel()
        {
            points.Clear();
            isPressed = isDragging = false;
            draggedPoint = null;
            draggedNode = -1;
            hover = null;
            hoverContour = -1;
            Invalidate();
        }

        public void SetSection(((double X, double Y) A, (double X, double Y) B)? line)
        {
            Section = line;
            SectionChanged?.Invoke();
            Invalidate();
        }

        public void SelectAll() => Select(Enumerable.Range(0, editor.Model.NodesNo));

        public void DeleteSelection()
        {
            if (SelectedContour >= 0)
                Try(() => editor.RemoveContour(SelectedContour));
            else if (Selection.Count > 0)
                Try(() => editor.Apply(m => m.DeleteNodes(Selection)));
        }

        /// <summary>Runs an edit and reports a rejected one instead of throwing.</summary>
        public bool Try(Action edit)
        {
            try
            {
                edit();
                return true;
            }
            catch (InvalidOperationException exception)
            {
                EditFailed?.Invoke(exception.Message);
                return false;
            }
        }

        public void FinishPolygon()
        {
            if (mode != EditMode.Polygon || points.Count < 3) return;
            AddContour(points.ToArray());
        }

        private void AddContour((double X, double Y)[] contour)
        {
            points.Clear();
            Try(() => editor.SetContours(editor.Model.Contours.Append(contour)));
            Invalidate();
        }

        private void Select(IEnumerable<int> nodes, int contour = -1)
        {
            Selection = nodes.ToHashSet();
            SelectedContour = contour;
            selectionOf = (editor.Model.Elements, editor.Model.NodesNo);
            mesh.SelectedNodes = Selection;
            mesh.SelectedElement = -1;
            SelectionChanged?.Invoke();
            Invalidate();
        }

        private void OnModelChanged()
        {
            // Node indices only stay valid while the mesh topology is the same.
            if (selectionOf != (editor.Model.Elements, editor.Model.NodesNo)) Selection = new HashSet<int>();
            if (!ReferenceEquals(contoursOf, editor.Model.Contours)) SelectedContour = -1; // it stays while its material is edited
            contoursOf = editor.Model.Contours;
            mesh.SelectedNodes = Selection;
            Cancel();
            mesh.UpdateModel(editor.Model);
            SelectionChanged?.Invoke();
        }

        #endregion

        #region Coordinates

        /// <summary>Grid spacing in model units: 1, 2 or 5 times a power of ten, at least 14 pixels at 100% display scaling.</summary>
        public double GridStep
        {
            get
            {
                double raw = 14 * UiScale / viewport.Zoom, power = Math.Pow(10, Math.Floor(Math.Log10(raw)));
                foreach (int factor in new[] { 1, 2, 5 })
                    if (factor * power >= raw) return factor * power;
                return 10 * power;
            }
        }

        public (double X, double Y) Snap(Point location)
        {
            foreach (var contour in editor.Model.Contours)
                foreach (var p in contour)
                    if (Near(p, location)) return p;

            var w = viewport.ScreenToWorld(location);
            return SnapToGrid ? (SnapValue(w.X), SnapValue(w.Y)) : w;
        }

        private double SnapValue(double value)
        {
            // Dividing by the inverse keeps decimal steps exact (0.3, not 0.30000000000000004).
            double step = GridStep;
            double count = Math.Round(value / step) + 0.0; // + 0.0 turns -0 into 0
            return step < 1 ? count / Math.Round(1 / step) : count * step;
        }

        private PointF ToScreen((double X, double Y) p) => viewport.WorldToScreen(p);

        // Position for symbols, lines and text, which are drawn enlarged by the display scaling.
        private PointF ToSymbols((double X, double Y) p) => Unscaled(ToScreen(p));

        private PointF Unscaled(PointF p) => new PointF(p.X / UiScale, p.Y / UiScale);

        private Action<Graphics> Enlarged(Action<Graphics> draw) => g =>
        {
            var state = g.Save();
            g.ScaleTransform(UiScale, UiScale);
            draw(g);
            g.Restore(state);
        };

        private bool Near((double X, double Y) p, Point location)
        {
            var s = ToScreen(p);
            return Math.Abs(s.X - location.X) <= HitRadius && Math.Abs(s.Y - location.Y) <= HitRadius;
        }

        #endregion

        #region Mouse

        public override void OnMouseButtonDown(MouseEventArgs args)
        {
            viewport.Focus();
            if (args.Button != MouseButtons.Left) return;
            cursor = pressed = args.Location;

            if (IsConditionMode(mode))
            {
                PlaceCondition(args.Location);
                return;
            }
            if (mode == EditMode.Material)
            {
                Select(Array.Empty<int>(), OutlineAt(args.Location));
                if (SelectedContour < 0) EditFailed?.Invoke("Click inside an outline.");
                return;
            }
            if (mode != EditMode.Select)
            {
                AddPoint(args);
                return;
            }

            if (args.Clicks == 2)
            {
                SelectEdge(args.Location);
                return;
            }

            isPressed = true;
            draggedPoint = FindContourPoint(args.Location);
            draggedNode = draggedPoint == null ? mesh.FindNode(args.Location, HitRadius) : -1;
        }

        private int OutlineAt(Point location)
        {
            var w = viewport.ScreenToWorld(location);
            return editor.Model.OutlineAt(w.X, w.Y);
        }

        private void AddPoint(MouseEventArgs args)
        {
            var p = Snap(args.Location);
            switch (mode)
            {
                case EditMode.Polygon:
                    if (points.Count >= 3 && (args.Clicks == 2 || Near(points[0], args.Location))) FinishPolygon();
                    else if (points.Count == 0 || points[points.Count - 1] != p) points.Add(p);
                    break;

                case EditMode.Section when points.Count == 1:
                    if (points[0] == p) break;
                    var from = points[0];
                    points.Clear();
                    SetSection((from, p));
                    break;

                case EditMode.Section:
                case EditMode.Rectangle:
                case EditMode.Circle:
                    if (points.Count == 0) points.Add(p);
                    else if (Shape(points[0], p) is { } shape) AddContour(shape);
                    break;
            }
            Invalidate();
        }

        // Outline between two points of the rectangle and circle tools; null if it has no size.
        private (double X, double Y)[] Shape((double X, double Y) a, (double X, double Y) b)
        {
            if (mode == EditMode.Rectangle)
                return a.X == b.X || a.Y == b.Y ? null : new[] { a, (b.X, a.Y), b, (a.X, b.Y) };

            double r = Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Y - a.Y) * (b.Y - a.Y));
            return r == 0 ? null : Enumerable.Range(0, CircleSides)
                .Select(i => 2 * Math.PI * i / CircleSides)
                .Select(t => (a.X + r * Math.Cos(t), a.Y + r * Math.Sin(t))).ToArray();
        }

        public override void OnMouseMove(MouseEventArgs args)
        {
            cursor = args.Location;
            if (isPressed && !isDragging)
                isDragging = Math.Abs(cursor.X - pressed.X) > 3 || Math.Abs(cursor.Y - pressed.Y) > 3;
            if (isDragging || points.Count > 0) Invalidate();
            if (mode == EditMode.Material && OutlineAt(cursor) is var inside && inside != hoverContour)
            {
                hoverContour = inside;
                Invalidate();
            }
            if (IsConditionMode(mode) && args.Button == MouseButtons.None)
            {
                bool wasShown = hover != null;
                hover = FindTarget(cursor);
                if (wasShown || hover != null) Invalidate();
            }
        }

        public override void OnMouseButtonUp(MouseEventArgs args)
        {
            if (args.Button != MouseButtons.Left || !isPressed) return;
            cursor = args.Location;
            bool add = (Control.ModifierKeys & (Keys.Control | Keys.Shift)) != 0;
            var (point, node, dragged) = (draggedPoint, draggedNode, isDragging);
            Cancel();

            if (!dragged) Click(args.Location, add);
            else if (point is { } p) MoveContourPoint(p.Contour, p.Index, Snap(args.Location));
            else if (node >= 0) DragNodes(node);
            else
            {
                var box = Box(pressed, cursor);
                var inside = Enumerable.Range(0, Math.Min(mesh.NodeScreen.Length, editor.Model.NodesNo)).Where(i => ((RectangleF)box).Contains(mesh.NodeScreen[i]));
                Select(add ? Selection.Concat(inside) : inside);
            }
        }

        private void Click(Point location, bool add)
        {
            int node = mesh.FindNode(location, HitRadius);
            if (node >= 0)
            {
                Select(!add ? new[] { node } : Selection.Contains(node) ? Selection.Where(i => i != node) : Selection.Append(node));
                return;
            }

            var edge = FindContourEdge(location);
            if (add && edge == null) return; // a near miss should not drop the selection
            Select(Array.Empty<int>(), edge?.Contour ?? -1);
            if (edge != null) return;
            mesh.SelectedElement = mesh.FindElement(location);
            SelectionChanged?.Invoke();
        }

        // Double click on an outline edge selects the mesh nodes along it.
        private void SelectEdge(Point location)
        {
            if (!(FindContourEdge(location) is { } edge)) return;
            var contour = editor.Model.Contours[edge.Contour];
            PointF a = ToScreen(contour[edge.Index]), b = ToScreen(contour[(edge.Index + 1) % contour.Length]);
            var nodes = Enumerable.Range(0, editor.Model.NodesNo).Where(i =>
                DistanceToSegment(ToScreen((editor.Model.Nodes[i].X, editor.Model.Nodes[i].Y)), a, b) < 0.5).ToList();
            if (nodes.Count > 0) Select((Control.ModifierKeys & (Keys.Control | Keys.Shift)) != 0 ? Selection.Concat(nodes) : nodes);
        }

        private void DragNodes(int node)
        {
            if (!Selection.Contains(node)) Select(new[] { node });
            // The offset is taken on the original shape; only a single node lands exactly on the grid.
            var from = editor.Model.Nodes[node];
            var start = viewport.ScreenToWorld(pressed);
            var end = viewport.ScreenToWorld(cursor);
            double x = from.X + end.X - start.X, y = from.Y + end.Y - start.Y;
            if (SnapToGrid) { x = SnapValue(x); y = SnapValue(y); }
            Try(() => editor.Apply(m => m.MoveNodes(Selection, x - from.X, y - from.Y)));
        }

        /// <summary>Moves an outline point; a generated mesh follows it.</summary>
        public bool MoveContourPoint(int contour, int index, (double X, double Y) target)
        {
            return Try(() => editor.SetContours(editor.Model.Contours.Select((c, i) =>
                i != contour ? c : c.Select((p, k) => k == index ? target : p).ToArray())));
        }

        #endregion

        #region Hit testing

        private (int Contour, int Index)? FindContourPoint(Point location)
            => FindContourItem((c, i) => Near(c[i], location));

        private (int Contour, int Index)? FindContourEdge(Point location)
            => FindContourItem((c, i) => DistanceToSegment(location, ToScreen(c[i]), ToScreen(c[(i + 1) % c.Length])) <= HitRadius);

        /// <summary>The outline point at exactly this position, if any.</summary>
        public (int Contour, int Index)? ContourPointAt(double x, double y)
            => FindContourItem((c, i) => c[i] == (x, y));

        private (int Contour, int Index)? FindContourItem(Func<(double X, double Y)[], int, bool> match)
        {
            for (int c = 0; c < editor.Model.Contours.Length; c++)
                for (int i = 0; i < editor.Model.Contours[c].Length; i++)
                    if (match(editor.Model.Contours[c], i)) return (c, i);
            return null;
        }

        private static double DistanceToSegment(PointF p, PointF a, PointF b)
        {
            double dx = b.X - a.X, dy = b.Y - a.Y, length2 = dx * dx + dy * dy;
            double t = length2 > 0 ? Math.Clamp(((p.X - a.X) * dx + (p.Y - a.Y) * dy) / length2, 0, 1) : 0;
            double x = a.X + t * dx - p.X, y = a.Y + t * dy - p.Y;
            return Math.Sqrt(x * x + y * y);
        }

        private static Rectangle Box(Point a, Point b)
            => Rectangle.FromLTRB(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Max(a.X, b.X), Math.Max(a.Y, b.Y));

        #endregion

        #region Drawing

        public override void Draw(Canvas canvas)
        {
            if (ShowGrid) canvas.Add(-2, DrawGrid);
            if (editor.Model.ProblemType == ProblemTypes.Axisymmetric) canvas.Add(-1, Enlarged(DrawAxis));
            canvas.Add(1, Enlarged(DrawOutlines));
            canvas.Add(2, Enlarged(DrawConditions));
            if (editor.Model.Contours.Length == 0 && editor.Model.NodesNo == 0 && points.Count == 0) canvas.Add(1, Enlarged(DrawWelcome));
        }

        // What to do with an empty drawing.
        private void DrawWelcome(Graphics g)
        {
            string[] lines = { "Draw the body with Polygon, Rectangle or Circle,", "then add supports and loads, and press Mesh and Run.", "File > Pavement... builds a layered road or ground, Open loads a model." };
            for (int i = 0; i < lines.Length; i++)
                Glyphs.Label(g, lines[i], new PointF(viewport.Width / UiScale / 2, viewport.Height / UiScale / 2 + (i - 1) * 20), i < 2 ? Theme.Text : Theme.Dim);
        }

        private void DrawGrid(Graphics g)
        {
            double step = GridStep;
            var from = viewport.ScreenToWorld(new PointF(0, viewport.Height));
            using (var minor = new Pen(Color.FromArgb(36, 40, 46)))
            using (var major = new Pen(Color.FromArgb(52, 57, 66)))
            {
                for (long i = (long)Math.Ceiling(from.X / step); ; i++)
                {
                    float x = ToScreen((i * step, 0)).X;
                    if (x > viewport.Width) break;
                    g.DrawLine(i % 10 == 0 ? major : minor, x, 0, x, viewport.Height);
                }
                for (long i = (long)Math.Ceiling(from.Y / step); ; i++)
                {
                    float y = ToScreen((0, i * step)).Y;
                    if (y < 0) break;
                    g.DrawLine(i % 10 == 0 ? major : minor, 0, y, viewport.Width, y);
                }
            }
        }

        // Axis of revolution; nothing may be drawn on its left.
        private void DrawAxis(Graphics g)
        {
            float x = Math.Clamp(ToSymbols((0, 0)).X, -10, viewport.Width / UiScale + 10);
            using (var shade = new SolidBrush(Color.FromArgb(120, 0, 0, 0)))
            using (var pen = new Pen(Theme.Highlight, 2) { DashStyle = DashStyle.DashDot })
            {
                if (x > 0) g.FillRectangle(shade, 0, 0, x, viewport.Height / UiScale);
                g.DrawLine(pen, x, 0, x, viewport.Height / UiScale);
            }
            Glyphs.Label(g, "axis of revolution", new PointF(x + 62, viewport.Height / UiScale - 16), Theme.Highlight);
        }

        private void DrawOutlines(Graphics g)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var pen = new Pen(Theme.Outline, 1.6f))
            using (var selected = new Pen(Theme.Highlight, 2.6f))
            using (var preview = new Pen(Theme.Highlight, 1.6f) { DashStyle = DashStyle.Dash })
            using (var corner = new SolidBrush(Theme.Outline))
            {
                for (int c = 0; c < editor.Model.Contours.Length; c++)
                {
                    var screen = editor.Model.Contours[c].Select(ToSymbols).ToArray();
                    if (editor.Model.ElementsNo == 0 && Array.FindIndex(editor.Model.Regions, r => r.Contour == c) is >= 0 and var region)
                        using (var fill = new SolidBrush(Color.FromArgb(120, Theme.RegionFill(region)))) g.FillPolygon(fill, screen);
                    g.DrawPolygon(c == SelectedContour || c == hoverContour ? selected : pen, screen);
                    foreach (var p in screen) g.FillRectangle(corner, p.X - 2, p.Y - 2, 4, 4);
                }

                using (var border = new Pen(Theme.Outline, 1.2f) { DashStyle = DashStyle.Dash })
                {
                    foreach (var layer in editor.Model.Layers)
                    {
                        foreach (var (a, b) in editor.Model.LayerLines(layer.Top))
                            DrawDashed(g, border, ToSymbols(a), ToSymbols(b));
                    }
                }

                if (Section is { } line)
                {
                    PointF a = ToSymbols(line.A), b = ToSymbols(line.B);
                    using (var cut = new Pen(Theme.Highlight, 2)) g.DrawLine(cut, a, b);
                    Glyphs.Label(g, "A", new PointF(a.X, a.Y - 12), Theme.Highlight);
                    Glyphs.Label(g, "B", new PointF(b.X, b.Y + 12), Theme.Highlight);
                }

                if (points.Count > 0)
                {
                    var target = Snap(cursor);
                    if (mode is EditMode.Polygon or EditMode.Section)
                        DrawDashed(g, preview, points.Append(target).Select(ToSymbols).ToArray());
                    else if (Shape(points[0], target) is { } shape)
                        DrawDashed(g, preview, shape.Append(shape[0]).Select(ToSymbols).ToArray());
                }

                if (!isDragging) return;
                if (draggedPoint is { } d)
                {
                    var c = editor.Model.Contours[d.Contour];
                    DrawDashed(g, preview,
                        ToSymbols(c[(d.Index + c.Length - 1) % c.Length]), ToSymbols(Snap(cursor)), ToSymbols(c[(d.Index + 1) % c.Length]));
                }
                else if (draggedNode >= 0) g.DrawLine(preview, Unscaled(mesh.NodeScreen[draggedNode]), Unscaled(cursor));
                else
                {
                    var box = Box(pressed, cursor);
                    g.DrawRectangle(preview, box.X / UiScale, box.Y / UiScale, box.Width / UiScale, box.Height / UiScale);
                }
            }
        }

        // GDI+ works through every dash, also those far outside the window, so only the visible part is drawn.
        private void DrawDashed(Graphics g, Pen pen, params PointF[] line)
        {
            for (int i = 1; i < line.Length; i++)
            {
                PointF a = line[i - 1], b = line[i];
                double dx = (double)b.X - a.X, dy = (double)b.Y - a.Y, from = 0, to = 1;
                Limit(a.X, dx, viewport.Width / UiScale);
                Limit(a.Y, dy, viewport.Height / UiScale);
                if (from < to) g.DrawLine(pen, (float)(a.X + from * dx), (float)(a.Y + from * dy), (float)(a.X + to * dx), (float)(a.Y + to * dy));

                void Limit(double start, double delta, double size)
                {
                    const double margin = 10;
                    if (delta == 0) { if (start < -margin || start > size + margin) to = -1; return; }
                    double t0 = (-margin - start) / delta, t1 = (size + margin - start) / delta;
                    from = Math.Max(from, Math.Min(t0, t1));
                    to = Math.Min(to, Math.Max(t0, t1));
                }
            }
        }

        #endregion
    }
}
