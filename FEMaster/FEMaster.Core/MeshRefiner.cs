using System.Collections.Generic;
using System.Linq;

namespace FEMaster.Core
{
    // Uniform 1-to-4 triangle refinement by edge midpoint splitting.
    //
    //        n3
    //       /  \
    //     m13 - m23
    //     / \  / \
    //    n1 - m12 - n2
    //
    // Each original triangle becomes 4 child triangles.
    // Shared edges produce only one midpoint node (dictionary lookup).
    public static class MeshRefiner
    {
        public static Model Refine(Model source)
        {
            var edgeMid = new Dictionary<long, int>(); // edge key → new node index (1-based)
            var nodes   = new List<Node>(source.NodesNo * 2);
            var elems   = new List<TriangleElement>(source.ElementsNo * 4);

            // Copy original nodes
            for (int i = 0; i < source.NodesNo; i++)
                nodes.Add(new Node(source.Nodes[i].NodeNo,
                                   source.Nodes[i].X,
                                   source.Nodes[i].Y));

            int nextNodeNo = source.NodesNo + 1;
            int nextElemNo = 1;

            for (int e = 0; e < source.ElementsNo; e++)
            {
                int a = source.Elements[e].Node1;
                int b = source.Elements[e].Node2;
                int c = source.Elements[e].Node3;

                int mab = GetOrCreateMidpoint(a, b, ref nextNodeNo, nodes, source, edgeMid);
                int mbc = GetOrCreateMidpoint(b, c, ref nextNodeNo, nodes, source, edgeMid);
                int mca = GetOrCreateMidpoint(c, a, ref nextNodeNo, nodes, source, edgeMid);

                // 4 sub-triangles (same winding as parent)
                elems.Add(new TriangleElement(nextElemNo++, a,   mab, mca));
                elems.Add(new TriangleElement(nextElemNo++, mab, b,   mbc));
                elems.Add(new TriangleElement(nextElemNo++, mca, mbc, c  ));
                elems.Add(new TriangleElement(nextElemNo++, mab, mbc, mca));
            }

            var result = source.Snapshot(); // loads stay on the original nodes
            result.ClearResults();
            result.Nodes = nodes.ToArray();
            if (source.IsMeshGenerated) result.MeshSize = MeshGenerator.ElementSize(source) / 2;
            if (source.IsMeshGenerated) result.MeshGrowth = source.MeshGrowth / 2;
            if (source.IsMeshGenerated) result.Layers = source.Layers.Select(l => l with { MeshSize = l.MeshSize / 2 }).ToArray();
            if (source.IsMeshGenerated) result.Regions = source.Regions.Select(r => r with { MeshSize = r.MeshSize / 2 }).ToArray();
            result.Elements = elems.ToArray();

            // A supported boundary edge stays supported along its whole length.
            var restraint = new Dictionary<int, (int X, int Y)>();
            foreach (var s in source.Supports)
            {
                restraint.TryGetValue(s.NodeNo, out var r);
                restraint[s.NodeNo] = (r.X | s.RestraintX, r.Y | s.RestraintY);
            }
            var supports = new List<Support>(source.Supports);
            foreach (var (i, j, _) in source.BoundaryEdges())
            {
                if (!restraint.TryGetValue(i + 1, out var p) || !restraint.TryGetValue(j + 1, out var q)) continue;
                if ((p.X & q.X) == 1 || (p.Y & q.Y) == 1)
                    supports.Add(new Support(supports.Count + 1, edgeMid[EdgeKey(i + 1, j + 1)], p.X & q.X, p.Y & q.Y));
            }
            result.Supports = supports.ToArray();

            return result;
        }

        private static int GetOrCreateMidpoint(
            int a, int b,
            ref int nextNodeNo,
            List<Node> nodes,
            Model source,
            Dictionary<long, int> edgeMid)
        {
            long key = EdgeKey(a, b);
            if (edgeMid.TryGetValue(key, out int mid))
                return mid;

            // Create midpoint node
            double x = (source.Nodes[a - 1].X + source.Nodes[b - 1].X) * 0.5;
            double y = (source.Nodes[a - 1].Y + source.Nodes[b - 1].Y) * 0.5;
            nodes.Add(new Node(nextNodeNo, x, y));
            edgeMid[key] = nextNodeNo;
            return nextNodeNo++;
        }

        // Symmetric edge key: same value for (a,b) and (b,a)
        private static long EdgeKey(int a, int b) =>
            a < b ? ((long)a << 32) | (uint)b
                  : ((long)b << 32) | (uint)a;
    }
}
