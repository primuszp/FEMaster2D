using System;
using System.Collections.Generic;
using System.Linq;

namespace FEMaster.Core
{
    /// <summary>
    /// The mesh as the solver sees it. Where materials can slide on each other, the nodes between them are split:
    /// the copies follow the nodes of the model. With quadratic elements every side has one more node in its middle;
    /// those come last and exist only here.
    /// </summary>
    internal sealed class SolverMesh
    {
        private readonly Dictionary<(int, int), int> middles = new Dictionary<(int, int), int>();
        private readonly Dictionary<(int, int), (int A, int B)> splitSides = new Dictionary<(int, int), (int, int)>();
        private readonly ILookup<int, int> copies;

        public Node[] Nodes { get; }

        public int PerElement { get; }

        /// <summary>Node indices, <see cref="PerElement"/> for each element.</summary>
        public int[] Connectivity { get; }

        /// <summary>The split nodes; null if there are none.</summary>
        public Split Split { get; }

        public IEnumerable<KeyValuePair<(int A, int B), int>> Middles => middles;

        /// <param name="sliding">Sides between two elements that can slide on each other.</param>
        public SolverMesh(Model model, IReadOnlyCollection<(int A, int B)> sliding)
        {
            var corners = model.Elements.SelectMany(e => new[] { e.Node1 - 1, e.Node2 - 1, e.Node3 - 1 }).ToArray();
            var nodes = new List<Node>(model.Nodes);
            var origins = sliding.Count > 0 ? SplitNodes(model, corners, sliding, nodes) : new List<int>();
            if (origins.Count > 0) Split = new Split(corners, origins.ToArray());
            copies = origins.Select((origin, i) => (origin, i)).ToLookup(c => c.origin, c => model.NodesNo + c.i);

            PerElement = model.QuadraticElements ? 6 : 3;
            Connectivity = new int[model.ElementsNo * PerElement];
            for (int i = 0; i < model.ElementsNo; i++)
            {
                int at = i * PerElement;
                for (int k = 0; k < 3; k++)
                {
                    int a = Connectivity[at + k] = corners[i * 3 + k], b = corners[i * 3 + (k + 1) % 3];
                    if (PerElement == 6) Connectivity[at + 3 + k] = AddMiddle(a, b);
                    int p = OriginOf(a), q = OriginOf(b);
                    if (p != a || q != b) splitSides[Key(p, q)] = p < q ? (a, b) : (b, a);
                }
            }
            Nodes = nodes.ToArray();

            int AddMiddle(int p, int q)
            {
                if (!middles.TryGetValue(Key(p, q), out int middle))
                {
                    middles[Key(p, q)] = middle = nodes.Count;
                    nodes.Add(new Node(nodes.Count + 1, (nodes[p].X + nodes[q].X) / 2, (nodes[p].Y + nodes[q].Y) / 2));
                }
                return middle;
            }
        }

        private static (int, int) Key(int a, int b) => a < b ? (a, b) : (b, a);

        /// <summary>The node of the model that a corner node belongs to.</summary>
        public int OriginOf(int node) => Split?.OriginOf(node) ?? node;

        /// <summary>A node of the model and its copies.</summary>
        public IEnumerable<int> AllOf(int node) => copies[node].Prepend(node);

        /// <summary>The nodes of a side on the outside of the body: its ends, and its middle if it has one.</summary>
        public int[] Side(int a, int b)
        {
            if (splitSides.TryGetValue(Key(a, b), out var own)) (a, b) = a < b ? own : (own.B, own.A);
            return SideOf(a, b);
        }

        /// <summary>Same for a side of an element, by its own nodes.</summary>
        public int[] SideOf(int a, int b) => middles.TryGetValue(Key(a, b), out int middle) ? new[] { a, b, middle } : new[] { a, b };

        /// <summary>Elimination order: that of the whole body, with the copies of a node next to each other.</summary>
        public int[] Order()
        {
            if (Split == null) return NestedDissection.Order(Nodes, Connectivity, PerElement);
            var whole = Enumerable.Range(0, Nodes.Length).Select(OriginOf).ToArray();
            var first = new Dictionary<(int, int), int>();
            foreach (var (side, middle) in middles)
            {
                var key = Key(OriginOf(side.Item1), OriginOf(side.Item2));
                if (!first.TryAdd(key, middle)) whole[middle] = first[key];
            }
            var together = Enumerable.Range(0, Nodes.Length).ToLookup(i => whole[i]);
            return NestedDissection.Order(Nodes, Connectivity.Select(n => whole[n]).ToArray(), PerElement).SelectMany(n => together[n]).ToArray();
        }

        // Elements around a node that hang together without crossing a sliding side share it; every other group gets a copy.
        private static List<int> SplitNodes(Model model, int[] corners, IReadOnlyCollection<(int A, int B)> sliding, List<Node> nodes)
        {
            var slides = sliding.Select(s => Key(s.A, s.B)).ToHashSet();
            var touched = sliding.SelectMany(s => new[] { s.A, s.B }).ToHashSet();
            var group = Enumerable.Range(0, corners.Length).ToArray();
            var sides = new Dictionary<(int, int), (int P, int Q)>();
            for (int i = 0; i < corners.Length; i++)
            {
                int j = i - i % 3 + (i + 1) % 3;
                var key = Key(corners[i], corners[j]);
                if (slides.Contains(key) || !(touched.Contains(key.Item1) || touched.Contains(key.Item2))) continue;
                var (p, q) = corners[i] < corners[j] ? (i, j) : (j, i);
                if (sides.TryGetValue(key, out var other)) { Join(p, other.P); Join(q, other.Q); }
                else sides[key] = (p, q);
            }

            var origins = new List<int>();
            foreach (var around in Enumerable.Range(0, corners.Length).Where(i => touched.Contains(corners[i])).GroupBy(i => corners[i]).ToList())
            {
                // the first material keeps the node, so that its results are those of the node
                foreach (var part in around.GroupBy(Find).OrderBy(g => g.Min(i => model.MaterialOf(i / 3))).Skip(1).ToList())
                {
                    foreach (int i in part) corners[i] = nodes.Count;
                    origins.Add(around.Key);
                    nodes.Add(model.Nodes[around.Key]);
                }
            }
            return origins;

            int Find(int i)
            {
                while (group[i] != i) i = group[i] = group[group[i]];
                return i;
            }

            void Join(int a, int b) => group[Find(a)] = Find(b);
        }
    }

    /// <summary>
    /// Nodes that move differently on two sides, because materials slide there. Displacements have an entry for every node,
    /// which belongs to the first material, and after these one for every copy.
    /// </summary>
    /// <param name="Corners">Entry of each element corner, three for each element.</param>
    /// <param name="Origins">Node index of each copy.</param>
    public sealed record Split(int[] Corners, int[] Origins)
    {
        internal int Nodes { get; } = Corners.Max() + 1 - Origins.Length;

        public int OriginOf(int entry) => entry >= Nodes && entry < Nodes + Origins.Length ? Origins[entry - Nodes] : entry;
    }
}
