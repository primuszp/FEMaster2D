using System.Collections.Generic;
using System.Linq;

namespace FEMaster.Core
{
    // Uniform refinement: the middles of the sides split every triangle into four.
    //
    //        n3
    //       /  \
    //     m31 - m23
    //     / \  / \
    //    n1 - m12 - n2
    //
    public static class MeshRefiner
    {
        /// <summary>Loads stay on their nodes. The element sizes of a generated mesh become those of the refined one.</summary>
        public static void Refine(Model model)
        {
            var nodes = new List<Node>(model.Nodes);
            var elements = new List<TriangleElement>(model.ElementsNo * 4);
            var middles = new Dictionary<(int, int), int>(); // node number in the middle of a side

            foreach (var e in model.Elements)
            {
                int m12 = Middle(e.Node1, e.Node2), m23 = Middle(e.Node2, e.Node3), m31 = Middle(e.Node3, e.Node1);
                Add(e.Node1, m12, m31); // turned the same way as the whole
                Add(m12, e.Node2, m23);
                Add(m31, m23, e.Node3);
                Add(m12, m23, m31);
            }

            // A supported boundary edge stays supported along its whole length.
            var fix = new Dictionary<int, (int X, int Y)>();
            foreach (var s in model.Supports)
            {
                fix.TryGetValue(s.NodeNo, out var r);
                fix[s.NodeNo] = (r.X | s.RestraintX, r.Y | s.RestraintY);
            }
            var supports = new List<Support>(model.Supports);
            foreach (var (i, j, _) in model.BoundaryEdges())
            {
                if (!fix.TryGetValue(i + 1, out var p) || !fix.TryGetValue(j + 1, out var q)) continue;
                if ((p.X & q.X) == 1 || (p.Y & q.Y) == 1)
                    supports.Add(new Support(supports.Count + 1, Middle(i + 1, j + 1), p.X & q.X, p.Y & q.Y));
            }

            if (model.IsMeshGenerated)
            {
                model.MeshSize = MeshGenerator.ElementSize(model) / 2;
                model.MeshGrowth /= 2;
                model.Layers = model.Layers.Select(l => l with { MeshSize = l.MeshSize / 2 }).ToArray();
                model.Regions = model.Regions.Select(r => r with { MeshSize = r.MeshSize / 2 }).ToArray();
            }
            model.ClearResults();
            model.Nodes = nodes.ToArray();
            model.Elements = elements.ToArray();
            model.Supports = supports.ToArray();

            void Add(int a, int b, int c) => elements.Add(new TriangleElement(elements.Count + 1, a, b, c));

            int Middle(int a, int b)
            {
                var side = a < b ? (a, b) : (b, a);
                if (middles.TryGetValue(side, out int middle)) return middle;
                Node p = model.Nodes[a - 1], q = model.Nodes[b - 1];
                nodes.Add(new Node(nodes.Count + 1, (p.X + q.X) * 0.5, (p.Y + q.Y) * 0.5));
                return middles[side] = nodes.Count;
            }
        }
    }
}
