using System;
using System.ComponentModel;
using System.Linq;
using FEMaster.Core;
using FEMaster.Form.Drawing;

namespace FEMaster.Form
{
    /// <summary>The material in the property panel, of the project or of an outline.</summary>
    [TypeConverter(typeof(ShownProperties))]
    internal abstract class MaterialProperties
    {
        protected abstract Material Material { get; set; }

        [Category(Groups.Material), DisplayName("Young's modulus")]
        public double YoungModulus { get => Material.YoungModulus; set => Material = Material with { YoungModulus = value }; }

        [Category(Groups.Material), DisplayName("Poisson's ratio")]
        public double PoissonRatio { get => Material.PoissonRatio; set => Material = Material with { PoissonRatio = value }; }

        internal const string DensityHelp = "Mass per volume, for weight and rotation. In mm, N and MPa it is in t/mm3: steel 7.85E-9, soil about 2E-9.";

        [Category(Groups.Material), Description(DensityHelp)]
        public double Density { get => Material.Density; set => Material = Material with { Density = value }; }

        private const string RelaxationHelp = "Viscoelastic material: each term is a share of the instantaneous Young's modulus that fades away with time as exp(-t / relaxation time). Empty = elastic.";

        [Category(Groups.Material), Description(RelaxationHelp)]
        [TypeConverter(typeof(RowCount))]
        public RelaxationRow[] Relaxation
        {
            get => RelaxationRow.From(Material.Relaxation);
            set => Material = Material with { Relaxation = RelaxationRow.ToTerms(value) };
        }

        internal const string YieldHelp = "Metals: stress at which a tension test starts to yield (von Mises). 0 = stays elastic. Leave cohesion and friction angle 0 then.";
        internal const string HardeningHelp = "Metals: how much the yield stress grows for each unit of plastic strain; 0 = stays the same.";
        internal const string CohesionHelp = "Soils and concrete: shear strength without pressure (Mohr-Coulomb). Leave the yield stress 0 then.";
        internal const string FrictionHelp = "Soils and concrete: friction angle in degrees; the strength grows with the pressure.";
        internal const string DilationHelp = "Soils and concrete: how much the material swells while it is sheared, in degrees, from 0 to the friction angle.";
        internal const string ViscosityHelp = "How slowly the material yields: the stress above its limit for a plastic strain rate of 1 per unit of time, in MPa s for example (Perzyna). The WLF constants change it with temperature. 0 = yields at once.";

        internal const string SofteningHelp = "How fast heat takes the strength away: yield stress, hardening and cohesion are multiplied by exp(-softening x degrees above the reference temperature), which is under Temperature. Asphalt between 40 and 60 degrees Celsius: about 0.03. 0 = the strength is the same at every temperature.";

        [Category(Groups.Yielding), DisplayName("Yield stress"), Description(YieldHelp)]
        public double YieldStress { get => Material.Plasticity.YieldStress; set => Material = Material with { Plasticity = Material.Plasticity with { YieldStress = value } }; }

        [Category(Groups.Yielding), DisplayName("Hardening"), Description(HardeningHelp)]
        public double Hardening { get => Material.Plasticity.Hardening; set => Material = Material with { Plasticity = Material.Plasticity with { Hardening = value } }; }

        [Category(Groups.Yielding), DisplayName("Cohesion"), Description(CohesionHelp)]
        public double Cohesion { get => Material.Plasticity.Cohesion; set => Material = Material with { Plasticity = Material.Plasticity with { Cohesion = value } }; }

        [Category(Groups.Yielding), DisplayName("Friction angle"), Description(FrictionHelp)]
        public double Friction { get => Material.Plasticity.Friction; set => Material = Material with { Plasticity = Material.Plasticity with { Friction = value } }; }

        [Category(Groups.Yielding), DisplayName("Dilation angle"), Description(DilationHelp)]
        public double Dilation { get => Material.Plasticity.Dilation; set => Material = Material with { Plasticity = Material.Plasticity with { Dilation = value } }; }

        [Category(Groups.Yielding), DisplayName("Viscosity"), Description(ViscosityHelp)]
        public double Viscosity { get => Material.Plasticity.Viscosity; set => Material = Material with { Plasticity = Material.Plasticity with { Viscosity = value } }; }

        [Category(Groups.Yielding), DisplayName("Softening by heat"), Description(SofteningHelp)]
        public double Softening { get => Material.Plasticity.Softening; set => Material = Material with { Plasticity = Material.Plasticity with { Softening = value } }; }

        [Category(Groups.Temperature), DisplayName("Conductivity"), Description("Heat conductivity; needed if an edge has a temperature.")]
        public double Conductivity { get => Material.Thermal.Conductivity; set => Material = Material with { Thermal = Material.Thermal with { Conductivity = value } }; }

        [Category(Groups.Temperature), DisplayName("Heat capacity"), Description("Heat capacity per volume (density times specific heat). 0 = the temperature is steady from the start; otherwise the body warms up during the analysis time.")]
        public double Capacity { get => Material.Thermal.Capacity; set => Material = Material with { Thermal = Material.Thermal with { Capacity = value } }; }

        [Category(Groups.Temperature), DisplayName("Expansion"), Description("Thermal expansion: free strain per degree.")]
        public double Expansion { get => Material.Thermal.Expansion; set => Material = Material with { Thermal = Material.Thermal with { Expansion = value } }; }

        [Category(Groups.Temperature), DisplayName("WLF C1"), Description("Temperature makes a viscoelastic material relax faster: log10 of the time factor = -C1 (T - Tref) / (C2 + T - Tref). 0 = no effect.")]
        public double C1 { get => Material.Thermal.C1; set => Material = Material with { Thermal = Material.Thermal with { C1 = value } }; }

        [Category(Groups.Temperature), DisplayName("WLF C2"), Description("Second constant of the WLF equation, in degrees. 0 = no effect.")]
        public double C2 { get => Material.Thermal.C2; set => Material = Material with { Thermal = Material.Thermal with { C2 = value } }; }

        [Category(Groups.Temperature), DisplayName("WLF Tref"), Description("Temperature at which the relaxation times are given.")]
        public double Reference { get => Material.Thermal.Reference; set => Material = Material with { Thermal = Material.Thermal with { Reference = value } }; }
    }

    /// <summary>What the property panel shows for an outline without its own material.</summary>
    internal sealed class OutlineProperties
    {
        private readonly ModelEditor editor;
        private readonly int contour;

        public OutlineProperties(ModelEditor editor, int contour) { this.editor = editor; this.contour = contour; }

        [Category(Groups.Outline), DisplayName("Own material"), Description(RegionProperties.Help)]
        public bool HasOwnMaterial { get => false; set { if (value) editor.SetRegion(contour, editor.Model.ProjectMaterial with { MeshSize = 0 }); } }
    }

    /// <summary>What the property panel shows for an outline with its own material.</summary>
    internal sealed class RegionProperties : MaterialProperties
    {
        internal const string Help = "True: filled with its own material. False: a hole, or project material if nothing is around it.";

        private readonly ModelEditor editor;
        private readonly int contour;

        public RegionProperties(ModelEditor editor, int contour) { this.editor = editor; this.contour = contour; }

        protected override Material Material
        {
            get => editor.Model.Regions.First(r => r.Contour == contour);
            set => editor.SetRegion(contour, value);
        }

        [Category(Groups.Outline), DisplayName("Own material"), Description(Help)]
        public bool HasOwnMaterial { get => true; set { if (!value) editor.SetRegion(contour, null); } }

        [Category(Groups.Outline), DisplayName("Bond"), Description("Shear stress that makes the shape slip by one unit of length on its neighbours, in MPa/mm for example. 0 = slides freely, empty = fully bonded.")]
        public double? Bond { get => Material.Bond; set => Material = Material with { Bond = value, Friction = value == null ? Material.Friction : null, Gap = value == null ? Material.Gap : 0 }; }

        [Category(Groups.Outline), DisplayName("Friction at the edge"), Description("Friction coefficient instead of a bond: the two sides can open, and hold each other only while they are pressed together. 0 = smooth, empty = the sides never open.")]
        public double? BorderFriction { get => Material.Friction; set => Material = Material with { Friction = value, Bond = value == null ? Material.Bond : null, Gap = value == null ? 0 : Material.Gap }; }

        [Category(Groups.Outline), DisplayName("Gap at the edge"), Description("How much smaller the shape is than drawn, all around: a gap that closes before the sides touch. Below 0 = overlap, for press fits. Of a round part it is counted on the radius, not on the diameter. Needs friction.")]
        public double Gap { get => Material.Gap; set => Material = Material with { Gap = value }; }

        [Category(Groups.Outline), DisplayName("Element size"), Description("Largest element size in the outline; 0 = as in the project.")]
        public double MeshSize { get => Material.MeshSize; set => Material = Material with { MeshSize = value }; }
    }

    /// <summary>What the property panel shows when nothing is selected. Every change is one undoable edit.</summary>
    internal sealed class ModelProperties : MaterialProperties, IHidesProperties
    {
        private readonly ModelEditor editor;

        public ModelProperties(ModelEditor editor) { this.editor = editor; }

        private Model Model => editor.Model;

        public bool IsHidden(PropertyDescriptor property) => property.Name switch
        {
            nameof(Thickness) => Model.ProblemType == ProblemTypes.Axisymmetric,
            nameof(WheelSpacing) => Model.ProblemType != ProblemTypes.Axisymmetric && Model.WheelSpacing == 0,
            nameof(Supports) => Model.SupportsNo == 0,
            nameof(Loads) => Model.LoadsNo == 0,
            _ => property.Category == Groups.Life && Model.Layers.Length == 0
        };

        private void Edit(Action<Model> edit) => editor.Apply(m => { edit(m); m.ValidateMaterial(); });

        private void EditMesh(Action<Model> edit) => editor.Apply(m =>
        {
            edit(m);
            m.ValidateMaterial();
            if (m.IsMeshGenerated) MeshGenerator.Generate(m);
        });

        protected override Material Material
        {
            get => Model.ProjectMaterial;
            set => Edit(m => m.ProjectMaterial = value);
        }

        [Category(Groups.Weight), Description("Acceleration of gravity, downwards; acts on every material with a density. 9810 in mm/s2, 0 = no weight.")]
        public double Gravity { get => Model.Gravity; set => Edit(m => m.Gravity = value); }

        [Category(Groups.Weight), DisplayName("Rotation"), Description("Constant angular velocity in rad/s (= rpm * 0.10472), for centrifugal force on every material with a density. Axisymmetric: around the axis; otherwise around the point (0, 0).")]
        public double Rotation { get => Model.Rotation; set => Edit(m => m.Rotation = value); }

        [Category(Groups.Temperature), DisplayName("At the start"), Description("Temperature of the whole body at the start, when it has no thermal stress. Without a temperature on an edge it stays like this.")]
        public double InitialTemperature { get => Model.InitialTemperature; set => Edit(m => m.InitialTemperature = value); }

        [Category(Groups.Temperature), DisplayName("Warmed up"), Description("Yes: the curves of the temperatures have repeated for a long time before the start, so that a day begins as it ends. No: the body begins with the temperature at the start. That one stays the temperature without thermal stress.")]
        public bool IsWarmedUp { get => Model.IsWarmedUp; set => Edit(m => m.IsWarmedUp = value); }

        [Category(Groups.Time), DisplayName("Analysis time"), Description("How long time curves, relaxation and heat are followed, in the unit of the relaxation times; 0 = only the first instant.")]
        public double AnalysisTime { get => Model.AnalysisTime; set => Edit(m => m.AnalysisTime = value); }

        [Category(Groups.Time), DisplayName("Load duration"), Description("Forces and pressures that follow no time curve act from time 0 for this long and are then taken off; 0 = they stay on. Weight, rotation and moved supports always stay.")]
        public double LoadDuration { get => Model.LoadDuration; set => Edit(m => m.LoadDuration = value); }

        [Category(Groups.Material), Description("Horizontal layers with their own material, each from its top down to the next one. The material above fills the rest.")]
        [TypeConverter(typeof(RowCount))]
        public LayerRow[] Layers
        {
            get => Model.Layers.Select(l => new LayerRow { Top = l.Top, YoungModulus = l.YoungModulus, PoissonRatio = l.PoissonRatio, MeshSize = l.MeshSize, Bond = l.Bond, BorderFriction = l.Friction, Gap = l.Gap, Density = l.Density,
                YieldStress = l.Plasticity.YieldStress, Hardening = l.Plasticity.Hardening, Cohesion = l.Plasticity.Cohesion, Friction = l.Plasticity.Friction, Dilation = l.Plasticity.Dilation, Viscosity = l.Plasticity.Viscosity, Softening = l.Plasticity.Softening, Relaxation = RelaxationRow.From(l.Relaxation),
                Conductivity = l.Thermal.Conductivity, Capacity = l.Thermal.Capacity, Expansion = l.Thermal.Expansion,
                C1 = l.Thermal.C1, C2 = l.Thermal.C2, Reference = l.Thermal.Reference }).ToArray();
            set => EditMesh(m => m.Layers = value.Select(r => new Layer(r.Top, r.YoungModulus, r.PoissonRatio, r.MeshSize)
            {
                Bond = r.Bond,
                Friction = r.BorderFriction,
                Gap = r.Gap,
                Density = r.Density,
                Plasticity = new Plasticity(r.YieldStress, r.Hardening, r.Cohesion, r.Friction, r.Dilation, r.Viscosity, r.Softening),
                Relaxation = RelaxationRow.ToTerms(r.Relaxation),
                Thermal = new Thermal(r.Conductivity, r.Capacity, r.Expansion, r.C1, r.C2, r.Reference)
            }).ToArray());
        }

        [Category(Groups.Problem), DisplayName("Problem type"), TypeConverter(typeof(ProblemTypeNames)), Description("Axisymmetric: X is the radius, Y the axis of revolution; forces are totals for the full ring.")]
        public ProblemTypes ProblemType { get => Model.ProblemType; set => Edit(m => m.ProblemType = value); }

        [Category(Groups.Problem), Description("Of the plate, or of the slice of a long body that the forces act on.")]
        public double Thickness { get => Model.Thickness; set => Edit(m => m.Thickness = value); }

        [Category(Groups.Problem), DisplayName("Second wheel at"), Description("Axisymmetric only: distance to the center of an equal second wheel; 0 = one wheel. The results are then those in the vertical plane through both centers.")]
        public double WheelSpacing { get => Model.WheelSpacing; set => Edit(m => m.WheelSpacing = value); }

        private const string Law = "Allowed load repetitions N = k1 * strain^(-k2), with the strain as a plain number: 200 microstrain = 0.0002. 0 = not used. ";

        private void EditFatigue(Action<Model> edit) => editor.Apply(m => { edit(m); m.ValidateMaterial(); }, keepResults: true);

        [Category(Groups.Life), DisplayName("Asphalt layers"), Description("How many layers from the surface down are asphalt; the largest strain at the bottom of any of them counts.")]
        public int AsphaltLayers { get => Model.AsphaltLayers; set => EditFatigue(m => m.AsphaltLayers = value); }

        [Category(Groups.Life), DisplayName("Asphalt k1"), Description(Law + "The asphalt is the project material and maybe the layers below it.")]
        public double AsphaltK1 { get => Model.AsphaltFatigue.K1; set => EditFatigue(m => m.AsphaltFatigue = m.AsphaltFatigue with { K1 = value }); }

        [Category(Groups.Life), DisplayName("Asphalt k2"), Description(Law + "The asphalt is the project material and maybe the layers below it.")]
        public double AsphaltK2 { get => Model.AsphaltFatigue.K2; set => EditFatigue(m => m.AsphaltFatigue = m.AsphaltFatigue with { K2 = value }); }

        [Category(Groups.Life), DisplayName("Subgrade k1"), Description(Law + "The subgrade is the lowest layer.")]
        public double SubgradeK1 { get => Model.SubgradeFatigue.K1; set => EditFatigue(m => m.SubgradeFatigue = m.SubgradeFatigue with { K1 = value }); }

        [Category(Groups.Life), DisplayName("Subgrade k2"), Description(Law + "The subgrade is the lowest layer.")]
        public double SubgradeK2 { get => Model.SubgradeFatigue.K2; set => EditFatigue(m => m.SubgradeFatigue = m.SubgradeFatigue with { K2 = value }); }

        [Category(Groups.Life), DisplayName("Asphalt strain"), Description("Largest horizontal tension at the bottom of the asphalt, in microstrain, and its place.")]
        public string AsphaltStrain => Describe(Model.AsphaltStrain);

        [Category(Groups.Life), DisplayName("Subgrade strain"), Description("Largest vertical compression at the top of the subgrade, in microstrain, and its place.")]
        public string SubgradeStrain => Describe(Model.SubgradeStrain);

        [Category(Groups.Life), DisplayName("Asphalt N"), Description("Load repetitions until the asphalt cracks.")]
        public string AsphaltLife => Describe(Model.AsphaltFatigue, Model.AsphaltStrain);

        [Category(Groups.Life), DisplayName("Subgrade N"), Description("Load repetitions until the subgrade deforms too much.")]
        public string SubgradeLife => Describe(Model.SubgradeFatigue, Model.SubgradeStrain);

        private string Describe((double Strain, double X)? s)
            => s is { } v ? $"{v.Strain * 1e6:F1} at {v.X:G5}" : Model.Layers.Length == 0 ? "needs layers" : "run the analysis";

        private string Describe(FatigueLaw law, (double Strain, double X)? s)
            => !law.IsSet ? "needs k1 and k2" : s is { } v ? Describe(law.Repetitions(v.Strain)) : Describe(s);

        private static string Describe(double repetitions) => double.IsInfinity(repetitions) ? "unlimited" : repetitions.ToString("G4");

        [Category(Groups.Mesh), DisplayName("Six-node elements"), Description("Stress varies linearly in each element instead of being constant: much more accurate on the same mesh, but slower to solve.")]
        public bool QuadraticElements { get => Model.QuadraticElements; set => Edit(m => m.QuadraticElements = value); }

        [Category(Groups.Mesh), DisplayName("Element size"), Description("Largest element size; 0 = automatic.")]
        public double MeshSize { get => Model.MeshSize; set => EditMesh(m => m.MeshSize = value); }

        [Category(Groups.Mesh), DisplayName("Size growth"), Description("Elements may be this much larger for each unit of distance from the loads on the outlines; the element sizes are then those at the load. 0 = the same everywhere, 0.1 suits most bodies.")]
        public double MeshGrowth { get => Model.MeshGrowth; set => EditMesh(m => m.MeshGrowth = value); }

        [Category(Groups.Mesh)] public int Nodes => Model.NodesNo;
        [Category(Groups.Mesh)] public int Elements => Model.ElementsNo;
        [Category(Groups.Mesh), DisplayName("Supported nodes"), Description("Supports given on single nodes, not on outlines.")] public int Supports => Model.SupportsNo;
        [Category(Groups.Mesh), DisplayName("Loaded nodes"), Description("Loads given on single nodes, not on outlines.")] public int Loads => Model.LoadsNo;
    }

    /// <summary>One layer in the list editor of the property panel, which needs settable properties.</summary>
    [TypeConverter(typeof(ExpandableObjectConverter))]
    public sealed class LayerRow
    {
        [Description("Y coordinate where the layer begins.")]
        public double Top { get; set; }

        [DisplayName("Young's modulus")]
        public double YoungModulus { get; set; } = 210000;

        [DisplayName("Poisson's ratio")]
        public double PoissonRatio { get; set; } = 0.3;

        [DisplayName("Element size"), Description("Largest element size in the layer; 0 = as in the project.")]
        public double MeshSize { get; set; }

        [Description(MaterialProperties.DensityHelp)]
        public double Density { get; set; }

        [DisplayName("Bond at the top"), Description("Shear stress that makes the layer slip by one unit of length under the one above, in MPa/mm for example. 0 = slides freely, empty = fully bonded.")]
        public double? Bond { get; set; }

        [DisplayName("Friction at the top"), Description("Friction coefficient instead of a bond: the two sides can open, and hold each other only while they are pressed together. 0 = smooth, empty = the sides never open.")]
        public double? BorderFriction { get; set; }

        [DisplayName("Gap at the top"), Description("How much lower the layer begins than drawn: a gap that closes before the sides touch. Below 0 = overlap. Needs friction.")]
        public double Gap { get; set; }

        [Description("Viscoelastic material: shares of Young's modulus that fade away with time. Empty = elastic.")]
        [TypeConverter(typeof(RowCount))]
        public RelaxationRow[] Relaxation { get; set; } = Array.Empty<RelaxationRow>();

        [Category(Groups.Yielding), DisplayName("Yield stress"), Description(MaterialProperties.YieldHelp)]
        public double YieldStress { get; set; }

        [Category(Groups.Yielding), DisplayName("Hardening"), Description(MaterialProperties.HardeningHelp)]
        public double Hardening { get; set; }

        [Category(Groups.Yielding), DisplayName("Cohesion"), Description(MaterialProperties.CohesionHelp)]
        public double Cohesion { get; set; }

        [Category(Groups.Yielding), DisplayName("Friction angle"), Description(MaterialProperties.FrictionHelp)]
        public double Friction { get; set; }

        [Category(Groups.Yielding), DisplayName("Dilation angle"), Description(MaterialProperties.DilationHelp)]
        public double Dilation { get; set; }

        [Category(Groups.Yielding), DisplayName("Viscosity"), Description(MaterialProperties.ViscosityHelp)]
        public double Viscosity { get; set; }

        [Category(Groups.Yielding), DisplayName("Softening by heat"), Description(MaterialProperties.SofteningHelp)]
        public double Softening { get; set; }

        [Category(Groups.Temperature), DisplayName("Conductivity"), Description("Heat conductivity; needed if an edge has a temperature.")]
        public double Conductivity { get; set; }

        [Category(Groups.Temperature), DisplayName("Heat capacity"), Description("Heat capacity per volume (density times specific heat). 0 = the temperature is steady from the start; otherwise the body warms up during the analysis time.")]
        public double Capacity { get; set; }

        [Category(Groups.Temperature), DisplayName("Expansion"), Description("Thermal expansion: free strain per degree.")]
        public double Expansion { get; set; }

        [Category(Groups.Temperature), DisplayName("WLF C1"), Description("Temperature makes a viscoelastic material relax faster: log10 of the time factor = -C1 (T - Tref) / (C2 + T - Tref). 0 = no effect.")]
        public double C1 { get; set; }

        [Category(Groups.Temperature), DisplayName("WLF C2"), Description("Second constant of the WLF equation, in degrees. 0 = no effect.")]
        public double C2 { get; set; }

        [Category(Groups.Temperature), DisplayName("WLF Tref"), Description("Temperature at which the relaxation times are given.")]
        public double Reference { get; set; }

        public override string ToString() => $"from y = {Top}: E = {YoungModulus}";
    }

    /// <summary>One relaxation term in the list editor of the property panel.</summary>
    [TypeConverter(typeof(ExpandableObjectConverter))]
    public sealed class RelaxationRow
    {
        [Description("Share of the instantaneous Young's modulus, between 0 and 1; all shares together must stay below 1.")]
        public double Share { get; set; } = 0.1;

        [DisplayName("Relaxation time"), Description("After this time 37% of the share is left.")]
        public double Time { get; set; } = 1;

        public override string ToString() => $"{Share} of E, time {Time}";

        internal static RelaxationRow[] From(PronyTerm[] terms) => terms.Select(t => new RelaxationRow { Share = t.Share, Time = t.Time }).ToArray();

        internal static PronyTerm[] ToTerms(RelaxationRow[] rows) => rows.Select(r => new PronyTerm(r.Share, r.Time)).ToArray();
    }

    /// <summary>What the property panel shows for the selected nodes; empty = the nodes differ.</summary>
    internal sealed class NodeProperties
    {
        private readonly ModelEditor editor;
        private readonly EditTool tool;

        public NodeProperties(ModelEditor editor, EditTool tool)
        {
            this.editor = editor;
            this.tool = tool;
        }

        private Model Model => editor.Model;

        private T? Common<T>(Func<int, T> value) where T : struct
        {
            var values = tool.Selection.Select(value).Distinct().Take(2).ToList();
            return values.Count == 1 ? values[0] : (T?)null;
        }

        [Category("Nodes"), DisplayName("Selected")]
        public string Selected => tool.Selection.Count == 1
            ? "Node " + Model.Nodes[tool.Selection.First()].NodeNo : tool.Selection.Count + " nodes";

        [Category("Nodes"), Description("Moves the selected nodes to this coordinate.")]
        public double? X { get => Common(i => Model.Nodes[i].X); set => Move(value, null); }

        [Category("Nodes"), Description("Moves the selected nodes to this coordinate.")]
        public double? Y { get => Common(i => Model.Nodes[i].Y); set => Move(null, value); }

        [Category("Support"), DisplayName("Fixed in X (r)")]
        public bool? FixX
        {
            get => IsFixed(s => s.RestraintX);
            set { if (value is { } v) editor.Apply(m => m.SetSupport(tool.Selection, v, null)); }
        }

        [Category("Support"), DisplayName("Fixed in Y (z)")]
        public bool? FixY
        {
            get => IsFixed(s => s.RestraintY);
            set { if (value is { } v) editor.Apply(m => m.SetSupport(tool.Selection, null, v)); }
        }

        [Category("Load (per node)"), DisplayName("Fx (Fr)")]
        public double? Fx
        {
            get => Load(l => l.Fx);
            set { if (value is { } v) editor.Apply(m => m.SetLoad(tool.Selection, Finite(v), null)); }
        }

        [Category("Load (per node)"), DisplayName("Fy (Fz)")]
        public double? Fy
        {
            get => Load(l => l.Fy);
            set { if (value is { } v) editor.Apply(m => m.SetLoad(tool.Selection, null, Finite(v))); }
        }

        // Tables by node, because every node of a large mesh may be selected.
        private bool? IsFixed(Func<Support, int> restraint)
        {
            var nodes = Model.Supports.Where(s => restraint(s) == 1).Select(s => s.NodeNo).ToHashSet();
            return Common(i => nodes.Contains(i + 1));
        }

        private double? Load(Func<PointLoad, double> component)
        {
            var loads = Model.PointLoads.ToLookup(l => l.NodeNo, component);
            return Common(i => loads[i + 1].Sum());
        }

        private static double Finite(double value)
            => double.IsFinite(value) ? value : throw new ArgumentException("The value must be a finite number.");

        private void Move(double? x, double? y)
        {
            if (tool.Selection.Count != 1)
                throw new InvalidOperationException("Select a single node to set its coordinates.");
            if (x == null && y == null) return;

            int i = tool.Selection.First();
            var node = Model.Nodes[i];
            double toX = Finite(x ?? node.X), toY = Finite(y ?? node.Y);

            // A corner of the outline takes the generated mesh with it.
            if (tool.ContourPointAt(node.X, node.Y) is { } p) tool.MoveContourPoint(p.Contour, p.Index, (toX, toY));
            else editor.Apply(m => m.MoveNodes(tool.Selection, toX - node.X, toY - node.Y));
        }
    }
}
