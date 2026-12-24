using System;
using System.Collections.Generic;
using System.Linq;

namespace FEMaster.Core
{
    /// <summary>
    /// Triangulates the outlines of a model by Delaunay refinement (Ruppert's algorithm).
    /// </summary>
    public static class MeshGenerator
    {
        private const int MaxNodes = 200000;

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

        private static (double Width, double Height) Extent((double X, double Y)[][] contours)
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

        private sealed class Triangulation
        {
            private readonly struct Triangle
            {
                public readonly int A, B, C; // counter-clockwise
                public Triangle(int a, int b, int c) { A = a; B = b; C = c; }
            }

            private readonly (double X, double Y)[][] contours;
            private readonly Model model;
            private readonly Shape shape;
            private readonly double[] sizes; // element size by material
            private readonly ((double X, double Y) A, (double X, double Y) B)[] loaded; // the elements grow away from these
            private readonly double smallest;
            private readonly double minLength;
            private readonly List<(double X, double Y)> points = new List<(double X, double Y)>();
            private readonly List<Triangle> triangles = new List<Triangle>();
            private readonly List<bool> alive = new List<bool>();
            private readonly Dictionary<long, int> triangleOf = new Dictionary<long, int>(); // directed edge -> triangle on its left
            private readonly HashSet<long> segments = new HashSet<long>();                   // undirected edges on outlines and between layers
            private readonly Queue<(int A, int B, bool Force)> toSplit = new Queue<(int, int, bool)>();
            private readonly Queue<int> toCheck = new Queue<int>();
            private readonly List<int> cavity = new List<int>();
            private readonly HashSet<int> inCavity = new HashSet<int>();
            private int last;

            public Triangulation(Model model)
            {
                this.model = model;
                double size = ElementSize(model);
                shape = model.Shape;
                sizes = model.Materials.Select(m => m.MeshSize > 0 ? m.MeshSize : size).ToArray();
                smallest = sizes.Min();
                loaded = model.MeshGrowth > 0 ? LoadedEdges(model).ToArray() : Array.Empty<((double, double), (double, double))>();
                contours = shape.Outlines.Select(SplitAtLayers).ToArray();

                var edges = contours.SelectMany(c => c.Select((p, i) => (A: p, B: c[(i + 1) % c.Length]))).ToList();
                minLength = Math.Min(smallest, edges.Min(e => Length(e.A, e.B))) / 20;

                // Only a quick check; Refine() counts the nodes that are really made.
                var (width, height) = Extent(contours);
                if (loaded.Length == 0 && edges.Sum(e => Length(e.A, e.B) / SizeBeside(e.A, e.B)) > MaxNodes || loaded.Length == 0 && width * height / (sizes.Max() * sizes.Max()) > MaxNodes)
                    throw new InvalidOperationException("The element size is too small for this drawing.");

                // All points fall inside this first triangle.
                var p0 = contours[0][0];
                double far = 100 * (width + height);
                points.Add((p0.X - far, p0.Y - far));
                points.Add((p0.X + far, p0.Y - far));
                points.Add((p0.X, p0.Y + far));
                AddTriangle(0, 1, 2);
            }

            private static IEnumerable<((double X, double Y) A, (double X, double Y) B)> LoadedEdges(Model model)
            {
                foreach (var c in model.Conditions.Where(c => c.Kind is ConditionKind.Force or ConditionKind.Pressure || c.IsMoved))
                {
                    var outline = model.Contours[c.Contour];
                    for (int i = 0; i < Math.Max(c.Count, 1); i++)
                    {
                        var a = outline[(c.First + i) % outline.Length];
                        var b = outline[(c.First + i + (c.IsPoint ? 0 : 1)) % outline.Length];
                        yield return (a, b);
                        if (model.HasTwoWheels) yield return ((a.X + model.WheelSpacing, a.Y), (b.X + model.WheelSpacing, b.Y));
                    }
                }
            }

            private double SizeAt(int material, (double X, double Y) p)
            {
                double nearest = double.PositiveInfinity;
                foreach (var (a, b) in loaded)
                {
                    double dx = b.X - a.X, dy = b.Y - a.Y, squared = dx * dx + dy * dy;
                    double t = squared == 0 ? 0 : Math.Clamp(((p.X - a.X) * dx + (p.Y - a.Y) * dy) / squared, 0, 1);
                    nearest = Math.Min(nearest, Length(p, (a.X + t * dx, a.Y + t * dy)));
                }
                return loaded.Length == 0 ? sizes[material] : sizes[material] + model.MeshGrowth * nearest;
            }

            // Element size along an edge, by the finer side; infinite if there is no material on both.
            private double SizeBeside((double X, double Y) a, (double X, double Y) b)
            {
                var (left, right) = shape.Beside(a, b);
                return Math.Min(left < 0 ? double.PositiveInfinity : sizes[left], right < 0 ? double.PositiveInfinity : sizes[right]);
            }

            // The outline with extra points where a layer begins.
            private (double X, double Y)[] SplitAtLayers((double X, double Y)[] contour)
            {
                return contour.SelectMany((a, i) =>
                {
                    var b = contour[(i + 1) % contour.Length];
                    return model.Layers.Where(l => Shape.Crosses(a, b, l.Top)).OrderBy(l => Math.Abs(l.Top - a.Y))
                        .Select(l => (Shape.CrossingX(a, b, l.Top), l.Top)).Prepend(a);
                }).ToArray();
            }

            public void Run()
            {
                var done = new HashSet<((double, double), (double, double))>();
                foreach (var contour in contours)
                {
                    for (int i = 0; i < contour.Length; i++)
                    {
                        var a = contour[i];
                        var b = contour[(i + 1) % contour.Length];
                        if (done.Contains((b, a)) || !done.Add((a, b))) continue; // shared with another outline
                        if (SizeBeside(a, b) is var size && size < double.PositiveInfinity) AddSegments(a, b, size);
                    }
                }
                for (int i = 0; i < model.Layers.Length; i++)
                    foreach (var (a, b) in shape.LayerLines(model.Layers[i].Top))
                        AddSegments(a, b, Math.Min(sizes[i], sizes[i + 1]));

                Refine();
                Export();
            }

            private void AddSegments((double X, double Y) a, (double X, double Y) b, double size)
            {
                int from = Insert(a);
                // with growing elements the triangles beside it split the edge where they need to
                int parts = loaded.Length > 0 ? 1 : Math.Max(1, (int)Math.Ceiling(Length(a, b) / size - 1e-9));
                for (int k = 1; k <= parts; k++)
                {
                    double t = (double)k / parts;
                    int to = Insert(k < parts ? (a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t) : b);
                    segments.Add(Undirected(from, to));
                    toSplit.Enqueue((from, to, false));
                    from = to;
                }
            }

            private void Refine()
            {
                while (true)
                {
                    if (points.Count > MaxNodes)
                        throw new InvalidOperationException("The element size is too small for this drawing.");

                    if (toSplit.TryDequeue(out var s))
                    {
                        if (segments.Contains(Undirected(s.A, s.B)) && MustSplit(s.A, s.B, s.Force)) Split(s.A, s.B);
                        continue;
                    }

                    if (!toCheck.TryDequeue(out int t)) return;
                    if (!alive[t] || !IsBad(triangles[t])) continue;

                    var center = Circumcenter(triangles[t]);
                    if (!FindCavity(center)) continue;

                    bool encroaches = false, blocked = false;
                    foreach (var (a, b) in CavityEdges())
                    {
                        if (!segments.Contains(Undirected(a, b)) || !Encroaches(center, a, b)) continue;
                        encroaches = true;
                        if (Length(points[a], points[b]) < 2 * minLength) blocked = true;
                        else toSplit.Enqueue((a, b, true));
                    }

                    if (encroaches) { if (!blocked) toCheck.Enqueue(t); }
                    else if (shape.At(center) >= 0) Commit(center);
                }
            }

            private bool MustSplit(int a, int b, bool force)
            {
                bool left = triangleOf.TryGetValue(Directed(a, b), out int t1);
                bool right = triangleOf.TryGetValue(Directed(b, a), out int t2);
                double length = Length(points[a], points[b]);

                if (!left && !right)
                {
                    // The edge is not in the triangulation at all, so it has to be split to appear.
                    if (length < minLength * 1e-3)
                        throw new InvalidOperationException("The outline has a gap or angle that is too narrow to mesh.");
                    return true;
                }
                if (length < 2 * minLength) return false;
                return force
                    || (left && Encroaches(points[Apex(triangles[t1], a, b)], a, b))
                    || (right && Encroaches(points[Apex(triangles[t2], a, b)], a, b));
            }

            private void Split(int a, int b)
            {
                segments.Remove(Undirected(a, b));
                int m = Insert(((points[a].X + points[b].X) / 2, (points[a].Y + points[b].Y) / 2));
                if (m == a || m == b)
                    throw new InvalidOperationException("The outline has a gap or angle that is too narrow to mesh.");
                segments.Add(Undirected(a, m));
                segments.Add(Undirected(m, b));
                toSplit.Enqueue((a, m, false));
                toSplit.Enqueue((m, b, false));
            }

            private bool IsBad(Triangle t)
            {
                if (t.A < 3 || t.B < 3 || t.C < 3) return false;

                var a = points[t.A]; var b = points[t.B]; var c = points[t.C];
                double ab = Length(a, b), bc = Length(b, c), ca = Length(c, a);
                double shortest = Math.Min(ab, Math.Min(bc, ca));
                double radius = ab * bc * ca / (2 * Math.Abs(Turn(a.X, a.Y, b.X, b.Y, c.X, c.Y)));

                bool tooSkinny = radius > 1.42 * shortest && shortest > minLength; // smallest angle below 20.6 degrees
                if (!tooSkinny && !(radius > 0.7 * smallest)) return false;
                var center = Center(t);
                int material = shape.At(center);
                if (material < 0) return false;
                bool tooLarge = radius > 0.7 * SizeAt(material, center);
                if (tooSkinny && !tooLarge)
                {
                    // A sharp corner of the outline cannot be improved.
                    int apex = shortest == ab ? t.C : shortest == bc ? t.A : t.B;
                    int p = apex == t.A ? t.B : t.A, q = apex == t.C ? t.B : t.C;
                    if (segments.Contains(Undirected(apex, p)) && segments.Contains(Undirected(apex, q))) return false;
                }
                return tooLarge || tooSkinny;
            }

            #region Delaunay insertion (Bowyer-Watson)

            private int Insert((double X, double Y) p)
            {
                if (!FindCavity(p)) return Existing(p);
                return Commit(p);
            }

            private int Existing((double X, double Y) p)
            {
                var t = triangles[last];
                return points[t.A] == p ? t.A : points[t.B] == p ? t.B : t.C;
            }

            // Collects the triangles whose circumcircle contains p. False if p is already a vertex.
            private bool FindCavity((double X, double Y) p)
            {
                int start = Locate(p);
                last = start;
                var t = triangles[start];
                if (points[t.A] == p || points[t.B] == p || points[t.C] == p) return false;

                cavity.Clear();
                inCavity.Clear();
                cavity.Add(start);
                inCavity.Add(start);
                for (int i = 0; i < cavity.Count; i++)
                {
                    t = triangles[cavity[i]];
                    Visit(t.A, t.B);
                    Visit(t.B, t.C);
                    Visit(t.C, t.A);
                }
                return true;

                void Visit(int a, int b)
                {
                    if (!triangleOf.TryGetValue(Directed(b, a), out int other) || inCavity.Contains(other)) return;
                    var n = triangles[other];
                    // p on (or behind) the edge would make a flat triangle, so the cavity grows across it.
                    if (InCircle(points[n.A], points[n.B], points[n.C], p) ||
                        Turn(points[a].X, points[a].Y, points[b].X, points[b].Y, p.X, p.Y) <= 0)
                    {
                        inCavity.Add(other);
                        cavity.Add(other);
                    }
                }
            }

            private IEnumerable<(int A, int B)> CavityEdges()
            {
                foreach (int i in cavity)
                {
                    var t = triangles[i];
                    yield return (t.A, t.B);
                    yield return (t.B, t.C);
                    yield return (t.C, t.A);
                }
            }

            private int Commit((double X, double Y) p)
            {
                int index = points.Count;
                points.Add(p);

                var rim = new List<(int A, int B)>();
                foreach (var (a, b) in CavityEdges())
                {
                    if (!triangleOf.TryGetValue(Directed(b, a), out int other) || !inCavity.Contains(other)) rim.Add((a, b));
                    if (segments.Contains(Undirected(a, b))) toSplit.Enqueue((a, b, false)); // may now be encroached
                }
                foreach (int i in cavity)
                {
                    var t = triangles[i];
                    triangleOf.Remove(Directed(t.A, t.B));
                    triangleOf.Remove(Directed(t.B, t.C));
                    triangleOf.Remove(Directed(t.C, t.A));
                    alive[i] = false;
                }
                foreach (var (a, b) in rim) AddTriangle(a, b, index);
                return index;
            }

            private void AddTriangle(int a, int b, int c)
            {
                last = triangles.Count;
                triangles.Add(new Triangle(a, b, c));
                alive.Add(true);
                triangleOf[Directed(a, b)] = last;
                triangleOf[Directed(b, c)] = last;
                triangleOf[Directed(c, a)] = last;
                toCheck.Enqueue(last);
            }

            private int Locate((double X, double Y) p)
            {
                int current = last;
                for (int step = 0; step < triangles.Count + 10; step++)
                {
                    var t = triangles[current];
                    if (Crosses(t.A, t.B, p, ref current) || Crosses(t.B, t.C, p, ref current) || Crosses(t.C, t.A, p, ref current))
                        continue;
                    return current;
                }
                throw new InvalidOperationException("Mesh generation failed; try another element size.");
            }

            private bool Crosses(int a, int b, (double X, double Y) p, ref int current)
            {
                if (Turn(points[a].X, points[a].Y, points[b].X, points[b].Y, p.X, p.Y) >= 0) return false;
                if (!triangleOf.TryGetValue(Directed(b, a), out int other)) return false;
                current = other;
                return true;
            }

            #endregion

            private void Export()
            {
                var map = new int[points.Count];
                var nodes = new List<Node>();
                var elements = new List<TriangleElement>();

                int NodeNo(int i)
                {
                    if (map[i] == 0)
                    {
                        nodes.Add(new Node(nodes.Count + 1, points[i].X, points[i].Y));
                        map[i] = nodes.Count;
                    }
                    return map[i];
                }

                for (int i = 0; i < triangles.Count; i++)
                {
                    var t = triangles[i];
                    if (!alive[i] || t.A < 3 || t.B < 3 || t.C < 3 || shape.At(Center(t)) < 0) continue;
                    elements.Add(new TriangleElement(elements.Count + 1, NodeNo(t.A), NodeNo(t.B), NodeNo(t.C)));
                }
                model.Nodes = nodes.ToArray();
                model.Elements = elements.ToArray();
            }

            #region Geometry

            private static long Directed(int a, int b) => ((long)a << 32) | (uint)b;

            private static long Undirected(int a, int b) => a < b ? Directed(a, b) : Directed(b, a);

            private static int Apex(Triangle t, int a, int b)
                => t.A != a && t.A != b ? t.A : t.B != a && t.B != b ? t.B : t.C;

            private static double Length((double X, double Y) a, (double X, double Y) b)
                => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

            private (double X, double Y) Center(Triangle t)
                => ((points[t.A].X + points[t.B].X + points[t.C].X) / 3, (points[t.A].Y + points[t.B].Y + points[t.C].Y) / 3);

            // True if p sees the segment at an obtuse angle, i.e. lies in its diametral circle.
            private bool Encroaches((double X, double Y) p, int a, int b)
            {
                double ax = points[a].X - p.X, ay = points[a].Y - p.Y, bx = points[b].X - p.X, by = points[b].Y - p.Y;
                return ax * bx + ay * by < -1e-9 * (Math.Abs(ax * bx) + Math.Abs(ay * by));
            }

            private (double X, double Y) Circumcenter(Triangle t)
            {
                var a = points[t.A];
                double bx = points[t.B].X - a.X, by = points[t.B].Y - a.Y;
                double cx = points[t.C].X - a.X, cy = points[t.C].Y - a.Y;
                double d = 2 * (bx * cy - by * cx), b2 = bx * bx + by * by, c2 = cx * cx + cy * cy;
                return (a.X + (cy * b2 - by * c2) / d, a.Y + (bx * c2 - cx * b2) / d);
            }

            // Twice the signed area of abc; exactly 0 when it is lost in rounding.
            public static double Turn(double ax, double ay, double bx, double by, double cx, double cy)
            {
                double l = (bx - ax) * (cy - ay), r = (cx - ax) * (by - ay);
                return Math.Abs(l - r) <= 1e-12 * (Math.Abs(l) + Math.Abs(r)) ? 0 : l - r;
            }

            private static bool InCircle((double X, double Y) a, (double X, double Y) b, (double X, double Y) c, (double X, double Y) p)
            {
                double ax = a.X - p.X, ay = a.Y - p.Y, bx = b.X - p.X, by = b.Y - p.Y, cx = c.X - p.X, cy = c.Y - p.Y;
                double a2 = ax * ax + ay * ay, b2 = bx * bx + by * by, c2 = cx * cx + cy * cy;
                double bc = bx * cy - cx * by, ca = cx * ay - ax * cy, ab = ax * by - bx * ay;
                double bound = a2 * (Math.Abs(bx * cy) + Math.Abs(cx * by)) + b2 * (Math.Abs(cx * ay) + Math.Abs(ax * cy))
                    + c2 * (Math.Abs(ax * by) + Math.Abs(bx * ay));
                return a2 * bc + b2 * ca + c2 * ab > 1e-12 * bound;
            }

            #endregion
        }
    }
}
