using System;
using System.Collections.Generic;
using System.Linq;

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

        /// <summary>When the project material yields.</summary>
        public Plasticity Plasticity { get; set; }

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

        /// <summary>The material above the layers. Setting it leaves the element size of the project as it is.</summary>
        public Material ProjectMaterial
        {
            get => new Material(YoungModulus, PoissonRatio, MeshSize) { Relaxation = Relaxation, Thermal = Thermal, Density = Density, Plasticity = Plasticity };
            set => (YoungModulus, PoissonRatio, Relaxation, Thermal, Density, Plasticity) = (value.YoungModulus, value.PoissonRatio, value.Relaxation, value.Thermal, value.Density, value.Plasticity);
        }

        /// <summary>The material of the project, then those of the layers and of the regions.</summary>
        public Material[] Materials => Layers.Concat<Material>(Regions).Prepend(ProjectMaterial).ToArray();

        /// <summary>Changes stiffness, relaxation, heat values and strength of one of the <see cref="Materials"/>; its place, border and mesh stay.</summary>
        public void SetMaterial(int index, Material material)
        {
            T With<T>(T old) where T : Material
                => old with { YoungModulus = material.YoungModulus, PoissonRatio = material.PoissonRatio, Relaxation = material.Relaxation, Thermal = material.Thermal, Plasticity = material.Plasticity, Density = material.Density };
            if (index == 0) ProjectMaterial = material;
            else if (index <= layers.Length) layers = layers.Select((l, i) => i == index - 1 ? With(l) : l).ToArray(); // the undo steps share the old array
            else regions = regions.Select((r, i) => i == index - layers.Length - 1 ? With(r) : r).ToArray();
        }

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

        /// <summary>Accumulated plastic strain at the three corners of every element; null if nothing can yield.</summary>
        public double[] CornerPlastic { get; private set; }

        public bool HasResults => Deformations != null;

        public double GetDeformationX(int nodeIndex) => HasResults ? Deformations[nodeIndex * 2] : 0;
        public double GetDeformationY(int nodeIndex) => HasResults ? Deformations[nodeIndex * 2 + 1] : 0;

        /// <summary>A stress or strain in the middle of an element.</summary>
        public double GetElementValue(ResultType type, int element)
        {
            if (type == ResultType.PlasticStrain) return CornerPlastic == null ? 0 : (CornerPlastic[element * 3] + CornerPlastic[element * 3 + 1] + CornerPlastic[element * 3 + 2]) / 3;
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
            => type == ResultType.PlasticStrain ? CornerPlastic?[corner] ?? 0 : Pick(type, CornerStresses.AsSpan(corner * 4, 4), CornerStrains.AsSpan(corner * 4, 4));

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

        /// <summary>Node index of an element corner; corners are numbered three for each element.</summary>
        public int CornerNode(int corner)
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

        #region Body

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

        #endregion

        #region Validation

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
            if (l.Friction is { } friction && !(friction >= 0 && double.IsFinite(friction)))
                throw new InvalidOperationException("A friction coefficient cannot be negative; leave it empty if the materials cannot open or slide.");
            if (l.Bond != null && l.Friction != null)
                throw new InvalidOperationException("A border has either a bond or friction, not both: leave one of them empty.");
            if (!double.IsFinite(l.Gap)) throw new InvalidOperationException("A gap must be a finite number.");
            if (l.Gap != 0 && l.Friction == null)
                throw new InvalidOperationException("A gap or overlap needs a border that can open: give the friction coefficient first, 0 = smooth.");
            l.Plasticity.Validate(l, ProblemType);
            var t = l.Thermal;
            if (!(t.Conductivity >= 0 && t.Capacity >= 0 && t.C1 >= 0 && t.C2 >= 0) || !double.IsFinite(t.Conductivity + t.Capacity + t.Expansion + t.C1 + t.C2 + t.Reference))
                throw new InvalidOperationException("Heat conductivity, heat capacity and the WLF constants cannot be negative.");
            if (!l.Relaxation.All(p => p.Share > 0 && p.Time > 0 && double.IsFinite(p.Time)) || !(l.Relaxation.Sum(p => p.Share) < 1))
                throw new InvalidOperationException("Relaxation terms need a positive share and time, and the shares must add up to less than 1.");
        }

        #endregion
    }
}
