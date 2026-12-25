using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using FEMaster.Core;

namespace FEMaster.Form.Drawing
{
    // Supports and loads: point at an edge or corner, click, done.
    public sealed partial class EditTool
    {
        // Outlines of a mesh that was not generated here
        private Model outlinesOf;
        private (double X, double Y)[][] meshOutlines;

        private Condition hover;

        /// <summary>Asks for the components of a load; null means cancelled. The condition holds the present values.</summary>
        public Func<Condition, Condition> AskLoad { get; set; }

        /// <summary>Condition that is drawn highlighted.</summary>
        public Condition SelectedCondition { get; set; }

        /// <summary>
        /// True if supports and loads can stay attached to the drawing. An imported mesh has no drawing,
        /// so there they are put on the nodes along the edge.
        /// </summary>
        private bool HasDrawing => editor.Model.IsMeshGenerated || editor.Model.ElementsNo == 0;

        private (double X, double Y)[][] Outlines
        {
            get
            {
                var m = editor.Model;
                if (HasDrawing) return m.Contours;
                if (!ReferenceEquals(outlinesOf?.Elements, m.Elements) || !ReferenceEquals(outlinesOf.Nodes, m.Nodes))
                {
                    meshOutlines = m.MeshOutlines().ToArray();
                    outlinesOf = m;
                }
                return meshOutlines;
            }
        }

        // An edge with material on both sides has no surface to act on.
        private bool IsFree((double X, double Y) a, (double X, double Y) b) => !HasDrawing || editor.Model.FreeParts(a, b).Any();

        private static bool IsConditionMode(EditMode mode) => mode >= EditMode.Fixed;

        // What a click with the current tool would create at this place; null if there is nothing to attach it to.
        private Condition FindTarget(Point location)
        {
            var (kind, x, y) = mode switch
            {
                EditMode.Fixed => (ConditionKind.Support, 1, 1),
                EditMode.FixX => (ConditionKind.Support, 1, 0),
                EditMode.FixY => (ConditionKind.Support, 0, 1),
                EditMode.Move => (ConditionKind.Support, 0, 0), // the directions come with the values
                EditMode.Force => (ConditionKind.Force, 0, 0),
                EditMode.Infinite => (ConditionKind.Infinite, 1, 0),
                EditMode.Temperature => (ConditionKind.Temperature, 0, 1),
                EditMode.Air => (ConditionKind.HeatExchange, 0, 0),
                _ => (ConditionKind.Pressure, 0, 0)
            };
            var outlines = Outlines;

            if (kind is ConditionKind.Support or ConditionKind.Force)
                for (int c = 0; c < outlines.Length; c++)
                    for (int i = 0; i < outlines[c].Length; i++)
                        if (Near(outlines[c][i], location) && MeshGenerator.IsCorner(outlines[c], i)) return new Condition(kind, c, i, 0, x, y);

            double best = HitRadius + 3 * UiScale;
            Condition found = null;
            for (int c = 0; c < outlines.Length; c++)
            {
                for (int i = 0; i < outlines[c].Length; i++)
                {
                    double distance = DistanceToSegment(location, ToScreen(outlines[c][i]), ToScreen(outlines[c][(i + 1) % outlines[c].Length]));
                    if (distance >= best || !IsFree(outlines[c][i], outlines[c][(i + 1) % outlines[c].Length])) continue;
                    best = distance;
                    found = new Condition(kind, c, i, 1, x, y);
                }
            }
            if (found == null) return null;
            var (first, count) = SmoothRun(outlines[found.Contour], found.First);
            return found with { First = first, Count = count };
        }

        // A straight side of an imported mesh and a drawn circle are both many short edges that act as one.
        private static (int First, int Count) SmoothRun((double X, double Y)[] outline, int edge)
        {
            int n = outline.Length, first = edge, count = 1;
            while (count < n && !MeshGenerator.IsCorner(outline, first)) { first = (first + n - 1) % n; count++; }
            while (count < n && !MeshGenerator.IsCorner(outline, (first + count) % n)) count++;
            return count == n && !MeshGenerator.IsCorner(outline, first) ? (0, n) : (first, count);
        }

        private Condition Existing(Condition target)
            => HasDrawing ? editor.Model.Conditions.FirstOrDefault(target.Replaces) : null;

        private void PlaceCondition(Point location)
        {
            var target = FindTarget(location);
            if (target == null)
            {
                EditFailed?.Invoke(Outlines.Length == 0 ? "Draw an outline first." : "Click an edge or a corner of the outline.");
                return;
            }
            if (!HasValue(target) && mode != EditMode.Move)
            {
                bool remove = IsPlaced(target);
                SetCondition(remove ? target with { X = 0, Y = 0 } : target);
            }
            else EditCondition(Existing(target) is { } present && present.Kind == target.Kind ? present : target);
        }

        private static bool IsLoad(Condition c) => c.Kind == ConditionKind.Force || c.Kind == ConditionKind.Pressure;

        private static bool HasValue(Condition c) => IsLoad(c) || c.IsHeat;

        // A second click with the same support tool takes the support away.
        private bool IsPlaced(Condition support)
        {
            if (HasDrawing) return Existing(support) == support;
            if (support.Kind == ConditionKind.Infinite) return false;
            var m = editor.Model;
            var fix = m.Supports.ToLookup(s => s.NodeNo - 1);
            return m.NodesOn(Outlines[support.Contour], support.First, support.Count).All(n =>
                fix[n].Any(s => s.RestraintX == 1) == (support.X != 0) && fix[n].Any(s => s.RestraintY == 1) == (support.Y != 0));
        }

        /// <summary>Asks for new values of a load, temperature or support and stores them; zero removes the load.</summary>
        public void EditCondition(Condition load)
        {
            if (load.Kind != ConditionKind.Infinite && AskLoad?.Invoke(load) is { } value)
                SetCondition(value);
        }

        public void SetCondition(Condition c)
        {
            Try(() => editor.Apply(m =>
            {
                if (HasDrawing) { m.SetCondition(c); return; }
                if (c.Kind == ConditionKind.Infinite || c.IsHeat || c.IsMoved)
                    throw new InvalidOperationException("This needs a drawn outline; this mesh was imported without one.");
                var outline = Outlines[c.Contour];
                if (c.Kind == ConditionKind.Support) m.SetSupport(m.NodesOn(outline, c.First, c.Count), c.X != 0, c.Y != 0);
                else m.SetLoads(m.ForcesOn(outline, c.First, c.Count, c.Kind, c.X, c.Y));
            }));
        }

        #region Drawing

        private void DrawConditions(Graphics g)
        {
            foreach (var c in editor.Model.Conditions) DrawCondition(g, editor.Model.Contours, c, c == SelectedCondition);
            if (editor.Model.HasTwoWheels) DrawSecondWheel(g);
            if (hover == null) return;

            DrawCondition(g, Outlines, hover, true);
            var (x, y) = Names.Axes(editor.Model);
            string action = hover.Kind switch
            {
                ConditionKind.Force => "Click to set the force",
                ConditionKind.Pressure => "Click to set the pressure",
                ConditionKind.Temperature => "Click to set the temperature",
                ConditionKind.HeatExchange => "Click to set the air beside the edge",
                ConditionKind.Infinite => IsPlaced(hover) ? "Click to end the ground here" : "Click to continue to infinity",
                _ when mode == EditMode.Move => "Click to set the displacement",
                _ when IsPlaced(hover) => "Click to remove the support",
                _ => hover.X != 0 && hover.Y != 0 ? "Click to fix" : "Click to fix in " + (hover.X != 0 ? x : y)
            };
            Glyphs.Label(g, action, new PointF(cursor.X / UiScale, cursor.Y / UiScale + 56), Theme.Highlight);
        }

        // The loads on level edges, repeated around the center of the second wheel.
        private void DrawSecondWheel(Graphics g)
        {
            double center = editor.Model.WheelSpacing;
            foreach (var c in editor.Model.Conditions)
            {
                var outline = editor.Model.Contours[c.Contour];
                var (a, b) = (outline[c.First], outline[(c.First + 1) % outline.Length]);
                if (!IsLoad(c) || c.Count != 1 || a.Y != b.Y) continue;

                double inner = Math.Min(a.X, b.X), outer = Math.Max(a.X, b.X);
                var parts = inner == 0 ? new[] { (From: center - outer, To: center + outer) }
                    : new[] { (From: center - outer, To: center - inner), (From: center + inner, To: center + outer) };
                // a triangle below the edge tells the drawing where the ground is
                foreach (var (from, to) in parts)
                    DrawCondition(g, new[] { new[] { (to, a.Y), (from, a.Y), (center, a.Y - outer) } }, c with { Contour = 0, First = 0 }, false);
            }
        }

        private void DrawCondition(Graphics g, (double X, double Y)[][] outlines, Condition c, bool highlight)
        {
            var outline = outlines[c.Contour];
            var color = IsLoad(c) ? Theme.Load : c.IsHeat ? Theme.Heat : Theme.Support;
            var stations = c.IsPoint
                ? new List<(PointF P, PointF Out)> { (ToSymbols(outline[c.First]), OutwardAt(outlines, outline[c.First], c)) }
                : Stations(outlines, c);

            if (!c.IsPoint)
                using (var line = new Pen(highlight ? Theme.Highlight : color, highlight ? 4 : 2.4f))
                    g.DrawLines(line, Enumerable.Range(c.First, c.Count + 1).Select(i => ToSymbols(outline[i % outline.Length])).ToArray());
            else if (highlight)
                using (var ring = new Pen(Theme.Highlight, 2.5f))
                    g.DrawEllipse(ring, stations[0].P.X - 8, stations[0].P.Y - 8, 16, 16);

            switch (c.Kind)
            {
                case ConditionKind.Support when c.X != 0 && c.Y != 0:
                    if (c.IsPoint) Glyphs.Support(g, stations[0].P, new PointF(0, Sign(stations[0].Out.Y, 1)), false, color);
                    else
                        for (int i = c.First; i < c.First + c.Count; i++)
                        {
                            var (a, b) = (outline[i % outline.Length], outline[(i + 1) % outline.Length]);
                            Glyphs.Ground(g, ToSymbols(a), ToSymbols(b), Outward(outlines, a, b), color);
                        }
                    break;

                case ConditionKind.Support when !c.IsEmpty:
                    foreach (var (p, o) in stations)
                        Glyphs.Support(g, p, c.X != 0 ? new PointF(Sign(o.X, -1), 0) : new PointF(0, Sign(o.Y, 1)), true, color);
                    break;

                case ConditionKind.Infinite:
                    foreach (var (p, o) in stations) Glyphs.Arrow(g, Glyphs.Along(p, o, 3), o, 16, color, 0.8f);
                    Label("∞", 30);
                    break;

                case ConditionKind.Temperature when c != hover:
                    Label($"T = {c.X:G4}{Curve()}", 14, 0.25);
                    break;

                case ConditionKind.HeatExchange when !c.IsEmpty:
                    Label(Names.AirOf(c, editor.Model), 14, 0.25);
                    break;

                case ConditionKind.Force when !c.IsEmpty:
                    double size = Math.Sqrt(c.X * c.X + c.Y * c.Y);
                    var along = new PointF((float)(c.X / size), (float)(-c.Y / size));
                    float length = c.IsPoint ? 44 : 30;
                    foreach (var (p, o) in stations)
                    {
                        // Pulling arrows start on the edge, pushing ones end on it, and sliding ones run beside it.
                        float pull = along.X * o.X + along.Y * o.Y;
                        var tail = pull > 0.1f ? p : Glyphs.Along(p, along, -length);
                        if (!c.IsPoint && Math.Abs(pull) <= 0.1f) tail = Glyphs.Along(Glyphs.Along(p, along, -length / 2), o, 9);
                        Glyphs.Arrow(g, tail, along, length, color);
                    }
                    Label($"F = {size:G4}{Curve()}", 46);
                    break;

                case ConditionKind.Pressure when !c.IsEmpty:
                    foreach (var (p, o) in stations)
                    {
                        if (c.X > 0) Glyphs.Arrow(g, Glyphs.Along(p, o, 24), new PointF(-o.X, -o.Y), 24, color);
                        else Glyphs.Arrow(g, p, o, 24, color);
                    }
                    Label($"p = {c.X:G4}{Curve()}", 38);
                    break;
            }

            if (c.IsMoved)
            {
                double move = Math.Sqrt(c.MoveX * c.MoveX + c.MoveY * c.MoveY);
                var (p, o) = stations[stations.Count / 2];
                var along = new PointF((float)(c.MoveX / move), (float)(-c.MoveY / move));
                Glyphs.Arrow(g, along.X * o.X + along.Y * o.Y < 0 ? Glyphs.Along(p, along, -34) : p, along, 34, Theme.Highlight);
                Label($"u = {move:G4}{Curve()}", 46);
            }

            string Curve() => c.Curve > 0 ? " × " + editor.Model.Curves[c.Curve - 1].Name : "";

            // a temperature often shares its edge with a load, so its label is not in the middle
            void Label(string text, float distance, double at = 0.5)
            {
                var (p, o) = stations[(int)(stations.Count * at)];
                Glyphs.Label(g, text, Glyphs.Along(p, o, distance + 18 * Math.Abs(o.X)), color); // labels are wider than high
            }
        }

        private static float Sign(float value, float ifZero) => Math.Abs(value) < 0.01f ? ifZero : Math.Sign(value);

        // Evenly spaced points along the edges, with the direction that leads out of the material.
        private List<(PointF P, PointF Out)> Stations((double X, double Y)[][] outlines, Condition c)
        {
            var outline = outlines[c.Contour];
            var edges = Enumerable.Range(c.First, c.Count).Select(i =>
            {
                var (a, b) = (outline[i % outline.Length], outline[(i + 1) % outline.Length]);
                PointF p = ToSymbols(a), q = ToSymbols(b);
                double dx = q.X - p.X, dy = q.Y - p.Y;
                return (P: p, Q: q, Length: Math.Sqrt(dx * dx + dy * dy), Out: Outward(outlines, a, b));
            }).ToList();

            double total = edges.Sum(e => e.Length);
            int count = (int)Math.Clamp(total / 34, 1, 60);
            var stations = new List<(PointF, PointF)>();
            double start = 0;
            foreach (var e in edges)
            {
                for (; stations.Count < count; )
                {
                    double t = ((stations.Count + 0.5) * total / count - start) / e.Length;
                    if (!(t <= 1)) break;
                    stations.Add((new PointF((float)(e.P.X + t * (e.Q.X - e.P.X)), (float)(e.P.Y + t * (e.Q.Y - e.P.Y))), e.Out));
                }
                start += e.Length;
            }
            if (stations.Count == 0) stations.Add((edges[0].P, edges[0].Out));
            return stations;
        }

        // Unit vector on the screen, normal to the edge, away from the material.
        private PointF Outward((double X, double Y)[][] outlines, (double X, double Y) a, (double X, double Y) b)
        {
            double dx = b.X - a.X, dy = b.Y - a.Y, length = Math.Sqrt(dx * dx + dy * dy);
            var probe = ((a.X + b.X) / 2 + dy * 1e-3, (a.Y + b.Y) / 2 - dx * 1e-3);
            bool isInside;
            if (!ReferenceEquals(outlines, editor.Model.Contours)) isInside = MeshGenerator.IsInside(outlines, probe);
            else
            {
                var (p, q) = editor.Model.FreeParts(a, b).Append((A: a, B: b)).First();
                isInside = editor.Model.MaterialAt((p.X + q.X) / 2 + (q.Y - p.Y) * 1e-3, (p.Y + q.Y) / 2 - (q.X - p.X) * 1e-3) >= 0;
            }
            double side = isInside ? -1 : 1;
            return new PointF((float)(side * dy / length), (float)(side * dx / length)); // screen Y points down
        }

        private PointF OutwardAt((double X, double Y)[][] outlines, (double X, double Y) p, Condition c)
        {
            var outline = outlines[c.Contour];
            int n = outline.Length;
            PointF u = Outward(outlines, outline[(c.First + n - 1) % n], p), v = Outward(outlines, p, outline[(c.First + 1) % n]);
            double x = u.X + v.X, y = u.Y + v.Y, length = Math.Sqrt(x * x + y * y);
            return length < 1e-6 ? u : new PointF((float)(x / length), (float)(y / length));
        }

        #endregion
    }
}
