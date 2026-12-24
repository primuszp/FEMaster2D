using System;
using System.Collections.Generic;
using System.Linq;

namespace FEMaster.Core
{
    /// <summary>
    /// Makes the mesh of a model from its outlines, and carries supports and loads over to it.
    /// </summary>
    public static class MeshGenerator
    {
        /// <summary>
        /// Replaces the mesh of the model with one generated from its contours.
        /// Supports and loads are carried over to the new nodes.
        /// </summary>
        public static void Generate(Model model) => Generate(model, model.Contours);

        /// <summary>
        /// Same with changed outlines: supports and loads follow the edges whose points were moved.
        /// </summary>
        public static void Generate(Model model, (double X, double Y)[][] contours)
        {
            var old = model.Snapshot();
            model.Contours = contours;
            model.ClearResults();
            model.Nodes = Array.Empty<Node>();
            model.Elements = Array.Empty<TriangleElement>();
            model.PointLoads = Array.Empty<PointLoad>();
            model.Supports = Array.Empty<Support>();
            model.IsMeshGenerated = model.Contours.Length > 0;
            if (model.Contours.Length == 0) return;

            Validate(model.Contours);
            new Triangulation(model).Run();
            TransferConditions(old, model);
        }

        /// <summary>The element size in use: the given one, or one that suits the drawing.</summary>
        public static double ElementSize(Model model)
        {
            if (model.MeshSize > 0) return model.MeshSize;
            var (width, height) = Extent(model.Contours);
            return Math.Sqrt(width * height) / 20;
        }

        internal static (double Width, double Height) Extent((double X, double Y)[][] contours)
        {
            var points = contours.SelectMany(c => c).ToList();
            return (points.Max(p => p.X) - points.Min(p => p.X), points.Max(p => p.Y) - points.Min(p => p.Y));
        }

        /// <summary>True if the point is inside an odd number of the outlines.</summary>
        public static bool IsInside((double X, double Y)[][] contours, (double X, double Y) p)
            => contours.Count(c => IsInside(c, p)) % 2 == 1;

        internal static bool IsInside((double X, double Y)[] c, (double X, double Y) p)
        {
            bool inside = false;
            for (int i = 0, j = c.Length - 1; i < c.Length; j = i++)
            {
                if (c[i].Y > p.Y != c[j].Y > p.Y &&
                    p.X < (c[j].X - c[i].X) * (p.Y - c[i].Y) / (c[j].Y - c[i].Y) + c[i].X)
                    inside = !inside;
            }
            return inside;
        }

        /// <summary>Throws if an outline is degenerate, if it touches itself, or if outlines cross. Different outlines may share edges.</summary>
        public static void Validate((double X, double Y)[][] contours)
        {
            var edges = new List<(int Contour, int Index, (double X, double Y) A, (double X, double Y) B)>();
            for (int c = 0; c < contours.Length; c++)
            {
                var points = contours[c];
                if (points.Length < 3) throw new InvalidOperationException("An outline needs at least 3 points.");
                for (int i = 0; i < points.Length; i++)
                    edges.Add((c, i, points[i], points[(i + 1) % points.Length]));
            }

            for (int i = 0; i < edges.Count; i++)
            {
                var e = edges[i];
                if (e.A == e.B) throw new InvalidOperationException("An outline has two identical points.");
                for (int j = i + 1; j < edges.Count; j++)
                {
                    var f = edges[j];
                    bool neighbours = e.Contour == f.Contour && (e.B == f.A || f.B == e.A);
                    if (e.Contour != f.Contour ? Cross(e.A, e.B, f.A, f.B)
                        : neighbours ? FoldsBack(e.A, e.B, f.A, f.B) : Touch(e.A, e.B, f.A, f.B))
                        throw new InvalidOperationException("The outlines must not cross each other, and must not touch or cross themselves.");
                }
            }
        }

        private const double SmoothTurn = 20 * Math.PI / 180; // edges that turn less belong to one curve

        /// <summary>True if the outline has a corner at this point, false if it is a part of a curve or a straight line.</summary>
        public static bool IsCorner((double X, double Y)[] outline, int i)
        {
            int n = outline.Length;
            var (a, b, c) = (outline[(i + n - 1) % n], outline[i], outline[(i + 1) % n]);
            double ux = b.X - a.X, uy = b.Y - a.Y, vx = c.X - b.X, vy = c.Y - b.Y;
            return Math.Abs(Math.Atan2(ux * vy - uy * vx, ux * vx + uy * vy)) > SmoothTurn;
        }

        private static bool FoldsBack((double X, double Y) a, (double X, double Y) b, (double X, double Y) c, (double X, double Y) d)
        {
            var (p, corner, q) = b == c ? (a, b, d) : (c, a, b);
            double dot = (p.X - corner.X) * (q.X - corner.X) + (p.Y - corner.Y) * (q.Y - corner.Y);
            return dot > 0 && Triangulation.Turn(p.X, p.Y, corner.X, corner.Y, q.X, q.Y) == 0;
        }

        private static bool Touch((double X, double Y) a, (double X, double Y) b, (double X, double Y) c, (double X, double Y) d)
        {
            if (Math.Max(a.X, b.X) < Math.Min(c.X, d.X) || Math.Max(c.X, d.X) < Math.Min(a.X, b.X) ||
                Math.Max(a.Y, b.Y) < Math.Min(c.Y, d.Y) || Math.Max(c.Y, d.Y) < Math.Min(a.Y, b.Y)) return false;

            return Triangulation.Turn(a.X, a.Y, b.X, b.Y, c.X, c.Y) * Triangulation.Turn(a.X, a.Y, b.X, b.Y, d.X, d.Y) <= 0
                && Triangulation.Turn(c.X, c.Y, d.X, d.Y, a.X, a.Y) * Triangulation.Turn(c.X, c.Y, d.X, d.Y, b.X, b.Y) <= 0;
        }

        // True if the edges go through each other; touching, also along a part, is allowed.
        private static bool Cross((double X, double Y) a, (double X, double Y) b, (double X, double Y) c, (double X, double Y) d)
            => a != c && a != d && b != c && b != d && Touch(a, b, c, d)
                && !Shape.IsOn(a, c, d) && !Shape.IsOn(b, c, d) && !Shape.IsOn(c, a, b) && !Shape.IsOn(d, a, b);

        #region Supports and loads

        private static void TransferConditions(Model old, Model model)
        {
            if (old.SupportsNo == 0 && old.LoadsNo == 0) return;

            old.Nodes = FollowOutlines(old, model.Contours);
            var oldEdges = old.BoundaryEdges();
            var oldBoundary = oldEdges.SelectMany(e => new[] { e.A, e.B }).ToHashSet();
            var boundary = model.BoundaryEdges().SelectMany(e => new[] { e.A, e.B }).Distinct().ToArray();
            var all = Enumerable.Range(0, model.NodesNo).ToArray();

            int Nearest(int oldNode)
            {
                var p = old.Nodes[oldNode];
                return (oldBoundary.Contains(oldNode) ? boundary : all).MinBy(i =>
                    (model.Nodes[i].X - p.X) * (model.Nodes[i].X - p.X) + (model.Nodes[i].Y - p.Y) * (model.Nodes[i].Y - p.Y));
            }

            var oldFix = new Dictionary<int, (int X, int Y)>();
            foreach (var s in old.Supports) Merge(oldFix, s.NodeNo - 1, s.RestraintX, s.RestraintY);

            var fix = new Dictionary<int, (int X, int Y)>();
            foreach (var s in oldFix) Merge(fix, Nearest(s.Key), s.Value.X, s.Value.Y);

            // A supported edge stays supported along its whole length, whatever the new spacing is.
            foreach (var (a, b, _) in oldEdges)
            {
                if (!oldFix.TryGetValue(a, out var p) || !oldFix.TryGetValue(b, out var q)) continue;
                int x = p.X & q.X, y = p.Y & q.Y;
                if (x == 0 && y == 0) continue;
                foreach (int i in boundary)
                    if (model.Nodes[i].IsBetween(old.Nodes[a], old.Nodes[b])) Merge(fix, i, x, y);
            }
            model.Supports = fix.Select((s, i) => new Support(i + 1, s.Key + 1, s.Value.X, s.Value.Y)).ToArray();

            model.PointLoads = old.PointLoads.GroupBy(l => Nearest(l.NodeNo - 1))
                .Select((g, i) => new PointLoad(i + 1, g.Key + 1, g.Sum(l => l.Fx), g.Sum(l => l.Fy))).ToArray();

            void Merge(Dictionary<int, (int X, int Y)> target, int node, int x, int y)
            {
                target.TryGetValue(node, out var r);
                target[node] = (r.X | x, r.Y | y);
            }
        }

        // When outline points were moved, moves the old boundary nodes along with their edges.
        private static Node[] FollowOutlines(Model old, (double X, double Y)[][] contours)
        {
            if (!old.Contours.Select(c => c.Length).SequenceEqual(contours.Select(c => c.Length))) return old.Nodes;

            var nodes = (Node[])old.Nodes.Clone();
            for (int c = 0; c < contours.Length; c++)
            {
                var before = old.Contours[c];
                var after = contours[c];
                for (int i = 0; i < before.Length; i++)
                {
                    int j = (i + 1) % before.Length;
                    if (before[i] == after[i] && before[j] == after[j]) continue;
                    var a = new Node(0, before[i].X, before[i].Y);
                    var b = new Node(0, before[j].X, before[j].Y);
                    double dx = b.X - a.X, dy = b.Y - a.Y;
                    foreach (var n in old.Nodes)
                    {
                        if (!n.IsBetween(a, b)) continue;
                        double t = ((n.X - a.X) * dx + (n.Y - a.Y) * dy) / (dx * dx + dy * dy);
                        nodes[n.NodeNo - 1] = new Node(n.NodeNo,
                            after[i].X + (after[j].X - after[i].X) * t, after[i].Y + (after[j].Y - after[i].Y) * t);
                    }
                }
            }
            return nodes;
        }

        #endregion
    }
}
