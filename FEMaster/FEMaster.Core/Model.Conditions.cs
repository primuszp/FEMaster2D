using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace FEMaster.Core
{
    // Supports and loads given on outlines, and their translation to mesh nodes.
    public partial class Model
    {
        /// <summary>Supports and loads attached to <see cref="Contours"/>.</summary>
        public Condition[] Conditions { get; set; } = Array.Empty<Condition>();

        /// <summary>Adds a condition in place of the same kind on the same target; an empty one only removes.</summary>
        public void SetCondition(Condition condition)
        {
            Conditions = Conditions.Where(c => !condition.Replaces(c))
                .Concat(condition.IsEmpty ? Array.Empty<Condition>() : new[] { condition }).ToArray();
        }

        /// <summary>Boundary loops of the mesh, with the material on the left.</summary>
        public List<(double X, double Y)[]> MeshOutlines()
        {
            var next = new Dictionary<int, Stack<int>>();
            foreach (var (a, b, apex) in BoundaryEdges())
            {
                bool left = CsTriangle.SignedDoubleArea(Nodes[a], Nodes[b], Nodes[apex]) > 0;
                var (from, to) = left ? (a, b) : (b, a);
                if (!next.TryGetValue(from, out var targets)) next[from] = targets = new Stack<int>();
                targets.Push(to);
            }

            var loops = new List<(double X, double Y)[]>();
            foreach (int start in next.Keys)
            {
                while (next[start].Count > 0)
                {
                    var loop = new List<(double X, double Y)>();
                    int node = start;
                    while (next.TryGetValue(node, out var targets) && targets.Count > 0)
                    {
                        loop.Add((Nodes[node].X, Nodes[node].Y));
                        node = targets.Pop();
                    }
                    if (loop.Count > 2) loops.Add(loop.ToArray());
                }
            }
            return loops;
        }

        /// <summary>Mesh nodes on the given edges of an outline, or on its point if count is 0.</summary>
        public HashSet<int> NodesOn((double X, double Y)[] outline, int first, int count)
            => NodesOn(outline, first, count, BoundaryEdges());

        private HashSet<int> NodesOn((double X, double Y)[] outline, int first, int count, List<(int A, int B, int Apex)> boundary)
        {
            if (count > 0) return EdgesOn(outline, first, count, boundary).SelectMany(e => new[] { e.A, e.B }).ToHashSet();

            int node = Array.FindIndex(Nodes, n => n.X == outline[first].X && n.Y == outline[first].Y);
            return node >= 0 ? new HashSet<int> { node } : throw MeshDiffers();
        }

        private List<(int A, int B, int Apex)> EdgesOn(
            (double X, double Y)[] outline, int first, int count, List<(int A, int B, int Apex)> boundary)
        {
            var found = new List<(int A, int B, int Apex)>();
            // Other outlines may touch this one and bury a part of its edges, where nothing can act.
            var edges = Enumerable.Range(first, count).Select(i => (A: outline[i % outline.Length], B: outline[(i + 1) % outline.Length]))
                .SelectMany(e => IsMeshGenerated ? FreeParts(e.A, e.B) : new[] { e }).ToList();
            if (edges.Count == 0) throw new InvalidOperationException(
                "A support, load or temperature is on an edge that has material on both sides, or none. Remove it from the list.");
            foreach (var (p, q) in edges)
            {
                Node a = new Node(0, p.X, p.Y), b = new Node(0, q.X, q.Y);
                double covered = 0;
                foreach (var e in boundary)
                {
                    if (!Nodes[e.A].IsBetween(a, b) || !Nodes[e.B].IsBetween(a, b)) continue;
                    found.Add(e);
                    covered += Distance(e.A, e.B);
                }
                // A node dragged off the edge would silently lose its support or load.
                if (covered < 0.999 * Math.Sqrt((p.X - q.X) * (p.X - q.X) + (p.Y - q.Y) * (p.Y - q.Y))) throw MeshDiffers();
            }
            return found;
        }

        private static InvalidOperationException MeshDiffers() => new InvalidOperationException(
            "The mesh does not follow an outline that has a support or load. Generate the mesh again.");

        /// <summary>Nodal forces that are equivalent to a load on an outline.</summary>
        public Dictionary<int, (double Fx, double Fy)> ForcesOn(
            (double X, double Y)[] outline, int first, int count, ConditionKind kind, double x, double y)
            => ForcesOn(outline, first, count, kind, x, y, BoundaryEdges(), null);

        private Dictionary<int, (double Fx, double Fy)> ForcesOn((double X, double Y)[] outline, int first, int count,
            ConditionKind kind, double x, double y, List<(int A, int B, int Apex)> boundary, SolverMesh mesh)
        {
            if (count == 0) return NodesOn(outline, first, count, boundary).ToDictionary(n => n, n => (x, y));

            var edges = EdgesOn(outline, first, count, boundary);
            var forces = new Dictionary<int, (double Fx, double Fy)>();
            double area = edges.Sum(e => { var (a, b) = EdgeShares(e.A, e.B); return a + b; });
            if (area == 0) throw new InvalidOperationException("A load cannot act on the axis of revolution.");

            foreach (var e in edges)
            {
                var (shareA, shareB) = EdgeShares(e.A, e.B);
                double fx = x / area, fy = y / area; // traction
                if (kind == ConditionKind.Pressure)
                {
                    Node a = Nodes[e.A], b = Nodes[e.B];
                    double inward = Math.Sign(CsTriangle.SignedDoubleArea(a, b, Nodes[e.Apex])) / Distance(e.A, e.B);
                    fx = -x * (b.Y - a.Y) * inward;
                    fy = x * (b.X - a.X) * inward;
                }
                int[] side = mesh?.Side(e.A, e.B) ?? new[] { e.A, e.B };
                if (side.Length == 3)
                {
                    // the same uniform traction, shared by three nodes
                    double middle = (shareA + shareB) * 2 / 3;
                    (shareA, shareB) = ((2 * shareA - shareB) / 3, (2 * shareB - shareA) / 3);
                    Add(side[2], fx * middle, fy * middle);
                }
                Add(side[0], fx * shareA, fy * shareA);
                Add(side[1], fx * shareB, fy * shareB);
            }
            return forces;

            void Add(int node, double fx, double fy)
            {
                forces.TryGetValue(node, out var f);
                forces[node] = (f.Fx + fx, f.Fy + fy);
            }
        }

        // Surface area that each end of a boundary edge carries under a uniform traction.
        private (double A, double B) EdgeShares(int a, int b)
        {
            double length = Distance(a, b);
            if (ProblemType != ProblemTypes.Axisymmetric) return (length * Thickness / 2, length * Thickness / 2);
            double ra = Nodes[a].X, rb = Nodes[b].X;
            return (Math.PI * length * (2 * ra + rb) / 3, Math.PI * length * (ra + 2 * rb) / 3);
        }

        private void ApplyConditions(SolverMesh mesh, bool[] isFixed, Func<int, double[]> loadsOf)
        {
            if (Conditions.Length == 0) return;

            var boundary = BoundaryEdges();
            foreach (var c in Conditions)
            {
                var outline = Contours[c.Contour];
                if (c.Kind is ConditionKind.Infinite or ConditionKind.Temperature) continue;
                if (c.Kind == ConditionKind.Support)
                {
                    var nodes = c.IsPoint ? NodesOn(outline, c.First, 0, boundary).SelectMany(mesh.AllOf)
                        : EdgesOn(outline, c.First, c.Count, boundary).SelectMany(e => mesh.Side(e.A, e.B));
                    foreach (int n in nodes)
                    {
                        if (c.X != 0) isFixed[n * 2] = true;
                        if (c.Y != 0) isFixed[n * 2 + 1] = true;
                    }
                    continue;
                }
                var loads = loadsOf(c.Curve);
                foreach (var f in ForcesOn(outline, c.First, c.Count, c.Kind, c.X, c.Y, boundary, mesh))
                {
                    loads[f.Key * 2] += f.Value.Fx;
                    loads[f.Key * 2 + 1] += f.Value.Fy;
                }
            }
        }

        // Stiffness of the ground beyond the infinite edges, by the nodes of each side.
        private List<Part> InfiniteElements(SolverMesh mesh, Elasticity[] materials, double[] loads)
        {
            var found = new List<Part>();
            var infinite = Conditions.Where(c => c.Kind == ConditionKind.Infinite).ToList();
            if (infinite.Count == 0) return found;

            bool axisymmetric = ProblemType == ProblemTypes.Axisymmetric;
            var pole = LoadCenter(mesh.Nodes, loads, axisymmetric);
            var boundary = BoundaryEdges();
            foreach (var c in infinite)
            {
                foreach (var (a, b, apex) in EdgesOn(Contours[c.Contour], c.First, c.Count, boundary))
                {
                    Node p = Nodes[a], q = Nodes[b], inside = Nodes[apex];
                    // Rays from the load must leave the model through the edge.
                    double facing = CsTriangle.SignedDoubleArea(p, q, pole) / CsTriangle.SignedDoubleArea(p, q, inside);
                    if (!(facing > 1e-9))
                        throw new InvalidOperationException("An infinite edge must be opposite the load, not in line with it or behind it.");

                    int[] side = mesh.Side(a, b);
                    var ke = new double[side.Length * side.Length * 4];
                    int material = MaterialIn(p, q, inside);
                    InfiniteElement.Stiffness(p, q, pole, materials[material], Thickness, axisymmetric, ke);
                    found.Add(new Part(side, material, ke, null) { IsSide = true });
                }
            }
            return found;
        }

        private Node LoadCenter(Node[] nodes, double[] loads, bool axisymmetric)
        {
            double x = 0, y = 0, total = 0;
            for (int i = 0; i < nodes.Length; i++)
            {
                double size = Math.Sqrt(loads[i * 2] * loads[i * 2] + loads[i * 2 + 1] * loads[i * 2 + 1]);
                x += size * nodes[i].X;
                y += size * nodes[i].Y;
                total += size;
            }
            if (total == 0) throw new InvalidOperationException("A model with an infinite edge needs a load.");
            return new Node(0, axisymmetric ? 0 : x / total, y / total);
        }

        private static Condition ReadCondition(string[] parts, List<(double, double)[]> contours, int curves)
        {
            var c = new Condition(Enum.Parse<ConditionKind>(parts[1], true),
                Count(parts[2]), Count(parts[3]), Count(parts[4]), Number(parts[5]), Number(parts[6])) { Curve = parts.Length > 7 ? Count(parts[7]) : 0 };
            if (c.Curve > curves) throw new InvalidDataException("A load refers to a time curve that does not exist.");
            if (c.Contour >= contours.Count || c.First >= contours[c.Contour].Length || c.Count > contours[c.Contour].Length
                || !Enum.IsDefined(c.Kind) || (c.IsPoint && c.Kind is ConditionKind.Pressure or ConditionKind.Infinite or ConditionKind.Temperature))
                throw new InvalidDataException("A support or load refers to an outline that does not exist.");
            return c;
        }
    }
}
