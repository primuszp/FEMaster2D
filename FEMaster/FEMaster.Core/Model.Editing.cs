using System;
using System.Collections.Generic;
using System.Linq;

namespace FEMaster.Core
{
    // Changes to nodes and to what is given on them. The arrays are replaced, never written into.
    public partial class Model
    {
        /// <summary>Cheap copy for undo and editing; the arrays are shared.</summary>
        public Model Snapshot() => (Model)MemberwiseClone();

        public void ClearResults()
        {
            Deformations = Reactions = CornerStrains = CornerStresses = CornerPlastic = Temperatures = null;
            Split = null;
            Failure = null;
            TimeSteps = Array.Empty<TimeStep>();
        }

        /// <summary>Fixes or frees the nodes; null leaves that direction as it is.</summary>
        public void SetSupport(ICollection<int> nodes, bool? fixX, bool? fixY)
        {
            var fix = new Dictionary<int, (int X, int Y)>();
            foreach (var s in Supports)
            {
                fix.TryGetValue(s.NodeNo - 1, out var r);
                fix[s.NodeNo - 1] = (r.X | s.RestraintX, r.Y | s.RestraintY);
            }
            foreach (int n in nodes)
            {
                fix.TryGetValue(n, out var r);
                fix[n] = (fixX.HasValue ? (fixX.Value ? 1 : 0) : r.X, fixY.HasValue ? (fixY.Value ? 1 : 0) : r.Y);
            }
            Supports = fix.Where(f => f.Value != (0, 0))
                .Select((f, i) => new Support(i + 1, f.Key + 1, f.Value.X, f.Value.Y)).ToArray();
        }

        /// <summary>Sets the force on every given node; null leaves that direction as it is.</summary>
        public void SetLoad(ICollection<int> nodes, double? fx, double? fy)
        {
            var present = PointLoads.ToLookup(l => l.NodeNo - 1);
            SetLoads(nodes.ToDictionary(n => n, n => (fx ?? present[n].Sum(l => l.Fx), fy ?? present[n].Sum(l => l.Fy))));
        }

        /// <summary>Replaces the force on the given nodes.</summary>
        public void SetLoads(Dictionary<int, (double Fx, double Fy)> loads)
        {
            PointLoads = PointLoads.Where(l => !loads.ContainsKey(l.NodeNo - 1))
                .Select(l => (Node: l.NodeNo - 1, l.Fx, l.Fy))
                .Concat(loads.Where(l => l.Value != (0, 0)).Select(l => (Node: l.Key, l.Value.Fx, l.Value.Fy)))
                .Select((l, i) => new PointLoad(i + 1, l.Node + 1, l.Fx, l.Fy)).ToArray();
        }

        /// <summary>
        /// Shares a total force between the nodes: evenly along the boundary edges they cover
        /// (a uniform edge load), or equally if they cover none.
        /// </summary>
        public void DistributeLoad(ICollection<int> nodes, double fx, double fy)
        {
            var weights = nodes.ToDictionary(n => n, n => 0.0);
            foreach (var (a, b, _) in BoundaryEdges())
            {
                if (!weights.ContainsKey(a) || !weights.ContainsKey(b)) continue;
                var (shareA, shareB) = EdgeShares(a, b);
                weights[a] += shareA;
                weights[b] += shareB;
            }
            double total = weights.Values.Sum();
            SetLoads(weights.ToDictionary(w => w.Key, w =>
            {
                double share = total > 0 ? w.Value / total : 1.0 / weights.Count;
                return (fx * share, fy * share);
            }));
        }

        public void MoveNodes(ICollection<int> moved, double dx, double dy)
        {
            var nodes = (Node[])Nodes.Clone();
            foreach (int i in moved)
                nodes[i] = new Node(nodes[i].NodeNo, nodes[i].X + dx, nodes[i].Y + dy);

            foreach (var e in Elements)
            {
                double before = CsTriangle.SignedDoubleArea(Nodes[e.Node1 - 1], Nodes[e.Node2 - 1], Nodes[e.Node3 - 1]);
                double after = CsTriangle.SignedDoubleArea(nodes[e.Node1 - 1], nodes[e.Node2 - 1], nodes[e.Node3 - 1]);
                if (before * after <= 0 && before != 0)
                    throw new InvalidOperationException($"The move would turn element {e.ElementNo} inside out.");
            }
            Nodes = nodes;
        }

        /// <summary>Deletes nodes together with their elements, supports and loads.</summary>
        public void DeleteNodes(ICollection<int> deleted)
        {
            var map = new int[NodesNo];
            var nodes = new List<Node>();
            for (int i = 0; i < NodesNo; i++)
            {
                if (deleted.Contains(i)) continue;
                nodes.Add(new Node(nodes.Count + 1, Nodes[i].X, Nodes[i].Y));
                map[i] = nodes.Count;
            }
            int Map(int nodeNo) => map[nodeNo - 1];

            Elements = Elements.Where(e => Map(e.Node1) > 0 && Map(e.Node2) > 0 && Map(e.Node3) > 0)
                .Select((e, i) => new TriangleElement(i + 1, Map(e.Node1), Map(e.Node2), Map(e.Node3))).ToArray();
            Supports = Supports.Where(s => Map(s.NodeNo) > 0)
                .Select((s, i) => new Support(i + 1, Map(s.NodeNo), s.RestraintX, s.RestraintY)).ToArray();
            PointLoads = PointLoads.Where(l => Map(l.NodeNo) > 0)
                .Select((l, i) => new PointLoad(i + 1, Map(l.NodeNo), l.Fx, l.Fy)).ToArray();
            Nodes = nodes.ToArray();
        }
    }
}
