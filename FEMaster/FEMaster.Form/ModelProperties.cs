using System;
using System.ComponentModel;
using System.Linq;
using FEMaster.Core;
using FEMaster.Form.Drawing;

namespace FEMaster.Form
{
    /// <summary>What the property panel shows when nothing is selected. Every change is one undoable edit.</summary>
    internal sealed class ModelProperties
    {
        private readonly ModelEditor editor;

        public ModelProperties(ModelEditor editor) { this.editor = editor; }

        private Model Model => editor.Model;

        private void Edit(Action<Model> edit) => editor.Apply(m => { edit(m); m.ValidateMaterial(); });

        [Category("Material"), DisplayName("Young's modulus")]
        public double YoungModulus { get => Model.YoungModulus; set => Edit(m => m.YoungModulus = value); }

        [Category("Material"), DisplayName("Poisson's ratio")]
        public double PoissonRatio { get => Model.PoissonRatio; set => Edit(m => m.PoissonRatio = value); }

        private const string RelaxationHelp = "Viscoelastic material: each term is a share of the instantaneous Young's modulus that fades away with time as exp(-t / relaxation time). Empty = elastic.";

        [Category("Material"), Description(RelaxationHelp)]
        public RelaxationRow[] Relaxation
        {
            get => RelaxationRow.From(Model.Relaxation);
            set => Edit(m => m.Relaxation = RelaxationRow.ToTerms(value));
        }

        [Category("Temperature"), DisplayName("At the start"), Description("Temperature of the whole body at the start, when it has no thermal stress. Without a temperature on an edge it stays like this.")]
        public double InitialTemperature { get => Model.InitialTemperature; set => Edit(m => m.InitialTemperature = value); }

        [Category("Temperature"), DisplayName("Conductivity"), Description("Heat conductivity; needed if an edge has a temperature.")]
        public double Conductivity { get => Model.Thermal.Conductivity; set => Edit(m => m.Thermal = m.Thermal with { Conductivity = value }); }

        [Category("Temperature"), DisplayName("Heat capacity"), Description("Heat capacity per volume (density times specific heat). 0 = the temperature is steady from the start; otherwise the body warms up during the analysis time.")]
        public double Capacity { get => Model.Thermal.Capacity; set => Edit(m => m.Thermal = m.Thermal with { Capacity = value }); }

        [Category("Temperature"), DisplayName("Expansion"), Description("Thermal expansion: free strain per degree.")]
        public double Expansion { get => Model.Thermal.Expansion; set => Edit(m => m.Thermal = m.Thermal with { Expansion = value }); }

        [Category("Temperature"), DisplayName("WLF C1"), Description("Temperature makes a viscoelastic material relax faster: log10 of the time factor = -C1 (T - Tref) / (C2 + T - Tref). 0 = no effect.")]
        public double C1 { get => Model.Thermal.C1; set => Edit(m => m.Thermal = m.Thermal with { C1 = value }); }

        [Category("Temperature"), DisplayName("WLF C2"), Description("Second constant of the WLF equation, in degrees. 0 = no effect.")]
        public double C2 { get => Model.Thermal.C2; set => Edit(m => m.Thermal = m.Thermal with { C2 = value }); }

        [Category("Temperature"), DisplayName("WLF Tref"), Description("Temperature at which the relaxation times are given.")]
        public double Reference { get => Model.Thermal.Reference; set => Edit(m => m.Thermal = m.Thermal with { Reference = value }); }

        [Category("Time"), DisplayName("Analysis time"), Description("How long time curves, relaxation and heat are followed, in the unit of the relaxation times; 0 = only the first instant.")]
        public double AnalysisTime { get => Model.AnalysisTime; set => Edit(m => m.AnalysisTime = value); }

        [Category("Time"), DisplayName("Load duration"), Description("Loads that follow no time curve act from time 0 for this long and are then taken off; 0 = they stay on.")]
        public double LoadDuration { get => Model.LoadDuration; set => Edit(m => m.LoadDuration = value); }

        [Category("Material"), Description("Horizontal layers with their own material, each from its top down to the next one. The material above fills the rest.")]
        public LayerRow[] Layers
        {
            get => Model.Layers.Select(l => new LayerRow { Top = l.Top, YoungModulus = l.YoungModulus, PoissonRatio = l.PoissonRatio, MeshSize = l.MeshSize, Relaxation = RelaxationRow.From(l.Relaxation),
                Conductivity = l.Thermal.Conductivity, Capacity = l.Thermal.Capacity, Expansion = l.Thermal.Expansion,
                C1 = l.Thermal.C1, C2 = l.Thermal.C2, Reference = l.Thermal.Reference }).ToArray();
            set => editor.Apply(m =>
            {
                m.Layers = value.Select(r => new Layer(r.Top, r.YoungModulus, r.PoissonRatio, r.MeshSize) 
                {
                    Relaxation = RelaxationRow.ToTerms(r.Relaxation),
                    Thermal = new Thermal(r.Conductivity, r.Capacity, r.Expansion, r.C1, r.C2, r.Reference)
                }).ToArray();
                m.ValidateMaterial();
                if (m.IsMeshGenerated) MeshGenerator.Generate(m);
            });
        }

        [Category("Section"), Description("Not used by axisymmetric problems.")]
        public double Thickness { get => Model.Thickness; set => Edit(m => m.Thickness = value); }

        [Category("Section"), DisplayName("Problem type"), Description("Axisymmetric: X is the radius, Y the axis of revolution; forces are totals for the full ring.")]
        public ProblemTypes ProblemType { get => Model.ProblemType; set => Edit(m => m.ProblemType = value); }

        [Category("Section"), DisplayName("Second wheel at"), Description("Axisymmetric only: distance to the center of an equal second wheel; 0 = one wheel. The results are then those in the vertical plane through both centers.")]
        public double WheelSpacing { get => Model.WheelSpacing; set => Edit(m => m.WheelSpacing = value); }

        private const string Law = "Allowed load repetitions N = k1 * strain^(-k2), with the strain as a plain number: 200 microstrain = 0.0002. 0 = not used. ";

        private void EditFatigue(Action<Model> edit) => editor.Apply(m => { edit(m); m.ValidateMaterial(); }, keepResults: true);

        [Category("Pavement life"), DisplayName("Asphalt k1"), Description(Law + "The asphalt is the project material.")]
        public double AsphaltK1 { get => Model.AsphaltFatigue.K1; set => EditFatigue(m => m.AsphaltFatigue = m.AsphaltFatigue with { K1 = value }); }

        [Category("Pavement life"), DisplayName("Asphalt k2"), Description(Law + "The asphalt is the project material.")]
        public double AsphaltK2 { get => Model.AsphaltFatigue.K2; set => EditFatigue(m => m.AsphaltFatigue = m.AsphaltFatigue with { K2 = value }); }

        [Category("Pavement life"), DisplayName("Subgrade k1"), Description(Law + "The subgrade is the lowest layer.")]
        public double SubgradeK1 { get => Model.SubgradeFatigue.K1; set => EditFatigue(m => m.SubgradeFatigue = m.SubgradeFatigue with { K1 = value }); }

        [Category("Pavement life"), DisplayName("Subgrade k2"), Description(Law + "The subgrade is the lowest layer.")]
        public double SubgradeK2 { get => Model.SubgradeFatigue.K2; set => EditFatigue(m => m.SubgradeFatigue = m.SubgradeFatigue with { K2 = value }); }

        [Category("Pavement life"), DisplayName("Asphalt strain"), Description("Largest horizontal tension at the bottom of the asphalt, in microstrain, and its place.")]
        public string AsphaltStrain => Describe(Model.AsphaltStrain);

        [Category("Pavement life"), DisplayName("Subgrade strain"), Description("Largest vertical compression at the top of the subgrade, in microstrain, and its place.")]
        public string SubgradeStrain => Describe(Model.SubgradeStrain);

        [Category("Pavement life"), DisplayName("Asphalt N"), Description("Load repetitions until the asphalt cracks.")]
        public string AsphaltLife => Describe(Model.AsphaltFatigue, Model.AsphaltStrain);

        [Category("Pavement life"), DisplayName("Subgrade N"), Description("Load repetitions until the subgrade deforms too much.")]
        public string SubgradeLife => Describe(Model.SubgradeFatigue, Model.SubgradeStrain);

        private string Describe((double Strain, double X)? s)
            => s is { } v ? $"{v.Strain * 1e6:F1} at {v.X:G5}" : Model.Layers.Length == 0 ? "needs layers" : "run the analysis";

        private string Describe(FatigueLaw law, (double Strain, double X)? s)
            => !law.IsSet ? "needs k1 and k2" : s is { } v ? Describe(law.Repetitions(v.Strain)) : Describe(s);

        private static string Describe(double repetitions) => double.IsInfinity(repetitions) ? "unlimited" : repetitions.ToString("G4");

        [Category("Mesh"), DisplayName("Six-node elements"), Description("Stress varies linearly in each element instead of being constant: much more accurate on the same mesh, but slower to solve.")]
        public bool QuadraticElements { get => Model.QuadraticElements; set => Edit(m => m.QuadraticElements = value); }

        [Category("Mesh"), DisplayName("Element size"), Description("Largest element size; 0 = automatic.")]
        public double MeshSize
        {
            get => Model.MeshSize;
            set => editor.Apply(m =>
            {
                m.MeshSize = value;
                m.ValidateMaterial();
                if (m.IsMeshGenerated) MeshGenerator.Generate(m);
            });
        }

        [Category("Mesh")] public int Nodes => Model.NodesNo;
        [Category("Mesh")] public int Elements => Model.ElementsNo;
        [Category("Mesh"), DisplayName("Supported nodes"), Description("Supports given on single nodes, not on outlines.")] public int Supports => Model.SupportsNo;
        [Category("Mesh"), DisplayName("Loaded nodes"), Description("Loads given on single nodes, not on outlines.")] public int Loads => Model.LoadsNo;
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

        [Description("Viscoelastic material: shares of Young's modulus that fade away with time. Empty = elastic.")]
        public RelaxationRow[] Relaxation { get; set; } = Array.Empty<RelaxationRow>();

        [Category("Temperature"), DisplayName("Conductivity"), Description("Heat conductivity; needed if an edge has a temperature.")]
        public double Conductivity { get; set; }

        [Category("Temperature"), DisplayName("Heat capacity"), Description("Heat capacity per volume (density times specific heat). 0 = the temperature is steady from the start; otherwise the body warms up during the analysis time.")]
        public double Capacity { get; set; }

        [Category("Temperature"), DisplayName("Expansion"), Description("Thermal expansion: free strain per degree.")]
        public double Expansion { get; set; }

        [Category("Temperature"), DisplayName("WLF C1"), Description("Temperature makes a viscoelastic material relax faster: log10 of the time factor = -C1 (T - Tref) / (C2 + T - Tref). 0 = no effect.")]
        public double C1 { get; set; }

        [Category("Temperature"), DisplayName("WLF C2"), Description("Second constant of the WLF equation, in degrees. 0 = no effect.")]
        public double C2 { get; set; }

        [Category("Temperature"), DisplayName("WLF Tref"), Description("Temperature at which the relaxation times are given.")]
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
            get => Common(i => IsFixed(i, s => s.RestraintX));
            set { if (value is { } v) editor.Apply(m => m.SetSupport(tool.Selection, v, null)); }
        }

        [Category("Support"), DisplayName("Fixed in Y (z)")]
        public bool? FixY
        {
            get => Common(i => IsFixed(i, s => s.RestraintY));
            set { if (value is { } v) editor.Apply(m => m.SetSupport(tool.Selection, null, v)); }
        }

        [Category("Load (per node)"), DisplayName("Fx (Fr)")]
        public double? Fx
        {
            get => Common(i => Model.PointLoads.Where(l => l.NodeNo == i + 1).Sum(l => l.Fx));
            set { if (value is { } v) editor.Apply(m => m.SetLoad(tool.Selection, Finite(v), null)); }
        }

        [Category("Load (per node)"), DisplayName("Fy (Fz)")]
        public double? Fy
        {
            get => Common(i => Model.PointLoads.Where(l => l.NodeNo == i + 1).Sum(l => l.Fy));
            set { if (value is { } v) editor.Apply(m => m.SetLoad(tool.Selection, null, Finite(v))); }
        }

        private bool IsFixed(int node, Func<Support, int> restraint)
            => Model.Supports.Any(s => s.NodeNo == node + 1 && restraint(s) == 1);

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
