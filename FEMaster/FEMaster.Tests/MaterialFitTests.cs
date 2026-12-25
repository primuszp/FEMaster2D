using System;
using System.Globalization;
using System.IO;
using System.Linq;
using FEMaster.Core;
using Xunit;

namespace FEMaster.Tests
{
    public class MaterialFitTests
    {
        private static readonly Material Asphalt = new Material(3000, 0.35);

        private static double[][] Table(string name) => File.ReadLines(Path.Combine(AppContext.BaseDirectory, "Samples", name)).Skip(2)
            .Select(l => l.Split(';').Select(v => double.Parse(v, CultureInfo.InvariantCulture)).ToArray()).ToArray();

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void StiffnessOfAKnownMaterialIsFoundAgain(bool hasPhases)
        {
            var known = new Material(20000, 0.35)
            {
                Relaxation = Enumerable.Range(0, 10).Select(i => new PronyTerm(0.099, 1e-6 * Math.Pow(10, i))).ToArray(), Thermal = new Thermal(0, 0, 0, 15, 140, 20)
            };
            var tests = (from t in new[] { 0.0, 10, 20, 35, 50 } from f in new[] { 0.1, 1, 10, 25 } let m = MaterialFit.Modulus(known, t, f) select new StiffnessTest(t, f, m.Size, hasPhases ? m.Phase : double.NaN)).ToArray();
            var fit = MaterialFit.Stiffness(Asphalt, tests, 20);
            Assert.InRange(fit.Error, 0, hasPhases ? 0.005 : 0.03);
            foreach (double t in new[] { 5.0, 30, 45 }) // between the tests
                foreach (double f in new[] { 0.3, 3 }) Assert.InRange(MaterialFit.Modulus(fit.Material, t, f).Size / MaterialFit.Modulus(known, t, f).Size, 0.96, 1.04);
            foreach (double t in new[] { 0.0, 50 }) Assert.InRange(Math.Log10(fit.Material.Thermal.Shift(t) / known.Thermal.Shift(t)), -0.15, 0.15);
        }

        // The model follows the test: a bar under a load that swings shows the modulus that the fit used.
        [Fact]
        public void MeasuredStiffnessIsFollowedByTheSolver()
        {
            var tests = Table("fit-stiffness.csv").Select(r => new StiffnessTest(r[0], r[1], r[2], r[3])).ToArray();
            Assert.Equal(30, tests.Length);
            var fit = MaterialFit.Stiffness(Asphalt, tests, 21.1);
            Assert.InRange(fit.Error, 0, 0.10); // two samples of the mixture differ by 20 % on average
            Assert.InRange(tests.Average(t => Math.Abs(MaterialFit.Modulus(fit.Material, t.Temperature, t.Frequency).Phase - t.Phase)), 0, 4);
            foreach (var (temperature, frequency) in new[] { (21.1, 1.0), (54.4, 10) })
            {
                var m = Cylinder(fit.Material, 0, 1);
                m.InitialTemperature = temperature;
                m.Curves = new[] { TimeCurve.Sine("", 1 / frequency) };
                m.AnalysisTime = 12 / frequency;
                m.Analyse();
                double largest = m.TimeSteps.Where(s => s.Time > 11 / frequency).Max(Shortening), least = m.TimeSteps.Where(s => s.Time > 11 / frequency).Min(Shortening);
                Assert.InRange(2 / (largest - least) / MaterialFit.Modulus(fit.Material, temperature, frequency).Size, 0.97, 1.03);
            }
        }

        [Fact]
        public void MeasuredStrengthAgreesWithThePaper()
        {
            var fit = MaterialFit.Strength(Asphalt, Table("fit-strength.csv").Select(r => new StrengthTest(r[0], r[1], r[2])).ToArray(), 40);
            Assert.InRange(fit.Error, 0, 0.02);
            Assert.InRange(fit.Material.Plasticity.Cohesion, 0.45, 0.50); // the authors found 0.475 and 31.0 degrees
            Assert.InRange(fit.Material.Plasticity.Friction, 28.5, 32);
            Assert.Equal(0, fit.Material.Plasticity.Viscosity);
        }

        private static readonly Material Known = Asphalt with
        {
            Relaxation = new[] { new PronyTerm(0.5, 0.05), new PronyTerm(0.3, 1) }, Thermal = new Thermal(0, 0, 0, 10, 120, 20), Plasticity = new Plasticity(0, 0, 0.15, 30, 0, 400)
        };

        // The numbers that tests on a known material would give, computed by the solver, must lead back to it.
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void StrengthAndViscosityAreFoundAgain(bool isMetal)
        {
            var known = isMetal ? Known with { Plasticity = new Plasticity(0.6, Viscosity: 400, Softening: 0.03) } : Known;
            var start = Asphalt with { Thermal = Known.Thermal, Plasticity = isMetal ? new Plasticity(1, Softening: 0.03) : default };
            StrengthTest Press(double confinement, double rate)
            {
                var m = Cylinder(known, confinement, 0);
                m.Conditions = m.Conditions.Where(c => c.First != 2).Append(new Condition(ConditionKind.Support, 0, 2, 1, 0, 1) { MoveY = -100 * 0.1, Curve = 1 }).ToArray();
                m.Curves = new[] { new TimeCurve("", 0, new[] { (0.0, 0.0), (0.1 / rate, 1.0) }) };
                m.AnalysisTime = 0.1 / rate;
                m.InitialTemperature = 30;
                m.Analyse();
                Assert.Null(m.Failure);
                return new StrengthTest(confinement, -m.GetElementValue(ResultType.SigmaY, 0), rate);
            }
            var fit = MaterialFit.Strength(start, new[] { Press(0, 0.001), Press(0, 0.01), Press(0.2, 0.001), Press(0.2, 0.01) }, 30);
            Same(known, fit, 0.01);
        }

        [Theory]
        [InlineData(PulseShape.Haversine)]
        [InlineData(PulseShape.Block)]
        public void RepeatedLoadsLeadBackToTheMaterial(PulseShape shape)
        {
            StrengthTest Repeat(double confinement, double more)
            {
                const int cycles = 12;
                var m = Cylinder(Known, confinement, more);
                m.Curves = new[] { TimeCurve.Pulses("", shape, 0.1, new[] { 0.0 }, new[] { 1.0 }, 1) };
                m.AnalysisTime = cycles;
                m.InitialTemperature = 30;
                m.Analyse();
                double Left(int cycle) => Shortening(m.TimeSteps.First(s => Math.Abs(s.Time - cycle) < 1e-9)); // before the next block jumps on
                return new StrengthTest(confinement, confinement + more, (Left(cycles) - Left(cycles - 2)) / 2);
            }
            var tests = new[] { Repeat(0, 0.7), Repeat(0, 1.0), Repeat(0.1, 1.0), Repeat(0.1, 1.4) };
            Same(Known, MaterialFit.RepeatedLoad(Asphalt with { Thermal = Known.Thermal }, tests, 30, shape, 0.1), 0.05);

            // one test tells the viscosity only
            var one = MaterialFit.RepeatedLoad(Known with { Plasticity = Known.Plasticity with { Viscosity = 1 } }, tests.Take(1).ToArray(), 30, shape, 0.1);
            Same(Known, one, 0.05);
            Assert.Throws<InvalidOperationException>(() => MaterialFit.RepeatedLoad(Asphalt, tests.Take(1).ToArray(), 30, shape, 0.1));
        }

        [Fact]
        public void AnyMaterialTakesOverAFit()
        {
            var editor = new ModelEditor();
            editor.Open(new Model
            {
                YoungModulus = 100, PoissonRatio = 0.3, Contours = new[] { new[] { (0.0, 0.0), (4, 0), (4, 4), (0, 4) }, new[] { (1.0, 1.0), (2, 1), (2, 1.5), (1, 1.5) } },
                Layers = new[] { new Layer(3, 200, 0.3, 0.5) { Bond = 7 } }, Regions = new[] { new Region(1, 300, 0.3) { Friction = 0.4 } }
            });
            for (int i = 0; i < 3; i++)
            {
                int index = i;
                var old = editor.Model.Materials;
                editor.Apply(m => m.SetMaterial(index, Known));
                var now = editor.Model.Materials;
                for (int k = 0; k < 3; k++) Assert.Equal(k == i ? (3000, 0.15) : (old[k].YoungModulus, old[k].Plasticity.Cohesion), (now[k].YoungModulus, now[k].Plasticity.Cohesion));
                Assert.Equal((old[i].MeshSize, old[i].Bond, old[i].Friction), (now[i].MeshSize, now[i].Bond, now[i].Friction));
                editor.Undo();
                Assert.Equal(old.Select(m => m.YoungModulus), editor.Model.Materials.Select(m => m.YoungModulus));
            }
            Assert.Equal(3, editor.Model.Layers[0].Top);
        }

        // The viscosity is given at the reference temperature, so it must follow when a fit moves that.
        [Fact]
        public void ViscosityFollowsTheReferenceTemperature()
        {
            var tests = Table("fit-stiffness.csv").Select(r => new StiffnessTest(r[0], r[1], r[2], r[3])).ToArray();
            var fit = MaterialFit.Stiffness(Known, tests, 30);
            Assert.Equal(400 * Known.Thermal.Shift(30), fit.Material.Plasticity.Viscosity, 2);
            Assert.Equal(1, fit.Material.Thermal.Shift(30));
        }

        [Fact]
        public void UselessTestsAreRefused()
        {
            void Refused(Action fit) => Assert.Throws<InvalidOperationException>(fit);
            StiffnessTest At(double t, double f, double e, double phase = double.NaN) => new StiffnessTest(t, f, e, phase);
            Refused(() => MaterialFit.Stiffness(Asphalt, new[] { At(20, 1, 100), At(20, 10, 200) }, 20));
            Refused(() => MaterialFit.Stiffness(Asphalt, new[] { At(10, 1, 100), At(20, 1, 200), At(30, 1, 50) }, 20));
            Refused(() => MaterialFit.Stiffness(Asphalt, new[] { At(20, 1, 100), At(20, 10, -1), At(20, 100, 50) }, 20));
            Refused(() => MaterialFit.Stiffness(Asphalt, new[] { At(20, 1, 100, 20), At(20, 10, 200), At(20, 100, 300) }, 20));
            Refused(() => MaterialFit.Stiffness(Asphalt, new[] { At(20, 1, 100), At(20, 10, 200), At(20, 100, 300) }, 30));
            Refused(() => MaterialFit.Strength(Asphalt, Array.Empty<StrengthTest>(), 20));
            Refused(() => MaterialFit.Strength(Asphalt, new[] { new StrengthTest(1, 0.5, 0) }, 20));
            Refused(() => MaterialFit.RepeatedLoad(Asphalt, new[] { new StrengthTest(0, 0.5, 0), new StrengthTest(0, 0.6, 1) }, 20, PulseShape.Block, 0.1));
            Refused(() => MaterialFit.RepeatedLoad(Asphalt with { Plasticity = new Plasticity(0, 0, 5, 30) }, new[] { new StrengthTest(0, 0.5, 1e-5) }, 20, PulseShape.Block, 0.1));
        }

        private static void Same(Material known, MaterialFit fit, double error)
        {
            var (a, b) = (known.Plasticity, fit.Material.Plasticity);
            Assert.InRange(fit.Error, 0, error);
            Assert.InRange(b.YieldStress, a.YieldStress * (1 - error), a.YieldStress * (1 + error));
            Assert.InRange(b.Cohesion, a.Cohesion * (1 - error), a.Cohesion * (1 + error));
            Assert.InRange(b.Friction, a.Friction - 40 * error, a.Friction + 40 * error);
            Assert.InRange(b.Viscosity, a.Viscosity * (1 - 1.5 * error), a.Viscosity * (1 + 1.5 * error));
        }

        // Height 100, smooth plates; the load on top follows curve 1.
        private static Model Cylinder(Material material, double confinement, double load)
        {
            var m = new Model
            {
                ProblemType = ProblemTypes.Axisymmetric, ProjectMaterial = material, MeshSize = 60, QuadraticElements = true, Contours = new[] { new[] { (0.0, 0.0), (50, 0), (50, 100), (0, 100) } },
                Conditions = new[]
                {
                    new Condition(ConditionKind.Support, 0, 0, 1, 0, 1), new Condition(ConditionKind.Pressure, 0, 1, 1, confinement, 0),
                    new Condition(ConditionKind.Pressure, 0, 2, 1, load, 0) { Curve = 1 }
                }
            };
            if (confinement > 0 && load > 0) m.Conditions = m.Conditions.Append(new Condition(ConditionKind.Force, 0, 2, 1, 0, -confinement * Math.PI * 2500)).ToArray();
            MeshGenerator.Generate(m);
            return m;
        }

        private static double Shortening(TimeStep s) => -s.Deformations.Where((_, i) => i % 2 == 1).MaxBy(Math.Abs) / 100;
    }
}
