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

        /// <summary>How the stiffness of the project material falls with time; empty = elastic.</summary>
        public PronyTerm[] Relaxation { get; set; } = Array.Empty<PronyTerm>();

        /// <summary>How long changes with time are followed; 0 = only the first instant.</summary>
        public double AnalysisTime { get; set; }

        /// <summary>Loads without a time curve act from time 0 for this long; 0 = they stay on.</summary>
        public double LoadDuration { get; set; }

        private Layer[] layers = Array.Empty<Layer>();

        /// <summary>Layers below the project material, kept in order from the top down.</summary>
        public Layer[] Layers
        {
            get => layers;
            set => layers = value.OrderByDescending(l => l.Top).ToArray();
        }

        private Region[] regions = Array.Empty<Region>();

        /// <summary>Outlines with their own material, in the order of the outlines.</summary>
        public Region[] Regions
        {
            get => regions;
            set => regions = value.OrderBy(r => r.Contour).ToArray();
        }

        /// <summary>The material of the project, then those of the layers and of the regions.</summary>
        public Material[] Materials => Layers.Concat<Material>(Regions)
            .Prepend(new Material(YoungModulus, PoissonRatio, MeshSize) { Relaxation = Relaxation, Thermal = Thermal, Density = Density }).ToArray();

        /// <summary>
        /// Solves with six-node triangles, whose stress varies linearly, instead of three-node ones with constant stress.
        /// The extra nodes in the middle of the sides exist in the solver only.
        /// </summary>
        public bool QuadraticElements { get; set; }

        public Node[] Nodes { get; set; } = Array.Empty<Node>();

        public TriangleElement[] Elements { get; set; } = Array.Empty<TriangleElement>();

        public PointLoad[] PointLoads { get; set; } = Array.Empty<PointLoad>();

        public Support[] Supports { get; set; } = Array.Empty<Support>();

        /// <summary>Closed outlines; an outline inside another one is a hole, unless it is one of the <see cref="Regions"/>.</summary>
        public (double X, double Y)[][] Contours { get; set; } = Array.Empty<(double, double)[]>();

        /// <summary>Largest element size for mesh generation, 0 = automatic.</summary>
        public double MeshSize { get; set; }

        /// <summary>
        /// How much larger the elements may be for each unit of distance from the loads on the outlines, 0 = the same size everywhere.
        /// The element sizes are then those at the load.
        /// </summary>
        public double MeshGrowth { get; set; }

        /// <summary>True if the mesh was generated from <see cref="Contours"/>, so it may be regenerated.</summary>
        public bool IsMeshGenerated { get; set; }

        #endregion

        #region Results

        /// <summary>Ux, Uy per node, then those of the copies in <see cref="Split"/>.</summary>
        public double[] Deformations { get; private set; }

        /// <summary>Support forces Rx, Ry per node.</summary>
        public double[] Reactions { get; private set; }

        /// <summary>Epsilon x, epsilon y, gamma xy, epsilon z (hoop) at the three corners of every element.</summary>
        public double[] CornerStrains { get; private set; }

        /// <summary>Sigma x, sigma y, tau xy, sigma z (hoop) at the three corners of every element.</summary>
        public double[] CornerStresses { get; private set; }

        public bool HasResults => Deformations != null;

        public double GetDeformationX(int nodeIndex) => HasResults ? Deformations[nodeIndex * 2] : 0;
        public double GetDeformationY(int nodeIndex) => HasResults ? Deformations[nodeIndex * 2 + 1] : 0;

        /// <summary>A stress or strain in the middle of an element.</summary>
        public double GetElementValue(ResultType type, int element)
        {
            Span<double> stress = stackalloc double[4], strain = stackalloc double[4];
            for (int i = 0; i < 4; i++)
            {
                int k = element * 12 + i;
                stress[i] = (CornerStresses[k] + CornerStresses[k + 4] + CornerStresses[k + 8]) / 3;
                strain[i] = (CornerStrains[k] + CornerStrains[k + 4] + CornerStrains[k + 8]) / 3;
            }
            return Pick(type, stress, strain);
        }

        private double CornerValue(ResultType type, int corner)
            => Pick(type, CornerStresses.AsSpan(corner * 4, 4), CornerStrains.AsSpan(corner * 4, 4));

        private static double Pick(ResultType type, ReadOnlySpan<double> stress, ReadOnlySpan<double> strain)
        {
            switch (type)
            {
                case ResultType.SigmaX: return stress[0];
                case ResultType.SigmaY: return stress[1];
                case ResultType.TauXY: return stress[2];
                case ResultType.EpsilonX: return strain[0];
                case ResultType.EpsilonY: return strain[1];
                case ResultType.GammaXY: return strain[2];
                case ResultType.SigmaZ: return stress[3];
                case ResultType.EpsilonZ: return strain[3];
                case ResultType.VonMises:
                    double sx = stress[0], sy = stress[1], t = stress[2], sz = stress[3];
                    return Math.Sqrt(0.5 * ((sx - sy) * (sx - sy) + (sy - sz) * (sy - sz) + (sz - sx) * (sz - sx)) + 3 * t * t);
                default: throw new ArgumentOutOfRangeException(nameof(type));
            }
        }

        /// <summary>
        /// Values of a result at the three corners of every element, with the limits for its color scale.
        /// Element results are averaged at the nodes, but only within a material, because stresses jump between
        /// materials. The limits are those of the elements, so peaks are not hidden.
        /// </summary>
        public double[] GetCornerValues(ResultType type, out double min, out double max)
        {
            double low = double.MaxValue, high = double.MinValue;
            double[] corners;
            if (type >= ResultType.Ux)
            {
                corners = new double[ElementsNo * 3];
                for (int i = 0; i < corners.Length; i++)
                {
                    if (type == ResultType.Temperature)
                    {
                        corners[i] = Limit(Temperatures[CornerNode(i)]);
                        continue;
                    }
                    int n = EntryOf(i);
                    double x = Deformations[n * 2], y = Deformations[n * 2 + 1];
                    corners[i] = Limit(type == ResultType.Ux ? x : type == ResultType.Uy ? y : Math.Sqrt(x * x + y * y));
                }
            }
            else corners = AverageAtNodes(i => Limit(CornerValue(type, i)));
            min = low;
            max = high;
            return corners;

            double Limit(double value)
            {
                low = Math.Min(low, value);
                high = Math.Max(high, value);
                return value;
            }
        }

        private int CornerNode(int corner)
        {
            var e = Elements[corner / 3];
            return (corner % 3 == 0 ? e.Node1 : corner % 3 == 1 ? e.Node2 : e.Node3) - 1;
        }

        // Averages values of the element corners at the nodes, separately for each material.
        private double[] AverageAtNodes(Func<int, double> valueAt)
        {
            int perNode = Layers.Length + Regions.Length + 1; // one average per node and material
            var sums = new double[NodesNo * perNode];
            var counts = new int[NodesNo * perNode];
            var slots = new int[ElementsNo * 3];
            for (int i = 0; i < slots.Length; i++)
            {
                int slot = slots[i] = CornerNode(i) * perNode + MaterialOf(i / 3);
                sums[slot] += valueAt(i);
                counts[slot]++;
            }
            var corners = new double[slots.Length];
            for (int i = 0; i < corners.Length; i++) corners[i] = sums[slots[i]] / counts[slots[i]];
            return corners;
        }

        #endregion

        #region Editing

        /// <summary>Cheap copy for undo and editing; the arrays are shared.</summary>
        public Model Snapshot() => (Model)MemberwiseClone();

        public void ClearResults()
        {
            Deformations = Reactions = CornerStrains = CornerStresses = Temperatures = null;
            Split = null;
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
        public int LayerAt(double y) => LayerAt(layers, y);

        internal static int LayerAt(Layer[] layers, double y)
        {
            int i = 0;
            while (i < layers.Length && layers[i].Top >= y) i++;
            return i;
        }

        // Derived from arrays that are only ever replaced, so they are valid as long as these are the same.
        private (Shape Shape, object, object, object) shape;
        private (int[] Of, object, object, object) materials;

        internal Shape Shape
        {
            get
            {
                if (shape != (shape.Shape, Contours, layers, regions) || shape.Shape == null) shape = (new Shape(Contours, layers, regions), Contours, layers, regions);
                return shape.Shape;
            }
        }

        /// <summary>The material at a point as in <see cref="Materials"/>, -1 outside the body.</summary>
        public int MaterialAt(double x, double y) => Shape.At((x, y));

        /// <summary>The lines inside the body where a layer begins.</summary>
        public List<((double X, double Y) A, (double X, double Y) B)> LayerLines(double top) => Shape.LayerLines(top);

        /// <summary>The smallest outline around a point, -1 if there is none.</summary>
        public int OutlineAt(double x, double y) => Shape.OutlineAt((x, y));

        /// <summary>The parts of an outline edge with the body on one side only, where supports and loads can act.</summary>
        public IEnumerable<((double X, double Y) A, (double X, double Y) B)> FreeParts((double X, double Y) a, (double X, double Y) b) => Shape.FreeParts(a, b);

        // The layer decides where a node was dragged across an outline.
        private int MaterialIn(Node a, Node b, Node c)
        {
            double y = (a.Y + b.Y + c.Y) / 3;
            int found = regions.Length == 0 ? -1 : MaterialAt((a.X + b.X + c.X) / 3, y);
            return found >= 0 ? found : LayerAt(y);
        }

        /// <summary>The material of an element as in <see cref="Materials"/>.</summary>
        public int MaterialOf(int element)
        {
            if (materials.Of == null || materials != (materials.Of, Nodes, Elements, Shape))
            {
                materials = (Elements.Select(e => MaterialIn(Nodes[e.Node1 - 1], Nodes[e.Node2 - 1], Nodes[e.Node3 - 1])).ToArray(), Nodes, Elements, Shape);
            }
            return materials.Of[element];
        }

        /// <summary>Throws if the material data has no physical meaning.</summary>
        public void ValidateMaterial()
        {
            foreach (var material in Materials) Validate(material);
            if (!double.IsFinite(InitialTemperature)) throw new InvalidOperationException("A temperature must be a finite number.");
            if (!(AnalysisTime >= 0 && LoadDuration >= 0) || double.IsInfinity(AnalysisTime + LoadDuration))
                throw new InvalidOperationException("A time cannot be negative.");
            foreach (var curve in Curves) curve.Validate();
            if (!double.IsFinite(Gravity) || !double.IsFinite(Rotation)) throw new InvalidOperationException("Gravity and rotation must be finite numbers.");
            if (!Layers.All(l => double.IsFinite(l.Top))) throw new InvalidOperationException("The top of a layer must be a finite number.");
            if (Layers.Select(l => l.Top).Distinct().Count() < Layers.Length)
                throw new InvalidOperationException("Two layers have the same top.");
            if (!(MeshGrowth >= 0) || double.IsInfinity(MeshGrowth)) throw new InvalidOperationException("The growth of the elements cannot be negative.");
            if (AsphaltLayers < 1) throw new InvalidOperationException("At least one layer is asphalt.");
            if (!(Thickness > 0) || double.IsInfinity(Thickness))
                throw new InvalidOperationException("The thickness must be positive.");
            if (!(WheelSpacing >= 0) || double.IsInfinity(WheelSpacing))
                throw new InvalidOperationException("The distance of the wheels cannot be negative.");
            foreach (double k in new[] { AsphaltFatigue.K1, AsphaltFatigue.K2, SubgradeFatigue.K1, SubgradeFatigue.K2 })
                if (!(k >= 0) || double.IsInfinity(k)) throw new InvalidOperationException("A fatigue constant cannot be negative.");
        }

        private void Validate(Material l)
        {
            if (!(l.YoungModulus > 0) || double.IsInfinity(l.YoungModulus))
                throw new InvalidOperationException("Young's modulus must be positive.");
            if (!(l.PoissonRatio > -1 && l.PoissonRatio <= 0.5) || (ProblemType != ProblemTypes.PlaneStress && l.PoissonRatio == 0.5))
                throw new InvalidOperationException("Poisson's ratio must be between -1 and 0.5 (below 0.5 unless plane stress).");
            if (!(l.MeshSize >= 0) || double.IsInfinity(l.MeshSize))
                throw new InvalidOperationException("The element size cannot be negative.");
            if (!(l.Density >= 0) || double.IsInfinity(l.Density))
                throw new InvalidOperationException("The density cannot be negative.");
            if (l.Bond is { } bond && !(bond >= 0 && double.IsFinite(bond)))
                throw new InvalidOperationException("A bond cannot be negative; leave it empty for a full bond.");
            var t = l.Thermal;
            if (!(t.Conductivity >= 0 && t.Capacity >= 0 && t.C1 >= 0 && t.C2 >= 0) || !double.IsFinite(t.Conductivity + t.Capacity + t.Expansion + t.C1 + t.C2 + t.Reference))
                throw new InvalidOperationException("Heat conductivity, heat capacity and the WLF constants cannot be negative.");
            if (!l.Relaxation.All(p => p.Share > 0 && p.Time > 0 && double.IsFinite(p.Time)) || !(l.Relaxation.Sum(p => p.Share) < 1))
                throw new InvalidOperationException("Relaxation terms need a positive share and time, and the shares must add up to less than 1.");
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
            foreach (var r in Regions) sb.AppendLine($"Material in outline {r.Contour + 1}: E = {r.YoungModulus}, nu = {r.PoissonRatio}");
            foreach (var l in Layers.Where(l => l.Bond != null)) sb.AppendLine($"Bond at y = {l.Top}: {l.Bond}");
            foreach (var r in Regions.Where(r => r.Bond != null)) sb.AppendLine($"Bond around outline {r.Contour + 1}: {r.Bond}");
            if (Materials.Any(HasBodyForce)) sb.AppendLine($"Gravity: {Gravity} downwards; rotation: {Rotation}; densities: {string.Join(", ", Materials.Select(m => m.Density))}");
            if (Split != null) sb.AppendLine($"Largest slip: {Split.Origins.Distinct().Max(SlipAt)}");
            if (QuadraticElements) sb.AppendLine("Six-node elements; stresses and strains are those in the middle of the element");
            if (HasTwoWheels) sb.AppendLine($"Two wheels, {WheelSpacing} apart; x = distance from the first, towards the second; z = across");
            sb.AppendLine("Number of Nodes: " + NodesNo);
            sb.AppendLine("Number of Elements: " + ElementsNo);
            sb.AppendLine("Number of Variables: " + NodesNo * 2);
            sb.AppendLine("");

            if (TimeSteps.Length > 1)
            {
                sb.AppendLine("Time" + "\t\t" + "Loaded" + "\t\t" + "Largest displacement");
                foreach (var step in TimeSteps)
                    sb.AppendLine($"{step.Time}\t\t{(step.IsLoaded ? "yes" : "no")}\t\t{step.LargestDisplacement}");
                sb.AppendLine($"All results below are those at time {TimeSteps[CurrentStep].Time}");
                sb.AppendLine("");
            }

            if (Temperatures.Any(t => t != Temperatures[0]))
            {
                sb.AppendLine("Temperatures:");
                for (int i = 0; i < NodesNo; i++) sb.AppendLine($"{i + 1}\t\t{Temperatures[i]}");
                sb.AppendLine("");
            }

            if (AsphaltStrain is { } asphalt)
                sb.AppendLine($"Largest horizontal tension at the bottom of the asphalt: {asphalt.Strain} at x = {asphalt.X}" + Life(AsphaltFatigue, asphalt.Strain));
            if (SubgradeStrain is { } subgrade)
                sb.AppendLine($"Largest vertical compression at the top of the subgrade: {subgrade.Strain} at x = {subgrade.X}" + Life(SubgradeFatigue, subgrade.Strain));
            if (AllowedRepetitions is { } allowed) sb.AppendLine($"Allowed load repetitions: {allowed:G4}");
            if (AsphaltStrain != null) sb.AppendLine("");

            static string Life(FatigueLaw law, double strain)
                => law.IsSet ? $"; N = {law.K1} * strain^-{law.K2} = {law.Repetitions(strain):G4}" : "";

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

            ResultType[] columns =
            {
                ResultType.SigmaX, ResultType.SigmaY, ResultType.TauXY, ResultType.SigmaZ,
                ResultType.EpsilonX, ResultType.EpsilonY, ResultType.GammaXY, ResultType.EpsilonZ
            };
            for (var i = 0; i < ElementsNo; i++)
            {
                s = i + 1 + "\t" + "\t" + string.Join("\t\t",
                    columns.Select(type => GetElementValue(type, i)));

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
            var regions = new List<Region>();
            var curves = new List<TimeCurve>();
            var details = new List<(int Material, Func<Material, Material> Edit)>();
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
            var project = new Material(0, 0);
            foreach (var (material, edit) in details)
            {
                int region = material - layers.Count - 1;
                if (material == 0) project = edit(project);
                else if (region < 0) layers[material - 1] = (Layer)edit(layers[material - 1]);
                else if (region < regions.Count) regions[region] = (Region)edit(regions[region]);
                else throw new InvalidDataException("Material data refers to a material that does not exist.");
            }
            if (project.Bond != null) throw new InvalidDataException("The project material has nothing above it to be bonded to.");
            (model.Relaxation, model.Thermal, model.Density) = (project.Relaxation, project.Thermal, project.Density);
            model.Layers = layers.ToArray();
            if (regions.Any(r => r.Contour >= contours.Count) || regions.Select(r => r.Contour).Distinct().Count() < regions.Count)
                throw new InvalidDataException("A material refers to an outline that does not exist or has one already.");
            model.Regions = regions.ToArray();
            model.Curves = curves.ToArray();
            foreach (var curve in curves) curve.Validate();
            model.Conditions = conditions.Select(c => ReadCondition(c, contours, curves.Count)).ToArray();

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
                else if (parts.Length == 2 && parts[0] == "growth") model.MeshGrowth = Number(parts[1]);
                else if (parts.Length == 2 && parts[0] == "asphalt") model.AsphaltLayers = Count(parts[1]);
                else if (parts.Length == 2 && parts[0] == "wheels") model.WheelSpacing = Number(parts[1]);
                else if (parts.Length == 2 && parts[0] == "temperature") model.InitialTemperature = Number(parts[1]);
                else if (parts.Length == 8 && parts[0] == "thermal")
                {
                    var values = new Thermal(Number(parts[2]), Number(parts[3]), Number(parts[4]), Number(parts[5]), Number(parts[6]), Number(parts[7]));
                    details.Add((Count(parts[1]), m => m with { Thermal = values }));
                }
                else if (parts.Length == 3 && parts[0] == "time")
                {
                    model.AnalysisTime = Number(parts[1]);
                    model.LoadDuration = Number(parts[2]);
                }
                else if (parts.Length >= 4 && parts.Length % 2 == 0 && parts[0] == "relaxation")
                {
                    var terms = Enumerable.Range(1, parts.Length / 2 - 1).Select(i => new PronyTerm(Number(parts[2 * i]), Number(parts[2 * i + 1]))).ToArray();
                    details.Add((Count(parts[1]), m => m with { Relaxation = terms }));
                }
                else if (parts.Length == 5 && parts[0] == "fatigue")
                {
                    model.AsphaltFatigue = new FatigueLaw(Number(parts[1]), Number(parts[2]));
                    model.SubgradeFatigue = new FatigueLaw(Number(parts[3]), Number(parts[4]));
                }
                else if (parts[0] == "curve" && Array.IndexOf(parts, "name") is >= 4 and var name && name % 2 == 0)
                {
                    curves.Add(new TimeCurve(string.Join(" ", parts.Skip(name + 1)), Number(parts[1]), Enumerable.Range(1, name / 2 - 1)
                        .Select(i => (Number(parts[2 * i]), Number(parts[2 * i + 1]))).ToArray()));
                }
                else if (parts.Length == 1 && parts[0] == "quadratic") model.QuadraticElements = true;
                else if (parts.Length is 7 or 8 or 10 && parts[0] == "condition") conditions.Add(parts);
                else if (parts.Length == 5 && parts[0] == "layer")
                    layers.Add(new Layer(Number(parts[1]), Number(parts[2]), Number(parts[3]), Number(parts[4])));
                else if (parts.Length == 3 && parts[0] is "bond" or "density")
                {
                    double value = Number(parts[2]);
                    details.Add((Count(parts[1]), m => parts[0] == "bond" ? m with { Bond = value } : m with { Density = value }));
                }
                else if (parts.Length == 3 && parts[0] == "body") (model.Gravity, model.Rotation) = (Number(parts[1]), Number(parts[2]));
                else if (parts.Length == 5 && parts[0] == "region")
                    regions.Add(new Region(Count(parts[1]), Number(parts[2]), Number(parts[3]), Number(parts[4])));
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
            if (MeshGrowth != 0) Line($"{Directive}growth {MeshGrowth:R}");
            if (AsphaltLayers != 1) Line($"{Directive}asphalt {AsphaltLayers}");
            if (QuadraticElements) writer.WriteLine(Directive + "quadratic");
            if (AsphaltFatigue != default || SubgradeFatigue != default)
                Line($"{Directive}fatigue {AsphaltFatigue.K1:R} {AsphaltFatigue.K2:R} {SubgradeFatigue.K1:R} {SubgradeFatigue.K2:R}");
            if (WheelSpacing != 0) Line($"{Directive}wheels {WheelSpacing:R}");
            foreach (var l in Layers)
                Line($"{Directive}layer {l.Top:R} {l.YoungModulus:R} {l.PoissonRatio:R} {l.MeshSize:R}");
            foreach (var r in Regions)
                Line($"{Directive}region {r.Contour} {r.YoungModulus:R} {r.PoissonRatio:R} {r.MeshSize:R}");
            if (AnalysisTime != 0 || LoadDuration != 0) Line($"{Directive}time {AnalysisTime:R} {LoadDuration:R}");
            if (InitialTemperature != 0) Line($"{Directive}temperature {InitialTemperature:R}");
            int material = 0; // 0 = project, then the layers from the top down, then the regions
            foreach (var t in Materials.Select(m => m.Thermal))
            {
                if (t != default) Line($"{Directive}thermal {material} {t.Conductivity:R} {t.Capacity:R} {t.Expansion:R} {t.C1:R} {t.C2:R} {t.Reference:R}");
                material++;
            }
            if (Gravity != 0 || Rotation != 0) Line($"{Directive}body {Gravity:R} {Rotation:R}");
            material = 0;
            foreach (var m in Materials)
            {
                if (m.Bond != null) Line($"{Directive}bond {material} {m.Bond:R}");
                if (m.Density != 0) Line($"{Directive}density {material} {m.Density:R}");
                material++;
            }
            material = 0;
            foreach (var terms in Materials.Select(m => m.Relaxation))
            {
                if (terms.Length > 0)
                    writer.WriteLine($"{Directive}relaxation {material} " + string.Join(" ", terms.Select(t => FormattableString.Invariant($"{t.Share:R} {t.Time:R}"))));
                material++;
            }
            foreach (var contour in Contours)
                writer.WriteLine(Directive + "contour " + string.Join(" ", contour.Select(p => FormattableString.Invariant($"{p.X:R} {p.Y:R}"))));

            foreach (var c in Curves)
                writer.WriteLine($"{Directive}curve {FormattableString.Invariant($"{c.Period:R}")} "
                    + string.Join(" ", c.Points.Select(p => FormattableString.Invariant($"{p.Time:R} {p.Factor:R}"))) + " name " + c.Name.ReplaceLineEndings(" "));
            foreach (var c in Conditions)
                writer.WriteLine(FormattableString.Invariant($"{Directive}condition {c.Kind} {c.Contour} {c.First} {c.Count} {c.X:R} {c.Y:R}")
                    + (c.IsMoved ? FormattableString.Invariant($" {c.Curve} {c.MoveX:R} {c.MoveY:R}") : c.Curve > 0 ? " " + c.Curve : ""));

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
