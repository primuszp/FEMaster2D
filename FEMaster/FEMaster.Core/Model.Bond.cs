using System;
using System.Collections.Generic;
using System.Linq;

namespace FEMaster.Core
{
    // Materials that can slide on each other.
    public partial class Model
    {
        /// <summary>The split nodes of the present results; null if nothing slides.</summary>
        public Split Split { get; private set; }

        /// <summary>Number of entries in the displacements: the nodes, then their copies where materials slide.</summary>
        public int EntriesNo => NodesNo + (Split?.Origins.Length ?? 0);

        /// <summary>The entry in the displacements that an element corner moves with; corners are numbered three for each element.</summary>
        public int EntryOf(int corner) => Split?.Corners[corner] ?? CornerNode(corner);

        /// <summary>The largest distance that two materials have moved on each other at a node; null where nothing slides.</summary>
        public double? SlipAt(int node)
        {
            double? largest = null;
            for (int i = 0; HasResults && i < EntriesNo - NodesNo; i++)
            {
                if (Split.Origins[i] != node) continue;
                double x = Deformations[(NodesNo + i) * 2] - Deformations[node * 2], y = Deformations[(NodesNo + i) * 2 + 1] - Deformations[node * 2 + 1];
                largest = Math.Max(largest ?? 0, Math.Sqrt(x * x + y * y));
            }
            return largest;
        }

        private readonly record struct Sliding(int Element1, int Element2, int A, int B, double Bond, double? Friction, double Gap);

        // Sides between two materials that are not fully bonded.
        private List<Sliding> SlidingSides()
        {
            var found = new List<Sliding>();
            var materials = Materials;
            if (materials.Skip(1).All(m => m.Bond == null && m.Friction == null)) return found;

            var open = new Dictionary<(int, int), int>();
            for (int i = 0; i < ElementsNo * 3; i++)
            {
                int a = CornerNode(i), b = CornerNode(i - i % 3 + (i + 1) % 3);
                var key = a < b ? (a, b) : (b, a);
                if (!open.Remove(key, out int other)) { open[key] = i / 3; continue; }
                int m1 = MaterialOf(other), m2 = MaterialOf(i / 3);
                if (m1 == m2) continue;
                double? bond = Weaker(m1, m2, m => m.Bond), friction = Weaker(m1, m2, m => m.Friction);
                if (bond != null || friction != null) found.Add(new Sliding(other, i / 3, key.Item1, key.Item2, bond ?? 0, friction, GapBetween(m1, m2)));
            }
            return found;

            // Outlines that touch each other are both smaller or larger than drawn.
            double GapBetween(int m1, int m2)
                => Math.Max(m1, m2) <= Layers.Length ? materials[Math.Max(m1, m2)].Gap : new[] { m1, m2 }.Where(m => m > Layers.Length).Sum(m => materials[m].Gap);

            // The bond of a layer is that of its top; the bond of an outline goes all around it. The weaker one counts.
            double? Weaker(int m1, int m2, Func<Material, double?> value)
            {
                if (Math.Max(m1, m2) <= Layers.Length) return value(materials[Math.Max(m1, m2)]);
                return new[] { m1, m2 }.Where(m => m > Layers.Length).Min(m => value(materials[m]));
            }
        }

        // Springs between the two sides: the bond along the border, and one that lets nothing open or overlap across it.
        private IEnumerable<Part> Bonds(SolverMesh mesh, List<Sliding> sliding)
        {
            var springs = new Dictionary<(int, int), double[]>();
            var contacts = new Dictionary<(int, int), List<ContactPart.Face>>();
            var directions = sliding.Count > 0 ? new BorderDirections(this) : null;
            foreach (var s in sliding)
            {
                int[] one = OwnSide(s, s.Element1), two = OwnSide(s, s.Element2);
                double length = Distance(s.A, s.B), ra = Nodes[s.A].X, rb = Nodes[s.B].X;
                // stiff enough to add no visible softness, and far from the limits of the arithmetic
                double across = 1e3 * Math.Max(Young(s.Element1), Young(s.Element2)) / length;
                double[] share = one.Length == 3 ? new[] { 1 / 6.0, 1 / 6.0, 4 / 6.0 } : new[] { 0.5, 0.5 };
                for (int i = 0; i < one.Length; i++)
                {
                    if (one[i] == two[i]) continue; // the end of a border inside the body
                    double width = Thickness, widthAcross = Thickness;
                    if (ProblemType == ProblemTypes.Axisymmetric)
                    {
                        double middle = (ra + rb) / 2;
                        double r = i == 2 ? middle : one.Length == 3 ? (i == 0 ? ra : rb) : (i == 0 ? 2 * ra + rb : ra + 2 * rb) / 3;
                        width = 2 * Math.PI * Math.Max(r, 0);
                        widthAcross = 2 * Math.PI * Math.Max(r, middle); // also holds on the axis
                    }
                    var (nx, ny) = directions.Normal(s, mesh.Nodes[one[i]]);
                    double along = s.Bond * length * share[i] * width, normal = across * length * share[i] * widthAcross;
                    if (s.Friction is { } friction)
                    {
                        // from the first element to the second
                        Node corner = Nodes[Enumerable.Range(s.Element1 * 3, 3).Select(CornerNode).First(n => n != s.A && n != s.B)];
                        if ((Nodes[s.A].X - corner.X) * nx + (Nodes[s.A].Y - corner.Y) * ny < 0) (nx, ny) = (-nx, -ny);
                        var (key, sign) = one[i] < two[i] ? ((one[i], two[i]), 1) : ((two[i], one[i]), -1);
                        if (!contacts.TryGetValue(key, out var faces)) contacts[key] = faces = new List<ContactPart.Face>();
                        // stiff enough next to the softer side; more makes the balance harder to find, and rounding visible if the other side is very stiff
                        double softer = 0.1 * Math.Min(Young(s.Element1), Young(s.Element2)) / Math.Max(Young(s.Element1), Young(s.Element2));
                        faces.Add(new ContactPart.Face(sign * nx, sign * ny, normal * softer, friction, s.Gap));
                        continue;
                    }
                    if (!springs.TryGetValue((one[i], two[i]), out var k)) springs[(one[i], two[i])] = k = new double[3];
                    k[0] += along * ny * ny + normal * nx * nx;
                    k[1] += (normal - along) * nx * ny;
                    k[2] += along * nx * nx + normal * ny * ny;
                }
            }
            foreach (var (pair, k) in springs)
            {
                yield return new Part(new[] { pair.Item1, pair.Item2 }, Materials.Length, new[]
                {
                    k[0], k[1], -k[0], -k[1],
                    k[1], k[2], -k[1], -k[2],
                    -k[0], -k[1], k[0], k[1],
                    -k[1], -k[2], k[1], k[2]
                }, null);
            }

            foreach (var (pair, faces) in contacts) yield return new ContactPart(pair.Item1, pair.Item2, Materials.Length, faces);

            double Young(int element) => Materials[MaterialOf(element)].YoungModulus;

            // The two ends of the side as this element sees them, and its middle.
            int[] OwnSide(Sliding s, int element)
            {
                int Own(int node) => Enumerable.Range(element * 3, 3).Where(c => CornerNode(c) == node).Select(c => mesh.Split?.Corners[c] ?? node).First();
                return mesh.SideOf(Own(s.A), Own(s.B));
            }
        }

        /// <summary>
        /// Direction across a border. Where an outline is smooth, a circle for example, it turns evenly along the edges;
        /// the corners of the polygon would otherwise lock into each other.
        /// </summary>
        private sealed class BorderDirections
        {
            private readonly Model model;
            private readonly Dictionary<int, List<(Node A, Node B, (double X, double Y) AtA, (double X, double Y) AtB)>> edges = new();

            public BorderDirections(Model model)
            {
                this.model = model;
                for (int i = 0; i < model.Regions.Length; i++)
                {
                    var outline = model.Shape.Outlines[model.Regions[i].Contour];
                    int n = outline.Length;
                    var normals = outline.Select((a, k) => Across(a, outline[(k + 1) % n])).ToArray();
                    edges[model.Layers.Length + 1 + i] = outline.Select((a, k) =>
                    {
                        var b = outline[(k + 1) % n];
                        return (new Node(0, a.X, a.Y), new Node(0, b.X, b.Y), At(k, k - 1), At(k, k + 1));
                    }).ToList();

                    // at the end of edge k where it meets the other one
                    (double X, double Y) At(int k, int other)
                    {
                        if (MeshGenerator.IsCorner(outline, Math.Max(k, other) % n)) return normals[k];
                        var (u, v) = (normals[k], normals[(other + n) % n]);
                        return Unit(u.X + v.X, u.Y + v.Y);
                    }
                }
            }

            public (double X, double Y) Normal(Sliding s, Node at)
            {
                Node a = model.Nodes[s.A], b = model.Nodes[s.B];
                foreach (int material in new[] { model.MaterialOf(s.Element1), model.MaterialOf(s.Element2) })
                {
                    if (!edges.TryGetValue(material, out var outline)) continue;
                    foreach (var (p, q, atP, atQ) in outline)
                    {
                        if (!a.IsBetween(p, q) || !b.IsBetween(p, q)) continue;
                        double dx = q.X - p.X, dy = q.Y - p.Y, t = ((at.X - p.X) * dx + (at.Y - p.Y) * dy) / (dx * dx + dy * dy);
                        return Unit(atP.X + t * (atQ.X - atP.X), atP.Y + t * (atQ.Y - atP.Y));
                    }
                }
                return Across((a.X, a.Y), (b.X, b.Y));
            }

            private static (double X, double Y) Across((double X, double Y) a, (double X, double Y) b) => Unit(b.Y - a.Y, a.X - b.X);

            private static (double X, double Y) Unit(double x, double y)
            {
                double length = Math.Sqrt(x * x + y * y);
                return (x / length, y / length);
            }
        }
    }
}
