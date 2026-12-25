using System;
using System.IO;
using System.Linq;
using FEMaster.Core;
using Xunit;

namespace FEMaster.Tests
{
    // Materials that yield. Every problem is solved with both kinds of element.
    public class PlasticityTests
    {
        private static (double, double)[] Rect(double x0, double y0, double x1, double y1) => new[] { (x0, y0), (x1, y0), (x1, y1), (x0, y1) };

        private static Condition Fix(int edge, double x, double y, int count = 1) => new Condition(ConditionKind.Support, 0, edge, count, x, y);

        private static Condition Press(int edge, double p, int count = 1) => new Condition(ConditionKind.Pressure, 0, edge, count, p, 0);

        private static Model Solve(Model m, bool sixNodes)
        {
            m.QuadraticElements = sixNodes;
            MeshGenerator.Generate(m);
            m.Analyse();
            return m;
        }

        // A bar 4 x 2 (a solid cylinder if axisymmetric) that is pulled along y.
        private static Model Bar(ProblemTypes type, Plasticity law, double pull) => new Model
        {
            ProblemType = type, YoungModulus = 1000, PoissonRatio = 0.3, Plasticity = law, MeshSize = 1, Contours = new[] { Rect(0, 0, 2, 4) },
            Conditions = new[] { Fix(0, 0, 1), Fix(3, 1, 0), Press(2, -pull) }
        };

        [Theory]
        [InlineData(ProblemTypes.PlaneStress, false)]
        [InlineData(ProblemTypes.PlaneStress, true)]
        [InlineData(ProblemTypes.Axisymmetric, false)]
        [InlineData(ProblemTypes.Axisymmetric, true)]
        public void BarStretchesByTheHardeningAndKeepsThePlasticPart(ProblemTypes type, bool sixNodes)
        {
            var m = Bar(type, new Plasticity(10, 100), 12);
            (m.AnalysisTime, m.LoadDuration) = (2, 1);
            Solve(m, sixNodes);
            Assert.Null(m.Failure);
            double plastic = (12 - 10) / 100.0;
            int top = Enumerable.Range(0, m.NodesNo).First(i => m.Nodes[i].Y == 4 && m.Nodes[i].X == 2);
            for (int i = 0; i < m.ElementsNo; i++)
            {
                Assert.Equal(12, m.GetElementValue(ResultType.SigmaY, i), 6);
                Assert.Equal(12, m.GetElementValue(ResultType.VonMises, i), 6);
                Assert.Equal(plastic, m.GetElementValue(ResultType.PlasticStrain, i), 8);
                Assert.Equal(12 / 1000.0 + plastic, m.GetElementValue(ResultType.EpsilonY, i), 8);
                Assert.Equal(-0.3 * 12 / 1000 - plastic / 2, m.GetElementValue(ResultType.EpsilonZ, i), 8); // keeps its volume
            }
            Assert.Equal(4 * (0.012 + plastic), m.GetDeformationY(top), 7);

            m.ShowTimeStep(m.TimeSteps.Length - 1);
            Assert.Equal(4 * plastic, m.GetDeformationY(top), 7);
            Assert.Equal(0, m.GetElementValue(ResultType.VonMises, 0), 6);
        }

        // A bar at 60 degrees is like one at the reference temperature with exp(-0.03 x 40) of the strength.
        [Theory]
        [InlineData(ProblemTypes.PlaneStress, false)]
        [InlineData(ProblemTypes.PlaneStress, true)]
        [InlineData(ProblemTypes.PlaneStrain, true)]
        [InlineData(ProblemTypes.Axisymmetric, false)]
        [InlineData(ProblemTypes.Axisymmetric, true)]
        public void HeatTakesStrengthAway(ProblemTypes type, bool sixNodes)
        {
            double left = Math.Exp(-0.03 * 40);
            foreach (var (warm, cold) in new[]
            {
                (new Plasticity(40, 400, Softening: 0.03), new Plasticity(40 * left, 400 * left)),
                (new Plasticity(0, 0, 12, 25, Viscosity: 50, Softening: 0.03), new Plasticity(0, 0, 12 * left, 25, Viscosity: 50))
            })
            {
                var bars = new[] { warm, cold }.Select(law =>
                {
                    var m = Bar(type, law, -16);
                    (m.AnalysisTime, m.InitialTemperature, m.Thermal) = (1, 60, new Thermal(1, 0, 0, 0, 0, 20));
                    return Solve(m, sixNodes);
                }).ToArray();
                Assert.True(bars[0].GetElementValue(ResultType.PlasticStrain, 0) > 1e-4);
                for (int i = 0; i < bars[0].ElementsNo; i++)
                    Assert.Equal(bars[1].GetElementValue(ResultType.PlasticStrain, i), bars[0].GetElementValue(ResultType.PlasticStrain, i), 9);
                Assert.Equal(bars[1].TimeSteps[^1].LargestDisplacement, bars[0].TimeSteps[^1].LargestDisplacement, 9);

                // saved, and nothing is lost at the reference temperature
                var text = new StringWriter();
                bars[0].Write(text);
                Assert.Equal(warm, Model.Load(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(text.ToString()))).Plasticity);
            }
        }

        // The part that creeps comes back after unloading, the plastic one stays.
        [Theory]
        [InlineData(ProblemTypes.PlaneStress, false)]
        [InlineData(ProblemTypes.PlaneStress, true)]
        [InlineData(ProblemTypes.Axisymmetric, false)]
        [InlineData(ProblemTypes.Axisymmetric, true)]
        public void ABarThatCreepsAndYieldsKeepsOnlyThePlasticPart(ProblemTypes type, bool sixNodes)
        {
            const double share = 0.6, time = 0.5, plastic = (12 - 10) / 100.0;
            var m = Bar(type, new Plasticity(10, 100), 12);
            (m.Relaxation, m.AnalysisTime, m.LoadDuration) = (new[] { new PronyTerm(share, time) }, 12, 1);
            Solve(m, sixNodes);
            Assert.Null(m.Failure);
            static double Creep(double t) => t < 0 ? 0 : (1 - share * Math.Exp(-(1 - share) * t / time)) / (1 - share) / 1000;
            foreach (var s in m.TimeSteps)
            {
                double viscous = 12 * (Creep(s.Time) - (s.IsLoaded ? 0 : Creep(s.Time - 1)));
                for (int i = 0; i < m.ElementsNo * 3; i++)
                {
                    Assert.Equal(s.IsLoaded ? 12 : 0, s.CornerStresses[i * 4 + 1], 5);
                    Assert.Equal(plastic, s.CornerPlastic[i], 7);
                    Assert.InRange(s.CornerStrains[i * 4 + 1] - viscous - plastic, -2e-5, 2e-5);
                    Assert.InRange(s.CornerStrains[i * 4 + 3] + 0.3 * viscous + plastic / 2, -2e-5, 2e-5);
                }
            }
            Assert.InRange(m.TimeSteps[^1].CornerStrains[1], plastic, plastic + 1e-5);
        }

        // Perzyna's model: under a constant stress the plastic strain approaches (stress - limit) / hardening as 1 - exp(-hardening t / viscosity),
        // beside the creep; at a constant rate the stress stays viscosity x rate above the limit.
        [Theory]
        [InlineData(ProblemTypes.PlaneStress, false)]
        [InlineData(ProblemTypes.PlaneStress, true)]
        [InlineData(ProblemTypes.Axisymmetric, false)]
        [InlineData(ProblemTypes.Axisymmetric, true)]
        public void PlasticFlowTakesItsTime(ProblemTypes type, bool sixNodes)
        {
            foreach (bool warm in new[] { false, true })
            {
                var m = Bar(type, new Plasticity(10, 100, Viscosity: warm ? 500 : 50), 12);
                (m.Relaxation, m.AnalysisTime, m.LoadDuration) = (new[] { new PronyTerm(0.6, warm ? 5 : 0.5) }, 3, 1);
                if (warm) (m.InitialTemperature, m.Thermal) = (20, new Thermal(0, 0, 0, 2, 20, 0)); // everything ten times faster
                Solve(m, sixNodes);
                Assert.Null(m.Failure);
                static double Creep(double t) => t < 0 ? 0 : (1 - 0.6 * Math.Exp(-0.4 * t / 0.5)) / 0.4 / 1000;
                foreach (var s in m.TimeSteps)
                {
                    double plastic = 0.02 * (1 - Math.Exp(-2 * Math.Min(s.Time, 1))), viscous = 12 * (Creep(s.Time) - (s.IsLoaded ? 0 : Creep(s.Time - 1)));
                    Assert.InRange(s.CornerPlastic[0] - plastic, -4e-4, 4e-4);
                    Assert.InRange(s.CornerStrains[1] - plastic - viscous, -4e-4, 4e-4);
                }
            }

            var pulled = Bar(type, new Plasticity(10, Viscosity: 200), 0);
            pulled.Conditions = new[] { Fix(0, 0, 1), Fix(3, 1, 0), Fix(2, 0, 1) with { MoveY = 0.4, Curve = 1 } };
            (pulled.Curves, pulled.AnalysisTime) = (new[] { new TimeCurve("even", 0, new[] { (0.0, 0.0), (10, 1) }) }, 10);
            Solve(pulled, sixNodes);
            Assert.Equal(10 + 200 * 0.01, pulled.GetElementValue(ResultType.SigmaY, 0), 3);
        }

        // The change of the stress that leads the solver must be the true one, on the cone and beyond its tip.
        [Fact]
        public void TheStiffnessIsTheDerivativeOfTheStress()
        {
            var random = new Random(1);
            int tip = 0, cone = 0;
            foreach (var type in Enum.GetValues<ProblemTypes>())
                foreach (double resistance in new[] { 0, 300, 3000.0 })
                    foreach (var plasticity in new[] { new Plasticity(4, 50), new Plasticity(0, 0, 3, 30, 10), new Plasticity(0, 0, 3, 30) })
                        for (int k = 0; k < 40; k++)
                        {
                            var law = new YieldLaw(new Material(1000, 0.3) { Plasticity = plasticity }, type) with { Left = 0.6, Resistance = resistance };
                            double[] at = Enumerable.Range(0, 4).Select(i => (random.NextDouble() - (k % 2 == 0 ? 0.5 : 0.1)) * 0.03).ToArray(), tangent = new double[16], other = new double[16];
                            double[] Stress(double[] strain, double[] matrix)
                            {
                                double[] stress = new double[4], plastic = new double[5];
                                law.Stress((double[])strain.Clone(), plastic, stress, matrix, new double[16]);
                                return stress;
                            }
                            double[] here = Stress(at, tangent);
                            double x = here[0] - here[1], y = here[1] - here[3];
                            bool isTip = plasticity.Cohesion > 0 && Math.Abs(x) + Math.Abs(y) + Math.Abs(here[2]) < 1e-9;
                            if (isTip) tip++; else cone++;
                            if (isTip && resistance == 0) continue; // 0, but a little is kept on purpose
                            for (int j = 0; j < (type == ProblemTypes.PlaneStress ? 3 : 4); j++)
                            {
                                const double h = 1e-7;
                                double[] up = (double[])at.Clone(), down = (double[])at.Clone();
                                up[j] += h;
                                down[j] -= h;
                                double[] a = Stress(up, other), b = Stress(down, other);
                                for (int i = 0; i < 4; i++) Assert.InRange(tangent[i * 4 + j] - (a[i] - b[i]) / (2 * h), -0.5, 0.5);
                            }
                        }
            Assert.True(tip > 50 && cone > 500, $"{tip} {cone}");
        }

        // Pulled, held and pushed back by a support: compared with one material point followed in very small steps.
        [Theory]
        [InlineData(ProblemTypes.PlaneStress, false)]
        [InlineData(ProblemTypes.PlaneStress, true)]
        [InlineData(ProblemTypes.Axisymmetric, false)]
        [InlineData(ProblemTypes.Axisymmetric, true)]
        public void AMovedBarRelaxesAndYieldsAsAMaterialPoint(ProblemTypes type, bool sixNodes)
        {
            var terms = new[] { new PronyTerm(0.4, 0.3), new PronyTerm(0.3, 3) };
            var way = new TimeCurve("way", 0, new[] { (0.0, 0.0), (1, 1), (2, 1), (4, -1), (6, -1) });
            var m = Bar(type, new Plasticity(10, 100), 0);
            m.Conditions = new[] { Fix(0, 0, 1), Fix(3, 1, 0), Fix(2, 0, 1) with { MoveY = 0.16, Curve = 1 } };
            (m.Relaxation, m.Curves, m.AnalysisTime) = (terms, new[] { way }, 6);
            Solve(m, sixNodes);
            Assert.Null(m.Failure);

            const int small = 20000;
            double plastic = 0, length = 0, before = 0, h = 6.0 / small;
            var memory = new double[2];
            var stress = new double[small + 1];
            var kept = new double[small + 1];
            for (int i = 1; i <= small; i++)
            {
                double left = 0.3, past = 0, strain = 0.04 * way.At(i * h, true);
                for (int k = 0; k < 2; k++) past += memory[k] *= Math.Exp(-h / terms[k].Time);
                left += terms.Sum(t => t.Share);
                double tried = 1000 * (left * (strain - plastic) + past - terms.Sum(t => t.Share) * before), over = Math.Abs(tried) - 10 - 100 * length;
                if (over > 0)
                {
                    plastic += Math.Sign(tried) * over / 1100;
                    length += over / 1100;
                    tried -= Math.Sign(tried) * over * 1000 / 1100;
                }
                for (int k = 0; k < 2; k++) memory[k] += terms[k].Share * (strain - plastic - before);
                (before, stress[i], kept[i]) = (strain - plastic, tried, length);
            }
            foreach (var s in m.TimeSteps)
            {
                int i = (int)Math.Round(s.Time / h);
                Assert.InRange(s.CornerStresses[1] - stress[i], -0.15, 0.15);
                Assert.InRange(s.CornerPlastic[0] - kept[i], -2e-4, 2e-4);
            }
            Assert.True(kept[^1] > 0.05);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void PushedBeyondItsLimitByAMovedSupport(bool sixNodes)
        {
            foreach (var type in Enum.GetValues<ProblemTypes>())
            {
                var m = Bar(type, new Plasticity(10), 0);
                m.Conditions = new[] { Fix(0, 0, 1), Fix(3, 1, 0), Fix(2, 0, 1) with { MoveY = -0.4 } };
                Solve(m, sixNodes);
                Assert.Null(m.Failure);
                double limit = type == ProblemTypes.PlaneStrain ? 2 / Math.Sqrt(3) * 10 : 10;
                for (int i = 0; i < m.ElementsNo; i++) Assert.Equal(-limit, m.GetElementValue(ResultType.SigmaY, i), 3);
            }
        }

        // Expected: 2 / sqrt(3) * yield stress * ln(b / a) for the tube, 2 * yield stress * ln(b / a) for the ball.
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void TubeAndBallBurstAtTheKnownPressure(bool sixNodes)
        {
            var angles = Enumerable.Range(0, 13).Select(i => i / 12.0 * Math.PI / 2).ToArray();
            (double, double) At(double r, double t) => (t > 1.57 ? 0 : r * Math.Cos(t), r * Math.Sin(t));
            var quarter = angles.Select(t => At(2, t)).Concat(Enumerable.Reverse(angles).Select(t => At(1, t))).ToArray();
            double tube = 2 / Math.Sqrt(3) * 10 * Math.Log(2), ball = 20 * Math.Log(2);
            foreach (var (type, shape, limit) in new[] { (ProblemTypes.PlaneStrain, quarter, tube), (ProblemTypes.Axisymmetric, quarter, ball), (ProblemTypes.Axisymmetric, Rect(1, 0, 2, 0.5), tube) })
            {
                Model Under(double p) => Solve(new Model
                {
                    ProblemType = type, YoungModulus = 1000, PoissonRatio = 0.3, Plasticity = new Plasticity(10), MeshSize = 0.2, Contours = new[] { shape },
                    Conditions = shape.Length > 4 ? new[] { Fix(25, 0, 1), Fix(12, 1, 0), Press(13, p, 12) } : new[] { Fix(0, 0, 1), Fix(2, 0, 1), Press(3, p) }
                }, sixNodes);
                Assert.Null(Under(0.97 * limit).Failure);
                Assert.NotNull(Under(1.04 * limit).Failure);
            }
        }

        // Expected: bearing capacity c * Nc of a strip footing, Nc = 5.142 for clay and 14.83 for 20 degrees.
        [Theory]
        [InlineData(0, 0, 51.4, false, 1.05)]
        [InlineData(0, 0, 51.4, true, 1.03)]
        [InlineData(20, 0, 148.3, false, 1.05)]
        [InlineData(20, 0, 148.3, true, 1.03)]
        [InlineData(20, 20, 148.3, true, 1.04)]
        public void FootingFailsAtTheKnownLoad(double friction, double dilation, double limit, bool sixNodes, double error)
        {
            Model Under(double p) => Solve(new Model
            {
                ProblemType = ProblemTypes.PlaneStrain, YoungModulus = 1e4, PoissonRatio = 0.3, Plasticity = new Plasticity(0, 0, 10, friction, dilation),
                MeshSize = 0.15, MeshGrowth = 0.15, Contours = new[] { new[] { (0.0, 0.0), (8, 0), (8, 5), (1, 5), (0, 5) } },
                Conditions = new[] { Fix(0, 1, 1), Fix(1, 1, 0), Fix(4, 1, 0), Press(3, p) }
            }, sixNodes);
            Assert.Null(Under(0.95 * limit).Failure);
            var failed = Under(error * limit);
            Assert.StartsWith("The body fails at 9", failed.Failure);
            Assert.InRange(failed.Reactions.Where((_, i) => i % 2 == 1).Sum() / (error * limit), 0.9, 1); // in balance with what is on it
        }

        // Plate with a hole: the net section carries the yield stress.
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void PlateWithAHoleFailsAtTheNetSection(bool sixNodes)
        {
            var arc = Enumerable.Range(0, 13).Select(i => (12 - i) / 12.0 * Math.PI / 2).Select(t => (t > 1.57 ? 0 : Math.Cos(t), Math.Sin(t)));
            Model Under(double pull) => Solve(new Model
            {
                YoungModulus = 1000, PoissonRatio = 0.3, Plasticity = new Plasticity(10), MeshSize = 0.2, Contours = new[] { arc.Concat(new[] { (6.0, 0.0), (6, 2), (0, 2) }).ToArray() },
                Conditions = new[] { Fix(12, 0, 1), Fix(15, 1, 0), Press(13, -pull) }
            }, sixNodes);
            var m = Under(4.8);
            Assert.Null(m.Failure);
            m.GetCornerValues(ResultType.VonMises, out _, out double largest);
            Assert.InRange(largest, 9.99, 10.0001);
            Assert.NotNull(Under(5.2).Failure);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void AHeldBarYieldsWhenItIsHeated(bool sixNodes)
        {
            var m = Bar(ProblemTypes.PlaneStress, new Plasticity(10), 0);
            m.Thermal = new Thermal(1, 0, 1e-4, 0, 0, 0);
            m.AnalysisTime = 2;
            m.Curves = new[] { new TimeCurve("up and down", 0, new[] { (0.0, 0.0), (1, 1), (2, 0) }) };
            m.Conditions = new[] { Fix(0, 0, 1), Fix(3, 1, 0), Fix(2, 0, 1) }
                .Concat(Enumerable.Range(0, 4).Select(i => new Condition(ConditionKind.Temperature, 0, i, 1, 150, 0) { Curve = 1 })).ToArray();
            Solve(m, sixNodes);
            Assert.Null(m.Failure);
            int hot = Array.FindIndex(m.TimeSteps, s => s.Time == 1);
            m.ShowTimeStep(hot);
            Assert.Equal(-10, m.GetElementValue(ResultType.SigmaY, 0), 5); // elastic: -15
            m.ShowTimeStep(m.TimeSteps.Length - 1);
            Assert.Equal(5, m.GetElementValue(ResultType.SigmaY, 0), 5);
        }

        // Far below its limit such a material must do what an elastic one does, next to anything else in the program.
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void StrongMaterialsStayElasticBesideAllOtherFeatures(bool sixNodes)
        {
            var warm = new Thermal(1, 0.1, 1e-4, 5, 100, 0);
            foreach (var type in Enum.GetValues<ProblemTypes>())
            {
                Model Make(Plasticity law) => Solve(new Model
                {
                    ProblemType = type, YoungModulus = 5000, PoissonRatio = 0.3, MeshSize = 1, Contours = new[] { Rect(0, 0, 20, 12), Rect(4, 8, 7, 11), new[] { (0.0, 12.0), (3, 12), (3, 13), (0, 13) } },
                    Relaxation = new[] { new PronyTerm(0.5, 1) }, AnalysisTime = 4, LoadDuration = 2, Gravity = 10, Density = 0.01,
                    Layers = new[] { new Layer(6, 500, 0.35) { Plasticity = law, Bond = 50, Relaxation = new[] { new PronyTerm(0.4, 0.3), new PronyTerm(0.3, 5) }, Thermal = warm } },
                    Regions = new[] { new Region(1, 9000, 0.2) { Plasticity = law, Density = 0.02, Relaxation = new[] { new PronyTerm(0.7, 2) }, Thermal = warm }, new Region(2, 9000, 0.2) { Plasticity = law, Thermal = warm } },
                    Conditions = new[] { new Condition(ConditionKind.Infinite, 0, 0, 1, 0, 0), Fix(1, 1, 0), Fix(3, 1, 0), new Condition(ConditionKind.Pressure, 2, 2, 1, 3, 0), new Condition(ConditionKind.Temperature, 0, 1, 1, 20, 1) },
                    Thermal = warm
                }, sixNodes);
                Model elastic = Make(default), strong = Make(new Plasticity(1e6));
                Assert.Equal(elastic.TimeSteps.Length, strong.TimeSteps.Length);
                foreach (var (a, b) in elastic.TimeSteps.Zip(strong.TimeSteps))
                {
                    // the elements themselves differ a little where neighbours share their change of volume
                    double size = elastic.TimeSteps.Max(s => s.LargestDisplacement), stress = elastic.CornerStresses.Max(Math.Abs);
                    double error = type == ProblemTypes.PlaneStress || (sixNodes && type == ProblemTypes.PlaneStrain) ? 1e-6 : 0.04;
                    for (int i = 0; i < a.Deformations.Length; i++) Assert.InRange(b.Deformations[i] - a.Deformations[i], -error * size, error * size);
                    if (error < 0.01)
                        for (int i = 0; i < a.CornerStresses.Length; i++) Assert.InRange(b.CornerStresses[i] - a.CornerStresses[i], -error * stress, error * stress);
                    Assert.All(b.CornerPlastic, p => Assert.Equal(0, p));
                }
            }
        }

        [Fact]
        public void AsphaltThatCreepsLeavesARutInSoilThatYields()
        {
            foreach (bool sixNodes in new[] { false, true })
            {
                var m = new Model();
                new Pavement(new[] { new PavementLayer(100, new Material(3000, 0.35) { Relaxation = new[] { new PronyTerm(0.6, 0.1) } }),
                    new PavementLayer(0, new Material(50, 0.4) { Plasticity = new Plasticity(0, 0, 0.03, 10) }) }, 0.7, 150).ApplyTo(m);
                (m.AnalysisTime, m.LoadDuration) = (2, 0.5);
                Solve(m, sixNodes);
                Assert.Null(m.Failure);
                int middle = Enumerable.Range(0, m.NodesNo).Where(i => m.Nodes[i].X < 1e-6).MaxBy(i => m.Nodes[i].Y);
                double loaded = m.GetDeformationY(middle);
                m.ShowTimeStep(m.TimeSteps.Length - 1);
                Assert.InRange(m.GetDeformationY(middle) / loaded, 0.02, 0.9);
                Assert.True(m.CornerPlastic.Max() > 1e-4);
            }
        }

        // A rut that grows with every wheel needs both: what only creeps comes back, what only yields stops after the first wheel.
        [Fact]
        public void ARutGrowsWithEveryWheelIfAsphaltCreepsAndYields()
        {
            double[] Left(bool creeps, bool yields)
            {
                var m = new Model();
                var asphalt = new Material(3000, 0.35)
                {
                    Relaxation = creeps ? new[] { new PronyTerm(0.4, 0.02), new PronyTerm(0.3, 0.3), new PronyTerm(0.2, 3) } : Array.Empty<PronyTerm>(),
                    Plasticity = yields ? new Plasticity(0, 0, 0.25, 30) : default
                };
                new Pavement(new[] { new PavementLayer(120, asphalt), new PavementLayer(300, new Material(300, 0.35)), new PavementLayer(0, new Material(60, 0.4)) }, 0.7, 150).ApplyTo(m);
                m.Curves = new[] { new TimeCurve("wheel", 1, new[] { (0.0, 0.0), (0.05, 1), (0.1, 0), (1, 0) }) };
                m.Conditions = m.Conditions.Select(c => c.Kind == ConditionKind.Pressure ? c with { Curve = 1 } : c).ToArray();
                m.AnalysisTime = 5;
                Solve(m, false);
                Assert.Null(m.Failure);
                int middle = Enumerable.Range(0, m.NodesNo).Where(i => m.Nodes[i].X < 1e-6).MaxBy(i => m.Nodes[i].Y);
                return Enumerable.Range(1, 5).Select(t => -m.TimeSteps.MinBy(s => Math.Abs(s.Time - t)).Deformations[middle * 2 + 1]).ToArray();
            }
            double[] creeping = Left(true, false), yielding = Left(false, true), both = Left(true, true);
            Assert.InRange(yielding[4] / yielding[0], 1, 1.05);
            Assert.True(both[4] > 2 * both[0] && both[4] > 4 * creeping[4]);
            for (int i = 1; i < 5; i++) Assert.True(both[i] - both[i - 1] > 2 * (creeping[i] - creeping[i - 1]));
        }

        // A piston pushed into five layers of soil in a steel mould. The soil has no dilation, so it slips from one state into another on the way.
        [Fact]
        public void CbrTestRunsToTheEndAndIsInBalance()
        {
            var m = Model.Load(File.OpenRead(Path.Combine(AppContext.BaseDirectory, "Samples", "cbr.fem")), e => throw e);
            m.Layers = m.Layers.Select(l => l with { MeshSize = l.MeshSize * 2 }).ToArray();
            m.MeshSize *= 2;
            Solve(m, false);
            Assert.Null(m.Failure);

            double Force(TimeStep s, double y) => Enumerable.Range(0, m.NodesNo).Where(i => Math.Abs(m.Nodes[i].Y - y) < 1e-6).Sum(i => s.Reactions[i * 2 + 1]);
            double At(double depth) => -Force(m.TimeSteps.MinBy(s => Math.Abs(s.Time - depth / 1.27 * 60)), 160);
            Assert.InRange(At(2.5) / 13200, 0.22, 0.26);
            Assert.InRange(At(5) / 20000, 0.25, 0.30);
            double steel = 7.85e-9 * Math.PI * (85 * 85 * 10 + (85 * 85 - 75 * 75) * 150 + 25 * 25 * 40), soil = 2e-9 * Math.PI * 75 * 75 * 120;
            foreach (var s in m.TimeSteps) Assert.Equal((steel + soil) * 9810 + 4.5 * 9.81, Force(s, -10) + Force(s, 160), 1);
            Assert.Contains("Force of the support that moves by (0, -7.5), outline 3, edge 3:", m.Report());
        }

        // What stays after each round of the pulses: asphalt gives way a little every time, less and less; steel only the first time.
        [Theory]
        [InlineData("pulse-truck", 3, true)]
        [InlineData("pulse-flow-number", 20, true)]
        [InlineData("pulse-press", 2, false)]
        public void PulseExamplesLeaveTheirMark(string name, int rounds, bool grows)
        {
            var m = Model.Load(File.OpenRead(Path.Combine(AppContext.BaseDirectory, "Samples", name + ".fem")), e => throw e);
            m.Analyse();
            Assert.Null(m.Failure);
            double period = m.Curves[0].Period;
            int node = Enumerable.Range(0, m.NodesNo).MaxBy(i => grows ? m.Nodes[i].Y - m.Nodes[i].X * 1e-3 : m.Nodes[i].X);
            var left = Enumerable.Range(1, rounds).Select(r => Math.Abs(m.TimeSteps.MinBy(s => Math.Abs(s.Time - r * period)).Deformations[2 * node + (grows ? 1 : 0)])).ToArray();
            Assert.True(left[0] > 1e-3);
            for (int r = 1; r < rounds; r++) Assert.True(grows ? left[r] > left[r - 1] : Math.Abs(left[r] / left[r - 1] - 1) < 0.01);
            for (int r = 2; r < rounds; r++) Assert.True(left[r] - left[r - 1] < left[r - 1] - left[r - 2]);
        }

        [Fact]
        public void WeightComesBeforeTheLoad()
        {
            foreach (bool sixNodes in new[] { false, true })
            {
                // sand carries a load only because its own weight presses it together
                Model Under(double p, double gravity) => Solve(new Model
                {
                    ProblemType = ProblemTypes.PlaneStrain, YoungModulus = 1e4, PoissonRatio = 0.3, Plasticity = new Plasticity(0, 0, 0.5, 30), Density = 2, Gravity = gravity,
                    MeshSize = 0.5, Contours = new[] { new[] { (0.0, 0.0), (8, 0), (8, 5), (1, 5), (0, 5) } }, Conditions = new[] { Fix(0, 1, 1), Fix(1, 1, 0), Fix(4, 1, 0), Press(3, p) }
                }, sixNodes);
                Assert.Null(Under(60, 10).Failure);
                Assert.NotNull(Under(60, 0).Failure);
            }
        }

        [Fact]
        public void YieldingIsSavedAndReported()
        {
            var m = Bar(ProblemTypes.PlaneStress, new Plasticity(10.5, 100), 20);
            m.Layers = new[] { new Layer(2, 2000, 0.2) { Plasticity = new Plasticity(0, 0, 9, 30, 5, 7.5) } };
            var text = new StringWriter();
            m.Write(text);
            var read = Model.Load(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(text.ToString())), e => throw e);
            Assert.Equal(m.Materials.Select(x => x.Plasticity), read.Materials.Select(x => x.Plasticity));

            Assert.Throws<InvalidOperationException>(() => Solve(read, false)); // no time to flow
            read.Layers = new[] { new Layer(2, 2000, 0.2) { Plasticity = new Plasticity(0, 0, 9, 30, 5) } };
            Solve(read, false);
            Assert.StartsWith("The body fails at ", read.Failure);
            string report = read.Report();
            Assert.Contains(read.Failure, report);
            Assert.Contains("friction angle 30", report);
            Assert.Contains("plastic", report);
            read.ClearResults();
            Assert.Null(read.Failure);
            Assert.Null(read.CornerPlastic);
        }

        [Fact]
        public void ImpossibleDataIsRefused()
        {
            void Refused(Action<Model> change)
            {
                var m = Bar(ProblemTypes.Axisymmetric, new Plasticity(10), 1);
                change(m);
                Assert.Throws<InvalidOperationException>(() => Solve(m, false));
            }
            Refused(m => m.Plasticity = new Plasticity(-1));
            Refused(m => m.Plasticity = new Plasticity(double.NaN));
            Refused(m => m.Plasticity = new Plasticity(10, 0, 5));
            Refused(m => m.Plasticity = new Plasticity(0, 5));
            Refused(m => m.Plasticity = new Plasticity(0, 0, 5, 20, 30));
            Refused(m => m.Plasticity = new Plasticity(0, 0, 5, 90));
            Refused(m => m.Plasticity = new Plasticity(10, Viscosity: -1));
            Refused(m => m.Plasticity = new Plasticity(0, Viscosity: 1));
            Refused(m => m.WheelSpacing = 1);
            Refused(m => (m.ProblemType, m.Plasticity) = (ProblemTypes.PlaneStress, new Plasticity(0, 0, 0, 30)));
        }
    }
}
