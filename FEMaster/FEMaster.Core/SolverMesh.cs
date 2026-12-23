using System.Collections.Generic;

namespace FEMaster.Core
{
    /// <summary>
    /// The mesh as the solver sees it. With quadratic elements every side has one more node in its middle;
    /// those nodes follow the nodes of the model and exist only here.
    /// </summary>
    internal sealed class SolverMesh
    {
        private readonly Dictionary<(int, int), int> middles = new Dictionary<(int, int), int>();

        public Node[] Nodes { get; }

        public int PerElement { get; }

        /// <summary>Node indices, <see cref="PerElement"/> for each element.</summary>
        public int[] Connectivity { get; }

        public IEnumerable<KeyValuePair<(int A, int B), int>> Middles => middles;

        public SolverMesh(Model model)
        {
            PerElement = model.QuadraticElements ? 6 : 3;
            Connectivity = new int[model.ElementsNo * PerElement];
            var nodes = new List<Node>(model.Nodes);
            for (int i = 0; i < model.ElementsNo; i++)
            {
                var e = model.Elements[i];
                int at = i * PerElement;
                int a = Connectivity[at] = e.Node1 - 1, b = Connectivity[at + 1] = e.Node2 - 1, c = Connectivity[at + 2] = e.Node3 - 1;
                if (PerElement == 3) continue;
                Connectivity[at + 3] = AddMiddle(a, b);
                Connectivity[at + 4] = AddMiddle(b, c);
                Connectivity[at + 5] = AddMiddle(c, a);
            }
            Nodes = nodes.ToArray();

            int AddMiddle(int p, int q)
            {
                var key = p < q ? (p, q) : (q, p);
                if (!middles.TryGetValue(key, out int middle))
                {
                    middles[key] = middle = nodes.Count;
                    nodes.Add(new Node(nodes.Count + 1, (nodes[p].X + nodes[q].X) / 2, (nodes[p].Y + nodes[q].Y) / 2));
                }
                return middle;
            }
        }

        /// <summary>The nodes of a side: its ends, and its middle if it has one.</summary>
        public int[] Side(int a, int b)
            => middles.TryGetValue(a < b ? (a, b) : (b, a), out int middle) ? new[] { a, b, middle } : new[] { a, b };
    }
}
