using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using FEMaster.Core;
using Xunit;

namespace FEMaster.Tests
{
    // Every material must work in every problem type, with every element and border, wherever it is given.
    public class EveryCombinationTests
    {
        public static readonly TheoryData<ProblemTypes, bool> Kinds = new TheoryData<ProblemTypes, bool>
        {
            { ProblemTypes.PlaneStress, false }, { ProblemTypes.PlaneStress, true }, { ProblemTypes.PlaneStrain, false },
            { ProblemTypes.PlaneStrain, true }, { ProblemTypes.Axisymmetric, false }, { ProblemTypes.Axisymmetric, true }
        };

        private static readonly Thermal Warm = new Thermal(1, 1, 1e-4, 5, 100, 20);

        private static readonly (string Name, Material Material)[] Kept =
        {
            ("elastic", new Material(1000, 0.3)),
            ("creeping", new Material(1000, 0.3) { Relaxation = new[] { new PronyTerm(0.4, 0.5), new PronyTerm(0.3, 3) }, Thermal = Warm }),
            ("metal", new Material(1000, 0.3) { Plasticity = new Plasticity(4, 50), Thermal = Warm }),
            ("soil", new Material(1000, 0.3) { Plasticity = new Plasticity(0, 0, 3.6, 20, 5), Thermal = Warm }),
            ("asphalt", new Material(1000, 0.3) { Relaxation = new[] { new PronyTerm(0.4, 0.5), new PronyTerm(0.3, 3) }, Plasticity = new Plasticity(0, 0, 3.6, 20, 5, 50), Thermal = Warm }),
        };

        private static (double, double)[] Rect(double x0, double y0, double x1, double y1) => new[] { (x0, y0), (x1, y0), (x1, y1), (x0, y1) };

        private static Condition On(int edge, ConditionKind kind, double x, double y) => new Condition(kind, 0, edge, 1, x, y);

        private static double Pressure(ProblemTypes type) => type == ProblemTypes.Axisymmetric ? 13 : 10; // a ring around the load helps to carry it

        // A block, or a cylinder, that is pressed on the middle of its top and then let go, while it warms up from there if it can.
        private static Model Block(ProblemTypes type, bool sixNodes, bool isWarm, params Condition[] below) => new Model
        {
            ProblemType = type, QuadraticElements = sixNodes, YoungModulus = 1000, PoissonRatio = 0.3, MeshSize = 2, AnalysisTime = 2, LoadDuration = 1, InitialTemperature = 20,
            Contours = new[] { new[] { (0.0, 0.0), (10, 0), (10, 8), (5, 8), (0, 8) } },
            Conditions = below.Append(On(4, ConditionKind.Support, 1, 0)).Append(On(3, ConditionKind.Pressure, Pressure(type), 0))
                .Concat(isWarm ? new[] { On(3, ConditionKind.Temperature, 30, 1) } : Array.Empty<Condition>()).ToArray()
        };

        private static void SameResults(Model a, Model b)
        {
            Assert.Null(b.Failure);
            Assert.Equal(a.TimeSteps.Select(s => s.Time), b.TimeSteps.Select(s => s.Time));
            Assert.Equal(a.Nodes.Select(n => (n.X, n.Y)), b.Nodes.Select(n => (n.X, n.Y)));
            double size = a.TimeSteps.Max(s => s.LargestDisplacement), stress = a.TimeSteps.Max(s => s.CornerStresses.Max(Math.Abs));
            foreach (var (s, t) in a.TimeSteps.Zip(b.TimeSteps))
            {
                for (int i = 0; i < s.Deformations.Length; i++) Assert.InRange(t.Deformations[i] - s.Deformations[i], -1e-6 * size, 1e-6 * size);
                for (int i = 0; i < s.CornerStresses.Length; i++) Assert.InRange(t.CornerStresses[i] - s.CornerStresses[i], -1e-5 * stress, 1e-5 * stress);
            }
        }

        [Theory]
        [MemberData(nameof(Kinds))]
        public void AMaterialIsTheSameInTheProjectALayerAnOutlineAndAFile(ProblemTypes type, bool sixNodes)
        {
            foreach (var (name, material) in Kept)
            {
                Model Make(Action<Model> give)
                {
                    var m = Block(type, sixNodes, material.Thermal.Conductivity > 0, On(0, ConditionKind.Support, 0, 1));
                    give(m);
                    MeshGenerator.Generate(m);
                    m.Analyse();
                    return m;
                }
                var project = Make(m => m.ProjectMaterial = material);
                Assert.Null(project.Failure);
                Assert.Equal(material.Plasticity.IsSet, project.TimeSteps.Any(s => s.CornerPlastic?.Max() > 1e-4));
                SameResults(project, Make(m => m.Layers = new[] { new Layer(8, material) }));
                var outline = Make(m => m.Regions = new[] { new Region(0, material) });
                SameResults(project, outline);

                var text = new StringWriter();
                outline.Write(text);
                var back = Model.Load(new MemoryStream(Encoding.UTF8.GetBytes(text.ToString())), e => throw e);
                back.Analyse();
                SameResults(outline, back);
            }
        }

        // An inclusion of each material in each other one, held by each kind of border.
        [Theory]
        [MemberData(nameof(Kinds))]
        public void EveryMaterialWorksWithEveryBorderAndInfiniteGround(ProblemTypes type, bool sixNodes)
        {
            var borders = new Func<Material, Material>[]
            {
                m => m, m => m with { Bond = 200 }, m => m with { Friction = 0.4 }, m => m with { Friction = 0.4, Gap = -0.002 }, m => m with { Friction = 0.4, Gap = 0.002 }
            };
            var failed = new List<string>();
            for (int around = 0; around < Kept.Length; around++)
                for (int b = 0; b < borders.Length; b++)
                {
                    foreach (int inside in new[] { around + b, around + b + 1 })
                    {
                        bool isInfinite = inside % 2 == 0;
                        var (name, material) = Kept[inside % Kept.Length];
                        string what = $"{name} in {Kept[around].Name}, border {b}, infinite {isInfinite}";
                        var m = Block(type, sixNodes, material.Thermal.Conductivity > 0 && Kept[around].Material.Thermal.Conductivity > 0, On(0, isInfinite ? ConditionKind.Infinite : ConditionKind.Support, isInfinite ? 1 : 0, isInfinite ? 0 : 1));
                        m.ProjectMaterial = Kept[around].Material;
                        if (b == 4) m.LoadDuration = 0; // without the load nothing would hold a part with play
                        m.Contours = m.Contours.Append(Rect(3, 3, 6, 6)).ToArray();
                        m.Regions = new[] { new Region(1, borders[b](material) with { YoungModulus = 3000 }) };
                        try
                        {
                            MeshGenerator.Generate(m);
                            m.Analyse();
                            if (m.Failure != null) failed.Add($"{what}: {m.Failure}");
                            double force = Pressure(type) * (type == ProblemTypes.Axisymmetric ? Math.PI * 25 : 5);
                            foreach (var s in m.TimeSteps.Where(s => !isInfinite))
                            {
                                double held = Enumerable.Range(0, m.NodesNo).Sum(i => s.Reactions[i * 2 + 1]);
                                if (!(Math.Abs(held - (s.IsLoaded ? force : 0)) < 1e-5 * force)) failed.Add($"{what}: t = {s.Time}, {held} for {force}");
                            }
                            if (!m.TimeSteps.All(s => s.Deformations.Concat(s.CornerStresses).All(double.IsFinite))) failed.Add(what + ": not a number");
                        }
                        catch (InvalidOperationException e) { failed.Add($"{what}: {e.Message}"); }
                    }
                }
            Assert.True(failed.Count == 0, string.Join("\n", failed));
        }

        // Expected: elastic theory of layers under a strip (Fourier integral), the strain along x and the stress along y at the bottom of the upper two layers.
        [Theory]
        [InlineData(ProblemTypes.PlaneStrain, new[] { 5.44046e-4, 1.369687e-3 }, new[] { -0.301768, -0.133384 })]
        [InlineData(ProblemTypes.PlaneStress, new[] { 5.18989e-4, 1.398667e-3 }, new[] { -0.310674, -0.133327 })]
        public void LayersUnderAStripAgreeWithTheory(ProblemTypes type, double[] strains, double[] stresses)
        {
            var strip = new Pavement(new[] { new PavementLayer(150, new Material(5000, 0.35)), new PavementLayer(300, new Material(300, 0.35)), new PavementLayer(0, new Material(50, 0.4)) }, 0.7, 150, 0, type);
            var m = new Model();
            strip.ApplyTo(m);
            m.Analyse();
            for (int layer = 0; layer < 2; layer++)
            {
                double At(ResultType result) => m.GetCornerValues(result, out _, out _).Where((_, i) => m.MaterialOf(i / 3) == layer && m.Nodes[m.CornerNode(i)] is var n && n.X == 0 && n.Y == m.Layers[layer].Top).Average();
                Assert.Equal(1, At(ResultType.EpsilonX) / strains[layer], 0.025);
                Assert.Equal(1, At(ResultType.SigmaY) / stresses[layer], 0.025);
            }

            // read back, and made a circle and a strip again; also after a change of the problem type alone
            var read = Pavement.Of(m);
            Assert.Equal((type, 0.7, 150.0, 0.0), (read.Type, read.Pressure, read.Radius, read.WheelSpacing));
            Assert.Equal(strip.Layers.Select(l => (l.Thickness, l.Material.YoungModulus)), read.Layers.Select(l => (l.Thickness, l.Material.YoungModulus)));
            int count = m.Conditions.Length;
            (read with { Type = ProblemTypes.Axisymmetric }).ApplyTo(m);
            Assert.Equal((ProblemTypes.Axisymmetric, count - 1), (m.ProblemType, m.Conditions.Length));
            m.ProblemType = type;
            Pavement.Of(m).ApplyTo(m);
            Assert.Equal((type, count), (m.ProblemType, m.Conditions.Length));
            Assert.Throws<InvalidOperationException>(() => (read with { WheelSpacing = 400 }).ApplyTo(new Model()));
        }
    }
}
