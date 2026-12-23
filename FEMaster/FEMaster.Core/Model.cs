using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace FEMaster.Core
{
    /// <summary>
    /// A 2D problem and its results. Arrays may be shared between snapshots:
    /// replace them when editing, never write into them.
    /// </summary>
    public partial class Model
    {
        #region Properties

        public int NodesNo => Nodes.Length;

        public int LoadsNo => PointLoads.Length;

        public int ElementsNo => Elements.Length;

        public int SupportsNo => Supports.Length;

        public double Thickness { get; set; } = 1;

        public double YoungModulus { get; set; } = 210000;

        public double PoissonRatio { get; set; } = 0.3;

        public ProblemTypes ProblemType { get; set; }

        private Layer[] layers = Array.Empty<Layer>();

        /// <summary>Layers below the project material, kept in order from the top down.</summary>
        public Layer[] Layers
        {
            get => layers;
            set => layers = value.OrderByDescending(l => l.Top).ToArray();
        }

        public Node[] Nodes { get; set; } = Array.Empty<Node>();

        public TriangleElement[] Elements { get; set; } = Array.Empty<TriangleElement>();

        public PointLoad[] PointLoads { get; set; } = Array.Empty<PointLoad>();

        public Support[] Supports { get; set; } = Array.Empty<Support>();

        /// <summary>Closed outlines; an outline inside another one is a hole.</summary>
        public (double X, double Y)[][] Contours { get; set; } = Array.Empty<(double, double)[]>();

        /// <summary>Largest element size for mesh generation, 0 = automatic.</summary>
        public double MeshSize { get; set; }

        /// <summary>True if the mesh was generated from <see cref="Contours"/>, so it may be regenerated.</summary>
        public bool IsMeshGenerated { get; set; }

        #endregion

        #region Results

        /// <summary>Ux, Uy per node.</summary>
        public double[] Deformations { get; private set; }

        /// <summary>Support forces Rx, Ry per node.</summary>
        public double[] Reactions { get; private set; }

        /// <summary>Epsilon x, epsilon y, gamma xy, epsilon z (hoop) per element.</summary>
        public double[] Strains { get; private set; }

        /// <summary>Sigma x, sigma y, tau xy, sigma z (hoop) per element.</summary>
        public double[] Stresses { get; private set; }

        public bool HasResults => Deformations != null;

        public double GetDeformationX(int nodeIndex) => HasResults ? Deformations[nodeIndex * 2] : 0;
        public double GetDeformationY(int nodeIndex) => HasResults ? Deformations[nodeIndex * 2 + 1] : 0;

        public double GetElementValue(ResultType type, int element)
        {
            int k = element * 4;
            switch (type)
            {
                case ResultType.SigmaX: return Stresses[k];
                case ResultType.SigmaY: return Stresses[k + 1];
                case ResultType.TauXY: return Stresses[k + 2];
                case ResultType.EpsilonX: return Strains[k];
                case ResultType.EpsilonY: return Strains[k + 1];
                case ResultType.GammaXY: return Strains[k + 2];
                case ResultType.SigmaZ: return Stresses[k + 3];
                case ResultType.EpsilonZ: return Strains[k + 3];
                case ResultType.VonMises:
                    double sx = Stresses[k], sy = Stresses[k + 1], t = Stresses[k + 2], sz = Stresses[k + 3];
                    return Math.Sqrt(0.5 * ((sx - sy) * (sx - sy) + (sy - sz) * (sy - sz) + (sz - sx) * (sz - sx)) + 3 * t * t);
                default: throw new ArgumentOutOfRangeException(nameof(type));
            }
        }

        /// <summary>
        /// Values of a result at the three corners of every element, with the limits for its color scale.
        /// Element results are averaged at the nodes, but only within a layer, because stresses jump between
        /// materials. The limits are those of the elements, so peaks are not hidden.
        /// </summary>
        public double[] GetCornerValues(ResultType type, out double min, out double max)
        {
            var corners = new double[ElementsNo * 3];
            min = double.MaxValue;
            max = double.MinValue;

            if (type >= ResultType.Ux)
            {
                for (int i = 0; i < corners.Length; i++)
                {
                    int n = Corner(i) - 1;
                    double x = Deformations[n * 2], y = Deformations[n * 2 + 1];
                    double v = type == ResultType.Ux ? x : type == ResultType.Uy ? y : Math.Sqrt(x * x + y * y);
                    corners[i] = v;
                    min = Math.Min(min, v);
                    max = Math.Max(max, v);
                }
                return corners;
            }

            int perNode = Layers.Length + 1; // one average per node and layer
            var sums = new double[NodesNo * perNode];
            var counts = new int[NodesNo * perNode];
            var slots = new int[corners.Length];
            for (int i = 0; i < ElementsNo; i++)
            {
                double v = GetElementValue(type, i);
                min = Math.Min(min, v);
                max = Math.Max(max, v);
                int layer = LayerOf(Elements[i]);
                for (int k = i * 3; k < i * 3 + 3; k++)
                {
                    int slot = slots[k] = (Corner(k) - 1) * perNode + layer;
                    sums[slot] += v;
                    counts[slot]++;
                }
            }
            for (int i = 0; i < corners.Length; i++) corners[i] = sums[slots[i]] / counts[slots[i]];
            return corners;

            int Corner(int i)
            {
                var e = Elements[i / 3];
                return i % 3 == 0 ? e.Node1 : i % 3 == 1 ? e.Node2 : e.Node3;
            }
        }

        #endregion

        #region Editing

        /// <summary>Cheap copy for undo and editing; the arrays are shared.</summary>
        public Model Snapshot() => (Model)MemberwiseClone();

        public void ClearResults()
        {
            Deformations = Reactions = Strains = Stresses = null;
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

        /// <summary>Edges that belong to one element only, with the third node of that element, as node indices.</summary>
        public List<(int A, int B, int Apex)> BoundaryEdges()
        {
            var single = new Dictionary<(int, int), int>();
            foreach (var e in Elements)
            {
                Toggle(e.Node1 - 1, e.Node2 - 1, e.Node3 - 1);
                Toggle(e.Node2 - 1, e.Node3 - 1, e.Node1 - 1);
                Toggle(e.Node3 - 1, e.Node1 - 1, e.Node2 - 1);
            }
            return single.Select(s => (s.Key.Item1, s.Key.Item2, s.Value)).ToList();

            void Toggle(int a, int b, int apex)
            {
                var edge = a < b ? (a, b) : (b, a);
                if (!single.Remove(edge)) single.Add(edge, apex);
            }
        }

        private double Distance(int a, int b)
        {
            return Math.Sqrt(Math.Pow(Nodes[a].X - Nodes[b].X, 2) + Math.Pow(Nodes[a].Y - Nodes[b].Y, 2));
        }

        /// <summary>0 = project material, i = Layers[i - 1].</summary>
        public int LayerAt(double y)
        {
            int i = 0;
            while (i < layers.Length && layers[i].Top >= y) i++;
            return i;
        }

        private int LayerOf(TriangleElement e)
            => layers.Length == 0 ? 0 : LayerAt((Nodes[e.Node1 - 1].Y + Nodes[e.Node2 - 1].Y + Nodes[e.Node3 - 1].Y) / 3);

        /// <summary>Throws if the material data has no physical meaning.</summary>
        public void ValidateMaterial()
        {
            Validate(new Layer(0, YoungModulus, PoissonRatio, MeshSize));
            foreach (var layer in Layers) Validate(layer);
            if (Layers.Select(l => l.Top).Distinct().Count() < Layers.Length)
                throw new InvalidOperationException("Two layers have the same top.");
            if (!(Thickness > 0) || double.IsInfinity(Thickness))
                throw new InvalidOperationException("The thickness must be positive.");
        }

        private void Validate(Layer l)
        {
            if (!double.IsFinite(l.Top)) throw new InvalidOperationException("The top of a layer must be a finite number.");
            if (!(l.YoungModulus > 0) || double.IsInfinity(l.YoungModulus))
                throw new InvalidOperationException("Young's modulus must be positive.");
            if (!(l.PoissonRatio > -1 && l.PoissonRatio <= 0.5) || (ProblemType != ProblemTypes.PlaneStress && l.PoissonRatio == 0.5))
                throw new InvalidOperationException("Poisson's ratio must be between -1 and 0.5 (below 0.5 unless plane stress).");
            if (!(l.MeshSize >= 0) || double.IsInfinity(l.MeshSize))
                throw new InvalidOperationException("The element size cannot be negative.");
        }

        #endregion

        #region Analysis

        public void Analyse()
        {
            if (ElementsNo == 0) throw new InvalidOperationException("The model has no elements.");
            ValidateMaterial();

            int nDof = NodesNo * 2;
            var materials = Layers.Select(l => new Elasticity(l.YoungModulus, l.PoissonRatio, ProblemType))
                .Prepend(new Elasticity(YoungModulus, PoissonRatio, ProblemType)).ToArray();
            var elasticity = Elements.Select(e => materials[LayerOf(e)]).ToArray();
            var triangles = new CsTriangle[ElementsNo];

            bool axisymmetric = ProblemType == ProblemTypes.Axisymmetric;
            double axis = 1e-9 * Nodes.Max(n => Math.Abs(n.X)); // anything closer is on the axis
            if (axisymmetric && Nodes.Any(n => n.X < -axis))
                throw new InvalidOperationException("An axisymmetric model must lie on the right of the axis (X >= 0).");

            // Nodes without elements have no stiffness, so they stay out of the system.
            var free = new bool[nDof];
            for (int i = 0; i < ElementsNo; i++)
            {
                var e = Elements[i];
                triangles[i] = new CsTriangle(Nodes[e.Node1 - 1], Nodes[e.Node2 - 1], Nodes[e.Node3 - 1], Thickness, axisymmetric);
                if (!(triangles[i].Volume > 0))
                    throw new InvalidOperationException($"Element {e.ElementNo} has zero area.");

                foreach (int n in new[] { e.Node1, e.Node2, e.Node3 })
                    free[n * 2 - 2] = free[n * 2 - 1] = true;
            }

            var loads = new double[nDof];
            foreach (var load in PointLoads)
            {
                int dof = (load.NodeNo - 1) * 2;
                if (!free[dof])
                    throw new InvalidOperationException($"Node {load.NodeNo} is loaded but belongs to no element.");
                loads[dof] += load.Fx;
                loads[dof + 1] += load.Fy;
            }

            var isFixed = new bool[nDof];
            foreach (var support in Supports)
            {
                if (support.RestraintX == 1) isFixed[support.NodeNo * 2 - 2] = true;
                if (support.RestraintY == 1) isFixed[support.NodeNo * 2 - 1] = true;
            }
            ApplyConditions(isFixed, loads);
            for (int i = 0; i < nDof; i++)
                if (isFixed[i] || (axisymmetric && i % 2 == 0 && Nodes[i / 2].X <= axis)) free[i] = false; // no radial motion on the axis

            var infinite = InfiniteElements(materials, loads);
            double[] u = Solve(triangles, elasticity, infinite, free, loads);

            var strains = new double[ElementsNo * 4];
            var stresses = new double[ElementsNo * 4];
            var reactions = new double[nDof];
            Span<int> dofs = stackalloc int[6];
            Span<double> ue = stackalloc double[6];
            for (int i = 0; i < ElementsNo; i++)
            {
                GetElementDofs(i, dofs);
                for (int j = 0; j < 6; j++) ue[j] = u[dofs[j]];

                var stress = stresses.AsSpan(i * 4, 4);
                triangles[i].Strain(ue, strains.AsSpan(i * 4, 4));
                elasticity[i].Stress(strains.AsSpan(i * 4, 4), stress);

                triangles[i].NodalForces(stress, ue);
                for (int j = 0; j < 6; j++) reactions[dofs[j]] += ue[j];
            }
            foreach (var (a, b, stiffness) in infinite)
            {
                int[] at = { a * 2, a * 2 + 1, b * 2, b * 2 + 1 };
                for (int i = 0; i < 4; i++)
                    for (int j = 0; j < 4; j++) reactions[at[i]] += stiffness[i * 4 + j] * u[at[j]];
            }
            for (int i = 0; i < nDof; i++)
                reactions[i] = isFixed[i] ? reactions[i] - loads[i] : 0;

            Strains = strains;
            Stresses = stresses;
            Reactions = reactions;
            Deformations = u; // last: HasResults depends on it
        }

        private double[] Solve(CsTriangle[] triangles, Elasticity[] elasticity,
            List<(int A, int B, double[] Stiffness)> infinite, bool[] free, double[] loads)
        {
            var map = new int[free.Length];
            Array.Fill(map, -1);
            int nFree = 0;
            foreach (int node in NestedDissection.Order(Nodes, Elements))
            {
                if (free[node * 2]) map[node * 2] = nFree++;
                if (free[node * 2 + 1]) map[node * 2 + 1] = nFree++;
            }

            // upper triangle of each 6x6 element matrix = 21 entries, of a 4x4 one = 10
            int size = ElementsNo * 21 + infinite.Count * 10;
            var rows = new int[size];
            var cols = new int[size];
            var values = new double[size];
            int count = 0;
            Span<int> dofs = stackalloc int[6];
            Span<double> ke = stackalloc double[36];
            for (int i = 0; i < ElementsNo; i++)
            {
                triangles[i].Stiffness(elasticity[i], ke);
                GetElementDofs(i, dofs);
                Add(dofs, ke);
            }
            foreach (var (a, b, stiffness) in infinite)
            {
                dofs[0] = a * 2; dofs[1] = a * 2 + 1;
                dofs[2] = b * 2; dofs[3] = b * 2 + 1;
                Add(dofs.Slice(0, 4), stiffness);
            }

            void Add(ReadOnlySpan<int> of, ReadOnlySpan<double> matrix)
            {
                for (int a = 0; a < of.Length; a++)
                {
                    int row = map[of[a]];
                    if (row < 0) continue;
                    for (int b = 0; b < of.Length; b++)
                    {
                        int col = map[of[b]];
                        if (col < row) continue;
                        rows[count] = row;
                        cols[count] = col;
                        values[count++] = matrix[a * of.Length + b];
                    }
                }
            }

            var f = new double[nFree];
            for (int i = 0; i < map.Length; i++)
                if (map[i] >= 0) f[map[i]] = loads[i];

            double[] solution = SparseCholesky.Solve(nFree, rows, cols, values, count, f)
                ?? throw new InvalidOperationException(
                    "The structure can move freely: add supports, or connect the loose parts of the mesh.");

            var u = new double[map.Length];
            for (int i = 0; i < map.Length; i++)
                if (map[i] >= 0) u[i] = solution[map[i]];
            return u;
        }

        private void GetElementDofs(int element, Span<int> dofs)
        {
            var e = Elements[element];
            dofs[0] = e.Node1 * 2 - 2; dofs[1] = e.Node1 * 2 - 1;
            dofs[2] = e.Node2 * 2 - 2; dofs[3] = e.Node2 * 2 - 1;
            dofs[4] = e.Node3 * 2 - 2; dofs[5] = e.Node3 * 2 - 1;
        }

        #endregion

        #region Model Report

        public string Report()
        {
            string s;
            StringBuilder sb = new StringBuilder();

            sb.AppendLine("Model Statistics:");
            sb.AppendLine("Problem type: " + ProblemType + (ProblemType == ProblemTypes.Axisymmetric ? " (x = r, y = z, z = hoop; forces for the full ring)" : ""));
            sb.AppendLine($"Material: E = {YoungModulus}, nu = {PoissonRatio}");
            foreach (var l in Layers) sb.AppendLine($"Material below y = {l.Top}: E = {l.YoungModulus}, nu = {l.PoissonRatio}");
            sb.AppendLine("Number of Nodes: " + NodesNo);
            sb.AppendLine("Number of Elements: " + ElementsNo);
            sb.AppendLine("Number of Variables: " + NodesNo * 2);
            sb.AppendLine("");

            // Deformations

            sb.AppendLine("Deformations:");
            sb.AppendLine("Node" + "\t" + "\t" + "Ux" + "\t" + "\t" + "Uy");

            for (var i = 0; i < NodesNo; i++)
            {
                s = i + 1 + "\t" + "\t";
                var dof = i * 2;
                s = s + Deformations[dof] + "\t" + "\t";
                s = s + Deformations[dof + 1];

                sb.AppendLine(s);
            }

            sb.AppendLine("");
            sb.AppendLine("Reactions:");
            sb.AppendLine("Node" + "\t" + "\t" + "Rx" + "\t" + "\t" + "Ry");
            foreach (int i in Enumerable.Range(0, NodesNo).Where(n => Reactions[n * 2] != 0 || Reactions[n * 2 + 1] != 0))
                sb.AppendLine(i + 1 + "\t" + "\t" + Reactions[i * 2] + "\t" + "\t" + Reactions[i * 2 + 1]);
            sb.AppendLine("");

            // Element stresses and strains

            sb.AppendLine("Stresses and Strains:");
            sb.AppendLine(string.Join("\t\t", "Element", "sx", "sy", "txy", "sz", "ex", "ey", "gamma_xy", "ez"));

            for (var i = 0; i < ElementsNo; i++)
            {
                s = i + 1 + "\t" + "\t" + string.Join("\t\t",
                    Stresses.Skip(i * 4).Take(4).Concat(Strains.Skip(i * 4).Take(4)));

                sb.AppendLine(s);
            }

            // Write maximum displacements

            var uxMax = double.MinValue;
            var uyMax = double.MinValue;
            var uxMin = double.MaxValue;
            var uyMin = double.MaxValue;

            for (var i = 0; i < Deformations.Length; i += 2)
            {
                if (uxMax < Deformations[i])
                    uxMax = Deformations[i];

                if (uxMin > Deformations[i])
                    uxMin = Deformations[i];

                if (uyMax < Deformations[i + 1])
                    uyMax = Deformations[i + 1];

                if (uyMin > Deformations[i + 1])
                    uyMin = Deformations[i + 1];
            }

            sb.AppendLine("");
            sb.AppendLine("Maximum Displacement in X direction = " + uxMax.ToString(CultureInfo.InvariantCulture));
            sb.AppendLine("Minimum Displacement in X direction = " + uxMin.ToString(CultureInfo.InvariantCulture));
            sb.AppendLine("Maximum Displacement in Y direction = " + uyMax.ToString(CultureInfo.InvariantCulture));
            sb.AppendLine("Minimum Displacement in Y direction = " + uyMin.ToString(CultureInfo.InvariantCulture));

            sb.AppendLine("");
            sb.AppendLine("Output generated by FEMaster 2D at " + DateTime.Now.ToLongDateString());

            return sb.ToString();
        }

        #endregion

        #region File Format

        // Outline data lives in comment lines with this prefix, so older readers skip it.
        private const string Directive = "%!";

        /// <summary>Reads a model; on failure reports one error and returns null.</summary>
        public static Model Load(Stream stream, Action<Exception> error = null)
        {
            try
            {
                using (var reader = new StreamReader(stream))
                    return Read(reader);
            }
            catch (Exception exception)
            {
                error?.Invoke(exception);
                return null;
            }
        }

        private static Model Read(TextReader reader)
        {
            var model = new Model();
            var contours = new List<(double, double)[]>();
            var conditions = new List<string[]>();
            var layers = new List<Layer>();
            var lines = new Queue<(int No, string Text)>();
            int lineNo = 0;

            for (string line; (line = reader.ReadLine()) != null;)
            {
                lineNo++;
                line = line.Trim();
                if (line.StartsWith(Directive, StringComparison.Ordinal))
                    ReadDirective(line.Substring(Directive.Length));
                else if (line.Length > 0 && line[0] != '%')
                    lines.Enqueue((lineNo, line));
            }
            model.Contours = contours.ToArray();
            model.Layers = layers.ToArray();
            model.Conditions = conditions.Select(c => ReadCondition(c, contours)).ToArray();

            var header = Next(7);
            int nodes = Count(header[0]), elements = Count(header[1]), loads = Count(header[2]), supports = Count(header[3]);
            model.YoungModulus = Number(header[4]);
            model.PoissonRatio = Number(header[5]);
            model.Thickness = Number(header[6]);
            if (header.Length > 7) model.ProblemType = (ProblemTypes)Integer(header[7]);
            if (!Enum.IsDefined(model.ProblemType)) throw new InvalidDataException("Unknown problem type.");

            if (contours.Count == 0 && (nodes == 0 || elements == 0))
                throw new InvalidDataException("The model file has no nodes or no elements.");

            // Files refer to nodes by number; inside the program number = index + 1.
            var index = new Dictionary<int, int>();
            model.Nodes = ReadItems(nodes, 3, (f, i) =>
            {
                index.Add(Integer(f[0]), i + 1);
                return new Node(i + 1, Number(f[1]), Number(f[2]));
            });
            int NodeNo(string text) => index.TryGetValue(Integer(text), out int no)
                ? no : throw new InvalidDataException($"node {text.Trim()} does not exist");

            model.Elements = ReadItems(elements, 4, (f, i) =>
                new TriangleElement(Integer(f[0]), NodeNo(f[1]), NodeNo(f[2]), NodeNo(f[3])));
            model.PointLoads = ReadItems(loads, 4, (f, i) =>
                new PointLoad(Integer(f[0]), NodeNo(f[1]), Number(f[2]), Number(f[3])));
            model.Supports = ReadItems(supports, 4, (f, i) =>
                new Support(Integer(f[0]), NodeNo(f[1]), Integer(f[2]), Integer(f[3])));
            return model;

            T[] ReadItems<T>(int count, int fields, Func<string[], int, T> create)
            {
                if (count > lines.Count) throw new InvalidDataException("The model file is incomplete.");
                var items = new T[count];
                for (int i = 0; i < count; i++)
                {
                    int no = lines.Peek().No;
                    try
                    {
                        items[i] = create(Next(fields), i);
                    }
                    catch (Exception exception)
                    {
                        throw new InvalidDataException($"Line {no}: {exception.Message}", exception);
                    }
                }
                return items;
            }

            string[] Next(int fields)
            {
                if (lines.Count == 0) throw new InvalidDataException("The model file is incomplete.");
                var parts = lines.Dequeue().Text.Split(',');
                return parts.Length >= fields ? parts : throw new InvalidDataException($"{fields} values expected.");
            }

            void ReadDirective(string text)
            {
                var parts = text.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length == 3 && parts[0] == "mesh")
                {
                    model.MeshSize = Number(parts[1]);
                    model.IsMeshGenerated = parts[2] == "1";
                }
                else if (parts.Length == 7 && parts[0] == "condition") conditions.Add(parts);
                else if (parts.Length == 5 && parts[0] == "layer")
                    layers.Add(new Layer(Number(parts[1]), Number(parts[2]), Number(parts[3]), Number(parts[4])));
                else if (parts.Length >= 7 && parts.Length % 2 == 1 && parts[0] == "contour")
                {
                    contours.Add(Enumerable.Range(0, parts.Length / 2)
                        .Select(i => (Number(parts[2 * i + 1]), Number(parts[2 * i + 2]))).ToArray());
                }
            }
        }

        private static int Integer(string text) => int.Parse(text, NumberStyles.Integer, CultureInfo.InvariantCulture);

        private static int Count(string text)
        {
            int count = Integer(text);
            return count >= 0 ? count : throw new InvalidDataException("Negative item count.");
        }

        private static double Number(string text)
        {
            double value = double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);
            return double.IsFinite(value) ? value : throw new InvalidDataException($"'{text}' is not a finite number.");
        }

        public void Save(string path)
        {
            // Write aside first, so a failed save cannot destroy the existing file.
            string temporary = path + ".tmp";
            using (var writer = new StreamWriter(temporary))
                Write(writer);
            File.Move(temporary, path, true);
        }

        public void Write(TextWriter writer)
        {
            void Line(FormattableString text) => writer.WriteLine(FormattableString.Invariant(text));

            writer.WriteLine("%nodes, elements, point loads, supports, E, Nu, Thk, problem type (0 plane stress, 1 plane strain, 2 axisymmetric)");
            Line($"{NodesNo}, {ElementsNo}, {LoadsNo}, {SupportsNo}, {YoungModulus:R}, {PoissonRatio:R}, {Thickness:R}, {(int)ProblemType}");
            Line($"{Directive}mesh {MeshSize:R} {(IsMeshGenerated ? 1 : 0)}");
            foreach (var l in Layers)
                Line($"{Directive}layer {l.Top:R} {l.YoungModulus:R} {l.PoissonRatio:R} {l.MeshSize:R}");
            foreach (var contour in Contours)
                writer.WriteLine(Directive + "contour " + string.Join(" ", contour.Select(p => FormattableString.Invariant($"{p.X:R} {p.Y:R}"))));

            foreach (var c in Conditions)
                Line($"{Directive}condition {c.Kind} {c.Contour} {c.First} {c.Count} {c.X:R} {c.Y:R}");

            writer.WriteLine("\n%node number, x, y");
            foreach (var n in Nodes) Line($"{n.NodeNo}, {n.X:R}, {n.Y:R}");
            writer.WriteLine("\n%element number, n1, n2, n3");
            foreach (var e in Elements) Line($"{e.ElementNo}, {e.Node1}, {e.Node2}, {e.Node3}");
            writer.WriteLine("\n%load number, node, fx, fy");
            foreach (var l in PointLoads) Line($"{l.LoadNo}, {l.NodeNo}, {l.Fx:R}, {l.Fy:R}");
            writer.WriteLine("\n%support number, node, restraint x, restraint y");
            foreach (var s in Supports) Line($"{s.SupportNo}, {s.NodeNo}, {s.RestraintX}, {s.RestraintY}");
        }

        #endregion
    }
}
