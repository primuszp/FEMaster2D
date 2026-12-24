using System;
using System.IO;
using System.Linq;
using FEMaster.Core;
using Xunit;

namespace FEMaster.Tests
{
    // Borders that open, and slip with friction.
    public class ContactTests
    {
        private static (double, double)[] Rect(double x0, double y0, double x1, double y1) => new[] { (x0, y0), (x1, y0), (x1, y1), (x0, y1) };

        private static Condition On(ConditionKind kind, int outline, int edge, double x, double y = 0) => new Condition(kind, outline, edge, 1, x, y);

        private static Model Solve(Model m, bool sixNodes)
        {
            m.QuadraticElements = sixNodes;
            MeshGenerator.Generate(m);
            m.Analyse();
            return m;
        }

        // A bar pressed on a stiff base and pulled at its end slips over the length force / (friction * pressure).
        // When it is let go, friction holds half of the stretch.
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void PulledBarSlipsAsFarAsFrictionLetsIt(bool sixNodes)
        {
            const double E = 1000, thickness = 0.5, friction = 0.4, force = 4;
            var m = Solve(new Model
            {
                YoungModulus = 1e6, MeshSize = 0.5, AnalysisTime = 2, Contours = new[] { Rect(0, -1, 20, 0), Rect(0, 0, 20, thickness) },
                Regions = new[] { new Region(1, E, 0, 0.25) { Friction = friction } },
                Curves = new[] { new TimeCurve("pull", 0, new[] { (0.0, 0.0), (1, 1), (2, 0) }) },
                Conditions = new[] { On(ConditionKind.Support, 0, 0, 1, 1), On(ConditionKind.Pressure, 1, 2, 1), On(ConditionKind.Force, 1, 1, force) with { Curve = 1 } }
            }, sixNodes);
            Assert.Null(m.Failure);
            int end = Enumerable.Range(0, m.NodesNo).First(i => m.Nodes[i].X == 20 && m.Nodes[i].Y == thickness);
            double full = force * force / (2 * E * thickness * friction);
            Assert.InRange(m.TimeSteps.MinBy(s => Math.Abs(s.Time - 1)).Deformations[end * 2] / full, 0.96, 1.02);
            Assert.InRange(m.TimeSteps[^1].Deformations[end * 2] / full, 0.46, 0.52);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void PartsComeLooseAtTheKnownLoad(bool sixNodes)
        {
            Model Block(double up, double push) => Solve(new Model
            {
                YoungModulus = 1e5, PoissonRatio = 0.2, MeshSize = 0.5, Gravity = 10, Contours = new[] { Rect(-2, -1, 4, 0), Rect(0, 0, 2, 1) },
                Regions = new[] { new Region(1, 1e5, 0.2) { Friction = 0.3, Density = 1 } },
                Conditions = new[] { On(ConditionKind.Support, 0, 0, 1, 1), On(ConditionKind.Force, 1, 2, push, up) }
            }, sixNodes);
            Assert.Null(Block(19, 0).Failure); // weighs 20
            Assert.StartsWith("The body fails, or a part of it comes loose, at 95.", Block(21, 0).Failure.Replace("95,", "95."));
            Assert.Null(Block(0, 5.8).Failure); // friction holds 6
            Assert.NotNull(Block(0, 6.2).Failure);

            Model Shaft(double pull) => Solve(new Model
            {
                ProblemType = ProblemTypes.Axisymmetric, YoungModulus = 1000, MeshSize = 0.25, AnalysisTime = 1, Contours = new[] { Rect(0, 0, 1, 4), Rect(1, 0, 2, 4) },
                Regions = new[] { new Region(1, 1000, 0) { Friction = 0.2 } }, Curves = new[] { new TimeCurve("pull", 0, new[] { (0.0, 0.0), (1, 1) }) },
                Conditions = new[] { On(ConditionKind.Pressure, 1, 1, 1), On(ConditionKind.Support, 1, 2, 0, 1), On(ConditionKind.Force, 0, 2, 0, pull) with { Curve = 1 } }
            }, sixNodes);
            double limit = 0.2 * 2 * Math.PI * 4;
            Assert.Null(Shaft(0.97 * limit).Failure);
            Assert.NotNull(Shaft(1.03 * limit).Failure);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void SmoothBordersSlideWhilePressedAndOpenWhenPulled(bool sixNodes)
        {
            foreach (var type in Enum.GetValues<ProblemTypes>())
            {
                Model Pressed(double? bond, double? friction, double pressure) => Solve(new Model
                {
                    ProblemType = type, YoungModulus = 1000, PoissonRatio = 0.3, MeshSize = 0.5, Contours = new[] { Rect(0, 0, 4, 2), Rect(0, 2, 4, 4) },
                    Regions = new[] { new Region(1, 3000, 0.2) { Bond = bond, Friction = friction } },
                    Conditions = new[] { On(ConditionKind.Support, 0, 0, 0, 1), On(ConditionKind.Support, 0, 3, 1), On(ConditionKind.Support, 1, 3, 1),
                        On(ConditionKind.Support, 1, 2, 0, 1) with { MoveY = -pressure } }
                }, sixNodes);
                Model a = Pressed(0, null, 0.01), b = Pressed(null, 0, 0.01), open = Pressed(null, 0, -0.01);
                for (int i = 0; i < a.Deformations.Length; i++) Assert.InRange(a.Deformations[i] - b.Deformations[i], -1e-4, 1e-4);
                Assert.Null(open.Failure);
                Assert.All(open.CornerStresses, s => Assert.InRange(s, -1e-6, 1e-6));
                Assert.Equal(0.01, Enumerable.Range(0, open.NodesNo).Max(i => open.SlipAt(i) ?? 0), 6);
            }
        }

        [Fact]
        public void ContactWorksOnInfiniteGroundAndIsSaved()
        {
            foreach (bool sixNodes in new[] { false, true })
            {
                var m = new Model();
                new Pavement(new[] { new PavementLayer(100, new Material(3000, 0.35) { Relaxation = new[] { new PronyTerm(0.5, 1) } }),
                    new PavementLayer(0, new Material(50, 0.4) { Friction = 0.5 }) }, 0.7, 150).ApplyTo(m);
                (m.AnalysisTime, m.LoadDuration) = (1, 1);
                Solve(m, sixNodes);
                Assert.Null(m.Failure);

                var text = new StringWriter();
                m.Write(text);
                var read = Model.Load(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(text.ToString())), e => throw e);
                Assert.Equal(0.5, read.Layers.Single().Friction);
                Assert.Contains("Friction at y = -100: ", m.Report());
                double contact = m.TimeSteps[0].LargestDisplacement;

                // between full and no bond
                double With(double? bond)
                {
                    m.Layers = m.Layers.Select(l => l with { Friction = null, Bond = bond }).ToArray();
                    m.Analyse();
                    return m.TimeSteps[0].LargestDisplacement;
                }
                Assert.InRange(contact, With(null), With(0) * 1.02);
            }
        }

        [Fact]
        public void ImpossibleContactIsRefused()
        {
            void Refused(Action<Model> change)
            {
                var m = new Model { YoungModulus = 1, MeshSize = 1, Contours = new[] { Rect(0, 0, 4, 4) }, Layers = new[] { new Layer(2, 1, 0) { Friction = 0.5 } }, Conditions = new[] { On(ConditionKind.Support, 0, 0, 1, 1) } };
                change(m);
                Assert.Throws<InvalidOperationException>(() => Solve(m, false));
            }
            Refused(m => m.Layers = new[] { m.Layers[0] with { Friction = -0.1 } });
            Refused(m => m.Layers = new[] { m.Layers[0] with { Friction = double.NaN } });
            Refused(m => m.Layers = new[] { m.Layers[0] with { Bond = 1 } });
            Refused(m => (m.ProblemType, m.WheelSpacing) = (ProblemTypes.Axisymmetric, 1));
        }
    }
}
