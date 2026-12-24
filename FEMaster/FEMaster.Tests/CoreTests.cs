using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using FEMaster.Core;
using Xunit;

namespace FEMaster.Tests
{
    public class CoreTests
    {
        internal static (double, double)[] Rect(double x0, double y0, double x1, double y1)
            => new[] { (x0, y0), (x1, y0), (x1, y1), (x0, y1) };

        internal static (double, double)[] Circle(double x, double y, double r, int n = 32)
            => Enumerable.Range(0, n).Select(i => (x + r * Math.Cos(i * 2 * Math.PI / n), y + r * Math.Sin(i * 2 * Math.PI / n))).ToArray();

        internal static Model Meshed(double size, params (double, double)[][] contours)
        {
            var m = new Model { Contours = contours, MeshSize = size };
            MeshGenerator.Generate(m);
            return m;
        }

        private static List<int> NodesWhere(Model m, Func<Node, bool> match)
            => Enumerable.Range(0, m.NodesNo).Where(i => match(m.Nodes[i])).ToList();

        private static Model Sample(string name)
            => Model.Load(File.OpenRead(Path.Combine(AppContext.BaseDirectory, "Samples", name + ".fem")), e => throw e);

        private static double Area(Model m)
            => m.Elements.Sum(e => CsTriangle.SignedDoubleArea(m.Nodes[e.Node1 - 1], m.Nodes[e.Node2 - 1], m.Nodes[e.Node3 - 1])) / 2;

        // Largest displacement computed by the previous PCG solver.
        [Theory]
        [InlineData("coarse", 1.8643115912)]
        [InlineData("smallrect", 5216.9523569668)]
        [InlineData("btfemexample", 0.4954924282)]
        [InlineData("rect", 0.0123258624014)]
        [InlineData("plhole", 1.5972660366)]
        [InlineData("notchedspecimen", 1.8922995128)]
        public void SamplesGiveTheSameResultAsBefore(string name, double expected)
        {
            var m = Sample(name);
            m.Analyse();
            Assert.Equal(1, m.Deformations.Max(Math.Abs) / expected, 8);

            // equilibrium: the reactions balance the loads
            double scale = m.PointLoads.Sum(l => Math.Abs(l.Fx) + Math.Abs(l.Fy));
            Assert.Equal(0, (m.Reactions.Where((_, i) => i % 2 == 0).Sum() + m.PointLoads.Sum(l => l.Fx)) / scale, 7);
            Assert.Equal(0, (m.Reactions.Where((_, i) => i % 2 == 1).Sum() + m.PointLoads.Sum(l => l.Fy)) / scale, 7);
        }

        [Theory]
        [InlineData(ProblemTypes.PlaneStress)]
        [InlineData(ProblemTypes.PlaneStrain)]
        public void UniformTensionIsExact(ProblemTypes type)
        {
            const double e = 1000, nu = 0.3, sigma = 7;
            var m = Meshed(0.7, Rect(0, 0, 4, 2));
            m.YoungModulus = e; m.PoissonRatio = nu; m.Thickness = 0.5; m.ProblemType = type;
            m.SetSupport(NodesWhere(m, n => n.X == 0), true, false);
            m.SetSupport(NodesWhere(m, n => n.X == 0 && n.Y == 0), true, true);
            m.DistributeLoad(NodesWhere(m, n => n.X == 4), sigma * 2 * 0.5, 0);
            m.Analyse();

            double sz = type == ProblemTypes.PlaneStrain ? nu * sigma : 0;
            Assert.Equal(sz, m.GetElementValue(ResultType.SigmaZ, 0), 9);
            Assert.Equal((sz - nu * sigma) / e, m.GetElementValue(ResultType.EpsilonZ, 0), 12);
            for (int i = 0; i < m.ElementsNo; i++)
            {
                Assert.Equal(sigma, m.GetElementValue(ResultType.SigmaX, i), 9);
                Assert.Equal(0, m.GetElementValue(ResultType.SigmaY, i), 9);
                Assert.Equal((sigma - nu * sz) / e, m.GetElementValue(ResultType.EpsilonX, i), 12);
                Assert.Equal(Math.Sqrt(sigma * sigma - sigma * sz + sz * sz), m.GetElementValue(ResultType.VonMises, i), 9);
            }
        }

        // Condition on edge i of the first outline
        private static Condition On(int edge, ConditionKind kind, double x, double y = 0) => new Condition(kind, 0, edge, 1, x, y);

        private static Model Ring(double size, double r0, double r1, double height, params Condition[] conditions)
        {
            var m = Meshed(size, Rect(r0, 0, r1, height));
            m.ProblemType = ProblemTypes.Axisymmetric;
            m.Conditions = conditions;
            return m;
        }

        [Theory]
        [InlineData(0)] // solid shaft, touches the axis
        [InlineData(3)] // tube
        public void AxialTensionOfARoundBarIsExact(double r0)
        {
            const double sigma = 7, height = 8;
            double force = sigma * Math.PI * (25 - r0 * r0);
            var m = Ring(0.9, r0, 5, height, On(0, ConditionKind.Support, 0, 1), On(2, ConditionKind.Force, 0, force));
            m.Analyse();
            for (int i = 0; i < m.ElementsNo; i++)
            {
                Assert.Equal(sigma, m.GetElementValue(ResultType.SigmaY, i), 8);
                Assert.Equal(0, m.GetElementValue(ResultType.SigmaX, i), 8);
                Assert.Equal(0, m.GetElementValue(ResultType.SigmaZ, i), 8);
            }
            for (int i = 0; i < m.NodesNo; i++)
            {
                Assert.Equal(sigma / m.YoungModulus * m.Nodes[i].Y, m.GetDeformationY(i), 10);
                Assert.Equal(-0.3 * sigma / m.YoungModulus * m.Nodes[i].X, m.GetDeformationX(i), 10);
            }
            Assert.Equal(-force, m.Reactions.Where((_, i) => i % 2 == 1).Sum(), 6);
        }

        private static Model Refined(Model m)
        {
            var refined = m.Snapshot();
            MeshRefiner.Refine(refined);
            return refined;
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void SparseSolverSolvesWhatItsPartsAddUpTo(bool symmetric)
        {
            // squares of a grid, with one unknown left out and one more that belongs to nothing else
            const int wide = 40, count = wide * wide + 1;
            var random = new Random(1);
            var parts = new List<int[]> { new[] { count - 1 } };
            var matrices = new List<double[]> { new[] { 3.0 } };
            for (int i = 0; i < wide * (wide - 1); i++)
            {
                if (i % wide == wide - 1) continue;
                parts.Add(new[] { i, i + 1, i + wide, i + wide + 1 });
                var m = Enumerable.Range(0, 16).Select(_ => random.NextDouble() - 0.5).ToArray();
                for (int r = 0; r < 4; r++)
                {
                    m[r * 5] = 3;
                    for (int c = 0; c < r && symmetric; c++) m[r * 4 + c] = m[c * 4 + r];
                }
                matrices.Add(m);
            }
            var scale = parts.Select(_ => 1 + random.NextDouble()).ToArray();
            var order = Enumerable.Range(0, count).Where(i => i != 7).OrderBy(_ => random.Next()).ToArray();
            var right = Enumerable.Range(0, count).Select(_ => random.NextDouble()).ToArray();
            var system = new SparseSolver(order, parts);

            double[] x = system.Factor(matrices, scale, symmetric)(right);

            var product = new double[count];
            for (int p = 0; p < parts.Count; p++)
                for (int r = 0; r < parts[p].Length; r++)
                    for (int c = 0; c < parts[p].Length; c++)
                        product[parts[p][r]] += scale[p] * matrices[p][r * parts[p].Length + c] * x[parts[p][c]];
            Assert.Equal(0, x[7]);
            foreach (int i in order) Assert.Equal(right[i], product[i], 10);

            matrices[0] = new[] { 0.0 };
            Assert.Null(system.Factor(matrices, scale, symmetric));
        }

        [Fact]
        public void ExternalPressureOnASolidCylinderIsExact()
        {
            var m = Ring(0.9, 0, 5, 4, On(0, ConditionKind.Support, 0, 1), On(1, ConditionKind.Pressure, 10));
            m.Analyse();
            for (int i = 0; i < m.ElementsNo; i++)
            {
                Assert.Equal(-10, m.GetElementValue(ResultType.SigmaX, i), 8);
                Assert.Equal(-10, m.GetElementValue(ResultType.SigmaZ, i), 8);
            }
        }

        [Fact]
        public void ThickTubeUnderPressureConvergesToLame()
        {
            const double p = 100, a = 10, b = 20, nu = 0.3;
            double Error(double size)
            {
                // long tube: both ends kept plane
                var m = Ring(size, a, b, 4, On(0, ConditionKind.Support, 0, 1), On(2, ConditionKind.Support, 0, 1), On(3, ConditionKind.Pressure, p));
                m.Analyse();
                double k = p * a * a / (b * b - a * a);
                double exact = (1 + nu) / m.YoungModulus * k * ((1 - 2 * nu) * a + b * b / a);
                return Math.Abs(NodesWhere(m, n => n.X == a).Average(i => m.GetDeformationX(i)) / exact - 1);
            }
            double coarse = Error(2), fine = Error(0.5);
            Assert.True(coarse < 0.02, $"{coarse}");
            Assert.True(fine < coarse / 6, $"{coarse} -> {fine}");
        }

        [Fact]
        public void AxisymmetricModelMustBeRightOfTheAxis()
        {
            var m = Ring(1, -1, 5, 4, On(0, ConditionKind.Support, 1, 1));
            Assert.Throws<InvalidOperationException>(() => m.Analyse());
        }

        [Fact]
        public void EdgeConditionsSurviveRemeshingRefiningAndSaving()
        {
            var m = Meshed(2, Rect(0, 0, 10, 10), Circle(5, 5, 2));
            m.Conditions = new[]
            {
                On(3, ConditionKind.Support, 1, 1), On(1, ConditionKind.Force, 30, -100),
                new Condition(ConditionKind.Pressure, 1, 0, 32, 5, 0), new Condition(ConditionKind.Force, 0, 2, 0, 0, 7)
            };
            void Check(Model model)
            {
                model.Analyse();
                Assert.Equal(-30, model.Reactions.Where((_, i) => i % 2 == 0).Sum(), 6); // pressure in a hole balances itself
                Assert.Equal(93, model.Reactions.Where((_, i) => i % 2 == 1).Sum(), 6);
                Assert.All(NodesWhere(model, n => n.X == 0), i => Assert.Equal(0, model.GetDeformationX(i)));
            }
            Check(m);
            Check(Refined(m));

            var text = new StringWriter();
            m.Write(text);
            var copy = Model.Load(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(text.ToString())), e => throw e);
            Assert.Equal(m.Conditions, copy.Conditions);

            m.MeshSize = 0.7;
            MeshGenerator.Generate(m);
            Check(m);

            // a node pulled off a loaded edge must not lose its load silently
            m.MoveNodes(NodesWhere(m, n => n.X == 10 && n.Y > 3 && n.Y < 7), 0.01, 0);
            Assert.Throws<InvalidOperationException>(() => m.Analyse());
        }

        [Fact]
        public void RemovingAnOutlineKeepsTheConditionsOfTheOthers()
        {
            var editor = new ModelEditor();
            var m = Meshed(2, Circle(3, 3, 1), Rect(0, 0, 10, 10));
            m.Conditions = new[] { new Condition(ConditionKind.Pressure, 0, 0, 32, 5, 0), new Condition(ConditionKind.Support, 1, 0, 1, 1, 1) };
            editor.Open(m);
            editor.RemoveContour(0);
            Assert.Equal(new Condition(ConditionKind.Support, 0, 0, 1, 1, 1), Assert.Single(editor.Model.Conditions));
            editor.Model.Analyse();
        }

        [Fact]
        public void MeshOutlinesFollowTheBoundary()
        {
            var loops = Meshed(2, Rect(0, 0, 10, 10), Circle(5, 5, 2)).MeshOutlines();
            Assert.Equal(2, loops.Count);
            double area = loops.Sum(l => l.Select((p, i) => p.X * l[(i + 1) % l.Length].Y - l[(i + 1) % l.Length].X * p.Y).Sum()) / 2;
            Assert.Equal(100 - 0.5 * 32 * 4 * Math.Sin(2 * Math.PI / 32), area, 6);
        }

        [Fact]
        public void LayersInSeriesAreExact()
        {
            // no Poisson effect: every layer shortens by p h / E
            var m = new Model { YoungModulus = 1000, PoissonRatio = 0, MeshSize = 1, Contours = new[] { Rect(0, 0, 4, 10) } };
            m.Layers = new[] { new Layer(3, 50, 0, 0.5), new Layer(7, 200, 0) }; // any order
            m.Conditions = new[] { On(0, ConditionKind.Support, 1, 1), On(2, ConditionKind.Pressure, 6) };
            MeshGenerator.Generate(m);
            void Check(Model model)
            {
                model.Analyse();
                Assert.All(NodesWhere(model, n => n.Y == 10), i => Assert.Equal(-6 * (3.0 / 1000 + 4.0 / 200 + 3.0 / 50), model.GetDeformationY(i), 9));
            }
            Check(m);
            Check(Refined(m));

            var text = new StringWriter();
            m.Write(text);
            var copy = Model.Load(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(text.ToString())), e => throw e);
            Assert.Equal(m.Layers, copy.Layers);
            Check(copy);

            // the strain jumps between the layers and is not averaged across the border
            var corners = m.GetCornerValues(ResultType.EpsilonY, out _, out _);
            var expected = new[] { 1000.0, 200, 50 };
            for (int i = 0; i < m.ElementsNo; i++)
            {
                var e = m.Elements[i];
                double y = (m.Nodes[e.Node1 - 1].Y + m.Nodes[e.Node2 - 1].Y + m.Nodes[e.Node3 - 1].Y) / 3;
                for (int k = 0; k < 3; k++) Assert.Equal(-6 / expected[m.LayerAt(y)], corners[i * 3 + k], 9);
            }

            m.Layers = new[] { new Layer(3, 50, 0), new Layer(3, 200, 0) };
            Assert.Throws<InvalidOperationException>(() => m.Analyse());
        }

        private static Model With(Model m, params Region[] regions)
        {
            m.Regions = regions;
            MeshGenerator.Generate(m);
            return m;
        }

        private static double AreaOf(Model m, int material)
            => Enumerable.Range(0, m.ElementsNo).Where(i => m.MaterialOf(i) == material).Sum(i =>
            {
                var e = m.Elements[i];
                return CsTriangle.SignedDoubleArea(m.Nodes[e.Node1 - 1], m.Nodes[e.Node2 - 1], m.Nodes[e.Node3 - 1]) / 2;
            });

        // Two tubes on each other under inner pressure (Lame), as rings in the plane and as rectangles beside the axis.
        [Theory]
        [InlineData(ProblemTypes.PlaneStress)]
        [InlineData(ProblemTypes.PlaneStrain)]
        [InlineData(ProblemTypes.Axisymmetric)]
        public void TwoTubesOnEachOtherAgreeWithTheory(ProblemTypes type)
        {
            const double a = 1, b = 1.5, c = 2, p = 10, e1 = 1000, nu1 = 0.3, e2 = 4000, nu2 = 0.2;
            Model m;
            if (type == ProblemTypes.Axisymmetric)
            {
                // plane strain along the axis; the second tube shares an edge with the first
                m = new Model { MeshSize = 0.1, Contours = new[] { Rect(a, 0, b, 0.5), Rect(b, 0, c, 0.5) } };
                m.Conditions = new[] { 0, 1 }.SelectMany(k => new[] { 0, 2 }.Select(i => new Condition(ConditionKind.Support, k, i, 1, 0, 1)))
                    .Append(new Condition(ConditionKind.Pressure, 0, 3, 1, p, 0)).ToArray();
                m = With(m, new Region(1, e2, nu2));
            }
            else
            {
                const int n = 96;
                m = new Model { MeshSize = 0.12, Contours = new[] { Circle(0, 0, c, n), Circle(0, 0, b, n), Circle(0, 0, a, n) } };
                m.Conditions = new[] { new Condition(ConditionKind.Pressure, 2, 0, n, p, 0), new Condition(ConditionKind.Support, 0, 0, 0, 0, 1),
                    new Condition(ConditionKind.Support, 0, n / 2, 0, 0, 1), new Condition(ConditionKind.Support, 0, n / 4, 0, 1, 0) };
                // the outer tube is the largest outline, the inner one is painted on it, and the smallest is a hole in that
                m = With(m, new Region(0, e2, nu2), new Region(1, e1, nu1));
            }
            (m.YoungModulus, m.PoissonRatio, m.ProblemType, m.QuadraticElements) = (e1, nu1, type, true);
            m.Analyse();

            // the pressure q between the tubes makes them equally wide at b
            bool stress = type == ProblemTypes.PlaneStress;
            double E(double e, double nu) => stress ? e : e / (1 - nu * nu);
            double N(double nu) => stress ? nu : nu / (1 - nu);
            double Widening(double e, double nu, double ri, double ro, double pi, double po, double r)
                => ((1 - N(nu)) * (pi * ri * ri - po * ro * ro) * r + (1 + N(nu)) * (pi - po) * ri * ri * ro * ro / r) / (E(e, nu) * (ro * ro - ri * ri));
            double free = Widening(e1, nu1, a, b, p, 0, b), inner = Widening(e1, nu1, a, b, 0, 1, b), outer = Widening(e2, nu2, b, c, 1, 0, b);
            double q = free / (outer - inner);

            foreach (double r in new[] { a, b, c })
            {
                double expected = r < c ? Widening(e1, nu1, a, b, p, q, r) : Widening(e2, nu2, b, c, q, 0, r);
                int node = NodesWhere(m, k => Math.Abs(k.X - r) < 1e-9 && k.Y >= -1e-9 && k.Y < 0.01).First();
                Assert.Equal(1, m.GetDeformationX(node) / expected, 2);
            }
        }

        [Fact]
        public void AnOutlineWithTheSameMaterialChangesNothing()
        {
            var m = new Model { MeshSize = 0.5, YoungModulus = 1000, Contours = new[] { Rect(0, 0, 6, 4), Circle(3, 2, 1), new[] { (0.0, 0.0), (2, 0), (0, 3) } } };
            m.Conditions = new[] { new Condition(ConditionKind.Support, 0, 3, 1, 1, 0), new Condition(ConditionKind.Support, 0, 0, 0, 1, 1), new Condition(ConditionKind.Pressure, 0, 1, 1, -5, 0) };
            With(m, new Region(1, 1000, 0.3), new Region(2, 1000, 0.3, 0.2)).Analyse();
            Assert.Equal(24, Area(m), 9);
            for (int i = 0; i < m.ElementsNo; i++) Assert.Equal(5, m.GetElementValue(ResultType.VonMises, i), 8);
        }

        [Fact]
        public void AStripAcrossTheBodyActsAsALayer()
        {
            Model Bar(double top) => new Model
            {
                YoungModulus = 1000, PoissonRatio = 0, MeshSize = 1, Contours = new[] { Rect(0, 0, 4, 10) },
                Conditions = new[] { new Condition(ConditionKind.Support, 0, 0, 1, 1, 1), new Condition(ConditionKind.Pressure, 0, 2, 1, 6, 0) }
            };
            var m = Bar(10);
            m.Contours = m.Contours.Append(Rect(0, 3, 4, 7)).ToArray();
            With(m, new Region(1, 50, 0, 0.5)).Analyse();
            Assert.Equal(-(6.0 / 1000 * 6 + 6.0 / 50 * 4), m.Deformations.Min(), 9);
            Assert.Equal(16, AreaOf(m, 1), 9);
            var strain = m.GetCornerValues(ResultType.EpsilonY, out _, out _);
            for (int i = 0; i < strain.Length; i++) Assert.Equal(m.MaterialOf(i / 3) == 1 ? -6.0 / 50 : -6.0 / 1000, strain[i], 9);

            // a load across the strip acts on it too
            m.Conditions = new[] { new Condition(ConditionKind.Support, 0, 3, 1, 1, 1), new Condition(ConditionKind.Force, 0, 1, 1, 8, 0) };
            m.Analyse();
            Assert.Equal(-8, m.Reactions.Where((_, i) => i % 2 == 0).Sum(), 8);

            // the border of the strip is inside the body
            m.Conditions = m.Conditions.Append(new Condition(ConditionKind.Pressure, 1, 0, 1, 1, 0)).ToArray();
            Assert.Contains("both sides", Assert.Throws<InvalidOperationException>(() => m.Analyse()).Message);
        }

        [Fact]
        public void OutlinesArePaintedFromTheLargestToTheSmallest()
        {
            // plate; hole filled by an equal outline; ring of material with a hole; notch; part added on the right
            var m = new Model { MeshSize = 1, Contours = new[] { Rect(0, 0, 20, 10), Rect(2, 2, 5, 5), Rect(2, 2, 5, 5), Rect(8, 2, 14, 8), Rect(9, 3, 13, 7), Rect(16, 9, 18, 10), Rect(20, 0, 22, 5) } };
            m.Layers = new[] { new Layer(4, 7, 0) };
            With(m, new Region(6, 1, 0), new Region(2, 1, 0), new Region(3, 1, 0));
            Assert.Equal(new[] { 2, 3, 6 }, m.Regions.Select(r => r.Contour));
            Assert.Equal(200 - 16 - 2 + 10, Area(m), 8);
            Assert.Equal(9, AreaOf(m, 2), 8);
            Assert.Equal(36 - 16, AreaOf(m, 3), 8);
            Assert.Equal(10, AreaOf(m, 4), 8);
            Assert.Equal(20 * 4 - 3 * 2 - 6 * 2, AreaOf(m, 1), 8);
            Assert.Equal((-1, 2, 4), (m.MaterialAt(10, 5), m.MaterialAt(3, 3), m.MaterialAt(21, 1)));
            Assert.Equal((4, -1), (m.OutlineAt(10, 5), m.OutlineAt(30, 5)));

            // the free part of the right edge is what the added part leaves
            Assert.Equal(((20.0, 5.0), (20.0, 10.0)), Assert.Single(m.FreeParts((20, 0), (20, 10))));
            Assert.Throws<InvalidOperationException>(() => MeshGenerator.Validate(new[] { Rect(0, 0, 4, 4), Rect(3, 1, 5, 2) }));
        }

        [Fact]
        public void MeshFollowsTouchingOutlinesInAnyShape()
        {
            for (int seed = 0; seed < 40; seed++)
            {
                var random = new Random(seed);
                var shape = Enumerable.Range(0, 9).Select(i =>
                {
                    double t = 2 * Math.PI * (i + 0.5 * random.NextDouble()) / 9, r = 40 + 60 * random.NextDouble();
                    return (X: r * Math.Cos(t), Y: r * Math.Sin(t));
                }).ToArray();
                (double, double) On(int edge, double t)
                    => (shape[edge].X + t * (shape[(edge + 1) % 9].X - shape[edge].X), shape[edge].Y + t * (shape[(edge + 1) % 9].Y - shape[edge].Y));
                // a wedge on a part of a slanted edge, and one on a whole edge and the side of the first
                (double, double) p = On(1, 0.2), q = On(1, 0.7), center = (0, 0);
                var contours = new[] { shape, new[] { p, q, center }, new[] { q, shape[2], center } };
                var m = new Model { Contours = contours, Layers = new[] { new Layer(3, 1, 0) } };
                With(m, new Region(1, 1, 0), new Region(2, 1, 0));

                double Exact((double X, double Y)[] c) => Math.Abs(c.Select((u, i) => u.X * c[(i + 1) % c.Length].Y - c[(i + 1) % c.Length].X * u.Y).Sum()) / 2;
                Assert.Equal(1, Area(m) / Exact(shape), 6);
                Assert.Equal(1, AreaOf(m, 2) / Exact(contours[1]), 6);
                Assert.Equal(1, AreaOf(m, 3) / Exact(contours[2]), 6);
            }
        }

        [Fact]
        public void HeatAndRelaxationUseTheMaterialOfTheOutline()
        {
            var m = new Model { YoungModulus = 100, PoissonRatio = 0, MeshSize = 1, Contours = new[] { Rect(0, 0, 4, 10), Rect(0, 0, 4, 5) }, Thermal = new Thermal(1, 0, 0, 0, 0, 0) };
            m.Conditions = new[] { new Condition(ConditionKind.Temperature, 1, 0, 1, 0, 1), new Condition(ConditionKind.Temperature, 0, 2, 1, 40, 1), new Condition(ConditionKind.Support, 0, 0, 1, 1, 1) };
            With(m, new Region(1, 100, 0) { Thermal = new Thermal(3, 0, 0, 0, 0, 0), Relaxation = new[] { new PronyTerm(0.5, 1) } });
            m.Analyse();
            Assert.Equal(10, m.Temperatures[NodesWhere(m, n => n.Y == 5).First()], 8); // 40 falls 1 : 3

            m.Conditions = new[] { new Condition(ConditionKind.Support, 0, 0, 1, 1, 1), new Condition(ConditionKind.Pressure, 0, 2, 1, 2, 0) };
            m.AnalysisTime = 100;
            m.Analyse();
            Assert.Equal(-(0.1 + 0.2), m.Deformations.Min(), 3); // the lower half ends with half the stiffness
        }

        [Fact]
        public void OutlineMaterialsAreSavedRefinedAndRemoved()
        {
            var m = new Model { MeshSize = 2, Contours = new[] { Rect(0, 0, 10, 10), Rect(1, 1, 3, 3), Rect(5, 5, 8, 8) }, Layers = new[] { new Layer(4, 5, 0) } };
            With(m, new Region(2, 70000.5, 0.25, 0.5) { Thermal = new Thermal(3, 1, 2, 0, 0, 0), Relaxation = new[] { new PronyTerm(0.25, 9) } });
            var text = new StringWriter();
            m.Write(text);
            var back = Model.Load(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(text.ToString())), e => throw e);
            Assert.Equal(m.Regions.Single() with { Relaxation = back.Regions.Single().Relaxation }, back.Regions.Single());
            Assert.Equal(m.Regions.Single().Relaxation, back.Regions.Single().Relaxation);
            Assert.Equal(9, AreaOf(back, 2), 8);
            Assert.Equal(9, AreaOf(Refined(m), 2), 8);
            string bad = text.ToString().Replace("%!region 2 ", "%!region 7 ");
            Exception problem = null;
            Assert.Null(Model.Load(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(bad)), e => problem = e));
            Assert.IsType<InvalidDataException>(problem);

            var editor = new ModelEditor();
            editor.Open(m);
            editor.RemoveContour(1);
            Assert.Equal(1, editor.Model.Regions.Single().Contour);
            Assert.Equal(100, Area(editor.Model), 8);
            editor.SetRegion(1, null); // a hole again
            Assert.Equal(91, Area(editor.Model), 8);
            editor.Undo();
            Assert.Equal(9, AreaOf(editor.Model, 2), 8);
            Assert.Throws<InvalidOperationException>(() => editor.SetRegion(1, new Material(-1, 0)));
            editor.RemoveContour(1);
            Assert.Empty(editor.Model.Regions);
        }

        [Fact]
        public void MeshFollowsTheLayersInAnyShape()
        {
            for (int seed = 0; seed < 40; seed++)
            {
                var random = new Random(seed);
                var shape = Enumerable.Range(0, 9).Select(i =>
                {
                    double t = 2 * Math.PI * (i + 0.5 * random.NextDouble()) / 9, r = 40 + 60 * random.NextDouble();
                    return (r * Math.Cos(t), r * Math.Sin(t));
                }).ToArray();
                // through the hole, through an outline point, and outside the shape
                var tops = new[] { 1.5, shape[2].Item2, 500 };
                var m = new Model { Contours = new[] { shape, Circle(0, 0, 10) }, Layers = tops.Select(t => new Layer(t, 1, 0)).ToArray() };
                MeshGenerator.Generate(m);

                Assert.Equal(1, Area(m) / Area(Meshed(0, m.Contours)), 6);
                foreach (var e in m.Elements)
                {
                    var y = new[] { m.Nodes[e.Node1 - 1].Y, m.Nodes[e.Node2 - 1].Y, m.Nodes[e.Node3 - 1].Y };
                    foreach (double top in tops) Assert.False(y.Min() < top && y.Max() > top, $"seed {seed}: element across {top}");
                }
            }
        }

        [Fact]
        public void PressureInAHoleOfAnInfiniteBodyConvergesToTheory()
        {
            // The displacement p a^2 (1 + nu) / (E r) falls as 1 / r, just as in the infinite elements.
            double Error(double size, double r)
            {
                var m = Meshed(size, Circle(20, 5, 8, 128), Circle(20, 5, 2, 128));
                m.ProblemType = ProblemTypes.PlaneStrain;
                m.Thickness = 3;
                m.Conditions = new[] { new Condition(ConditionKind.Infinite, 0, 0, 128, 1, 0), new Condition(ConditionKind.Pressure, 1, 0, 128, 50, 0) };
                m.Analyse();
                double u = NodesWhere(m, n => Math.Abs(Math.Sqrt(Math.Pow(n.X - 20, 2) + Math.Pow(n.Y - 5, 2)) - r) < 1e-9)
                    .Average(i => (m.GetDeformationX(i) * (m.Nodes[i].X - 20) + m.GetDeformationY(i) * (m.Nodes[i].Y - 5)) / r);
                return Math.Abs(u / (50 * 4 * 1.3 / (m.YoungModulus * r)) - 1);
            }
            foreach (double r in new[] { 2.0, 8 })
            {
                double coarse = Error(0.8, r), fine = Error(0.2, r);
                Assert.True(fine < 0.004 && fine < coarse / 2, $"r = {r}: {coarse} -> {fine}");
            }
        }

        [Fact]
        public void LoadOnAHalfSpaceAgreesWithBoussinesq()
        {
            const double q = 0.7, a = 1, e = 100, nu = 0.35;
            var m = Meshed(0.15, new[] { (0.0, -12.0), (12, -12), (12, 0), (a, 0), (0, 0) });
            m.ProblemType = ProblemTypes.Axisymmetric;
            m.YoungModulus = e; m.PoissonRatio = nu;
            m.Conditions = new[] { On(0, ConditionKind.Infinite, 1), On(1, ConditionKind.Infinite, 1), On(3, ConditionKind.Pressure, q) };
            m.Analyse();
            double deflection = -NodesWhere(m, n => n.X == 0 && n.Y == 0).Average(i => m.GetDeformationY(i));
            Assert.InRange(deflection / (2 * (1 - nu * nu) * q * a / e), 0.98, 1.02);
        }

        [Fact]
        public void InfiniteEdgeReplacesASupportAndMustFaceAwayFromTheLoad()
        {
            var m = Meshed(2, Rect(0, 0, 10, 10));
            m.SetCondition(On(0, ConditionKind.Support, 1, 1));
            m.SetCondition(On(0, ConditionKind.Infinite, 1));
            Assert.Equal(ConditionKind.Infinite, Assert.Single(m.Conditions).Kind);
            Assert.Throws<InvalidOperationException>(() => m.Analyse()); // no load, so no direction to infinity

            m.SetCondition(On(2, ConditionKind.Pressure, 1));
            m.Analyse();
            var text = new StringWriter();
            m.Write(text);
            Assert.Equal(m.Conditions, Model.Load(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(text.ToString())), e => throw e).Conditions);

            m.ClearResults();
            m.SetCondition(On(2, ConditionKind.Infinite, 1)); // the load lies on this edge
            Assert.Throws<InvalidOperationException>(() => m.Analyse());
            Assert.False(m.HasResults);
        }

        [Fact]
        public void ReactionBesideAnInfiniteEdgeHoldsTheGroundBeyondToo()
        {
            var m = Meshed(2, Rect(0, 0, 10, 10));
            m.Conditions = new[] { On(0, ConditionKind.Infinite, 1), On(3, ConditionKind.Support, 1), On(2, ConditionKind.Pressure, 1) };
            m.Analyse();

            // Force on the shared corner, collected from every element around it.
            int corner = NodesWhere(m, n => n.X == 0 && n.Y == 0).Single();
            int next = NodesWhere(m, n => n.Y == 0 && n.X > 0).MinBy(i => m.Nodes[i].X);
            var elasticity = new Elasticity(m.YoungModulus, m.PoissonRatio, m.ProblemType);
            var ke = new double[16];
            InfiniteElement.Stiffness(m.Nodes[corner], m.Nodes[next], new Node(0, 5, 10), elasticity, m.Thickness, false, ke);
            double expected = Force(ke, 0, corner, next);
            foreach (var e in m.Elements)
            {
                int[] n = { e.Node1 - 1, e.Node2 - 1, e.Node3 - 1 };
                if (!n.Contains(corner)) continue;
                ke = new double[36];
                new CsTriangle(m.Nodes[n[0]], m.Nodes[n[1]], m.Nodes[n[2]], m.Thickness).Stiffness(elasticity, ke);
                expected += Force(ke, Array.IndexOf(n, corner) * 2, n);
            }
            Assert.Equal(expected, m.Reactions[corner * 2], 9);

            double Force(double[] matrix, int row, params int[] nodes)
                => Enumerable.Range(0, nodes.Length * 2).Sum(j => matrix[row * nodes.Length * 2 + j] * m.Deformations[nodes[j / 2] * 2 + j % 2]);
        }

        // Expected values: layered elastic theory (Hankel transform), bonded layers on an infinite subgrade.
        [Fact]
        public void PavementAgreesWithLayeredElasticTheory()
        {
            var m = Sample("pavement");
            m.Analyse();
            double Near(Func<Node, bool> match, Func<int, double> value) => NodesWhere(m, match).Average(value);
            double deflection = -Near(n => n.X == 0 && n.Y == 0, i => m.GetDeformationY(i));
            double strain = Near(n => n.Y == -150 && n.X > 10 && n.X < 31, i => m.GetDeformationX(i) / m.Nodes[i].X);
            Assert.InRange(deflection / 0.5898, 0.97, 1.03);
            Assert.InRange(strain / 183.9e-6, 0.97, 1.03);
        }

        [Theory]
        [InlineData(ProblemTypes.PlaneStress, false)]
        [InlineData(ProblemTypes.PlaneStress, true)]
        [InlineData(ProblemTypes.PlaneStrain, true)]
        [InlineData(ProblemTypes.Axisymmetric, false)]
        [InlineData(ProblemTypes.Axisymmetric, true)]
        public void WeightOfLayersAddsUpWithDepth(ProblemTypes type, bool quadratic)
        {
            // two materials on rollers; without Poisson's ratio every column carries itself
            const double g = 10, h = 20, b = 8, e = 500, d1 = 0.3, d2 = 0.7;
            var m = new Model
            {
                ProblemType = type, QuadraticElements = quadratic, Thickness = 2, MeshSize = 1, YoungModulus = e, PoissonRatio = 0, Density = d1, Gravity = g,
                Contours = new[] { Rect(0, 0, b, h) }, Layers = new[] { new Layer(h / 2, e, 0) { Density = d2 } }, LoadDuration = 1, AnalysisTime = 2,
                Conditions = new[] { On(0, ConditionKind.Support, 0, 1), On(3, ConditionKind.Support, 1, 0) }
            };
            With(m).Analyse();
            double area = type == ProblemTypes.Axisymmetric ? Math.PI * b * b : 2 * b;
            Assert.Equal(1, m.Reactions.Where((_, i) => i % 2 == 1).Sum() / ((d1 + d2) * g * area * h / 2), 1e-9);
            double top = -g / e * (d1 * h * h / 8 + (d1 * h / 2) * (h / 2) + d2 * h * h / 8);
            foreach (int n in NodesWhere(m, n => n.Y == h)) Assert.Equal(1, m.GetDeformationY(n) / top, quadratic ? 1e-3 : 0.01);
            if (quadratic)
            {
                var stress = m.GetCornerValues(ResultType.SigmaY, out _, out _);
                for (int i = 0; i < stress.Length; i++)
                {
                    double y = Corner(m, i).Y, expected = -g * (y >= h / 2 ? d1 * (h - y) : d1 * h / 2 + d2 * (h / 2 - y));
                    if (Math.Abs(y - h / 2) > 1e-9) Assert.Equal(expected, stress[i], 1.0); // out of 100
                }
            }

            // weight has no curve, but it does not end with the loads
            m.Curves = new[] { new TimeCurve("late", 0, new[] { (0.0, 0.0), (2.0, 1.0) }) };
            m.Conditions = m.Conditions.Append(On(2, ConditionKind.Pressure, 0.001) with { Curve = 1 }).ToArray();
            m.Analyse();
            Assert.Equal(1, m.TimeSteps[^1].Reactions.Where((_, i) => i % 2 == 1).Sum() / ((d1 + d2) * g * area * h / 2 + 0.001 * area), 1e-9);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void RotatingDiscAgreesWithTheory(bool quadratic)
        {
            // thin disc with a hole: hoop stress at the hole
            const double a = 20, b = 100, density = 7.85e-9, w = 1000, nu = 0.3;
            double hole = density * w * w / 4 * ((3 + nu) * b * b + (1 - nu) * a * a);
            var ring = Ring(quadratic ? 2 : 1, a, b, 2, On(0, ConditionKind.Support, 0, 1));
            ring.QuadraticElements = quadratic;
            var quarter = new Model
            {
                MeshSize = quadratic ? 4 : 2, QuadraticElements = quadratic, Thickness = 3,
                Contours = new[] { Arc(b, 0, 64).Concat(Arc(a, 64, 0)).ToArray() }
            };
            quarter.Conditions = new[] { new Condition(ConditionKind.Support, 0, 64, 1, 1, 0), new Condition(ConditionKind.Support, 0, 129, 1, 0, 1) };
            foreach (var m in new[] { ring, With(quarter) })
            {
                (m.Density, m.Rotation, m.PoissonRatio) = (density, w, nu);
                m.Analyse();
                var stress = m.GetCornerValues(m == ring ? ResultType.SigmaZ : ResultType.SigmaX, out _, out _);
                double at = Enumerable.Range(0, stress.Length).Where(i => m == ring ? Corner(m, i).X == a : Math.Abs(Corner(m, i).X) < 1e-9 && Math.Abs(Corner(m, i).Y - a) < 1e-9).Average(i => stress[i]);
                Assert.Equal(1, at / hole, quadratic ? 0.01 : 0.06);
            }

            static IEnumerable<(double, double)> Arc(double r, int from, int to) => Enumerable.Range(0, 65).Select(i => from + i * Math.Sign(to - from))
                .Select(i => i == 0 ? (r, 0.0) : i == 64 ? (0.0, r) : (r * Math.Cos(i * Math.PI / 128), r * Math.Sin(i * Math.PI / 128)));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void MovedSupportsAgreeWithTheory(bool quadratic)
        {
            // a stretched strip, held on the left and moved on the right
            var strip = new Model { YoungModulus = 1000, PoissonRatio = 0.3, Thickness = 2, MeshSize = 2, QuadraticElements = quadratic, Contours = new[] { Rect(0, 0, 40, 10) } };
            strip.Conditions = new[] { On(3, ConditionKind.Support, 1), On(0, ConditionKind.Support, 0, 1), On(1, ConditionKind.Support, 1) with { MoveX = 0.2 } };
            With(strip).Analyse();
            for (int i = 0; i < strip.ElementsNo; i++) Assert.Equal(5, strip.GetElementValue(ResultType.SigmaX, i), 8);
            Assert.Equal(100, NodesWhere(strip, n => n.X == 40).Sum(n => strip.Reactions[n * 2]), 7);
            Assert.Equal(-0.015, strip.GetDeformationY(NodesWhere(strip, n => n.X == 0 && n.Y == 10).Single()), 9);

            // a sleeve on a shaft that is too big: its hole is moved outwards (Lame)
            const double a = 20, b = 40, u = 0.01;
            var sleeve = Ring(1, a, b, 4, On(0, ConditionKind.Support, 0, 1), On(3, ConditionKind.Support, 1) with { MoveX = u });
            (sleeve.QuadraticElements, sleeve.YoungModulus, sleeve.PoissonRatio) = (quadratic, 210000, 0.3);
            sleeve.Analyse();
            double pressure = u * 210000 / a / ((b * b + a * a) / (b * b - a * a) + 0.3);
            Assert.Equal(1, NodesWhere(sleeve, n => n.X == a).Sum(n => sleeve.Reactions[n * 2]) / (pressure * 2 * Math.PI * a * 4), 0.005);
        }

        [Fact]
        public void AStampPushesIntoAHalfSpace()
        {
            const double a = 10, e = 100, nu = 0.3, u = 0.5;
            var m = new Model
            {
                ProblemType = ProblemTypes.Axisymmetric, QuadraticElements = true, YoungModulus = e, PoissonRatio = nu, MeshSize = 8,
                Contours = new[] { new[] { (0.0, 0.0), (0, -150), (150, -150), (150, 0), (a, 0) } }
            };
            m.Conditions = new[] { On(1, ConditionKind.Infinite, 1), On(2, ConditionKind.Infinite, 1), On(4, ConditionKind.Support, 0, 1) with { MoveY = -u } };
            // smaller elements around the stamp, by a shape of the same material
            m.Contours = m.Contours.Append(Rect(0, -2 * a, 2 * a, 0)).ToArray();
            With(m, new Region(1, m.Materials[0] with { MeshSize = a / 10 })).Analyse();
            Assert.Equal(1, -m.Reactions.Where((_, i) => i % 2 == 1).Sum() / (2 * a * e * u / (1 - nu * nu)), 0.03);
        }

        [Fact]
        public void HeldStripRelaxesAndFollowsItsCurve()
        {
            var m = new Model { YoungModulus = 1000, PoissonRatio = 0, MeshSize = 5, Contours = new[] { Rect(0, 0, 20, 10) }, Relaxation = new[] { new PronyTerm(0.6, 2) }, AnalysisTime = 8, LoadDuration = 1 };
            m.Conditions = new[] { On(3, ConditionKind.Support, 1), On(0, ConditionKind.Support, 0, 1), On(1, ConditionKind.Support, 1) with { MoveX = 0.2 } };
            With(m).Analyse();
            foreach (var step in m.TimeSteps) // held from the start on, also after the load duration
                Assert.Equal(10 * (0.4 + 0.6 * Math.Exp(-step.Time / 2)), step.CornerStresses[0], 6);

            // moved evenly for 4, then held
            m.Curves = new[] { new TimeCurve("ramp", 0, new[] { (0.0, 0.0), (4.0, 1.0) }) };
            m.Conditions = m.Conditions.Select(c => c.IsMoved ? c with { Curve = 1 } : c).ToArray();
            m.Analyse();
            foreach (var step in m.TimeSteps)
            {
                double t = step.Time, end = Math.Min(t, 4);
                Assert.Equal(10 / 4.0 * (0.4 * end + 0.6 * 2 * (Math.Exp(-(t - end) / 2) - Math.Exp(-t / 2))), step.CornerStresses[0], 6);
            }
        }

        [Fact]
        public void WeightAndMovedSupportsAreCheckedAndSaved()
        {
            var m = new Model { MeshSize = 5, Contours = new[] { Rect(0, 0, 20, 10), Rect(5, 4, 8, 6) }, Density = 1.5, Gravity = 9.81, Rotation = 0.25 };
            m.Layers = new[] { new Layer(3, 100, 0.2) { Density = 2 } };
            m.Regions = new[] { new Region(1, 50, 0.1) { Density = 3 } };
            m.Curves = new[] { new TimeCurve("a", 0, new[] { (0.0, 0.0), (1.0, 1.0) }) };
            m.Conditions = new[] { On(0, ConditionKind.Support, 1, 1) with { MoveX = 0.1, MoveY = -0.2, Curve = 1 }, On(2, ConditionKind.Support, 0, 1) with { MoveY = 3 }, On(1, ConditionKind.Support, 1) };
            var text = new StringWriter();
            m.Write(text);
            var back = Model.Load(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(text.ToString())), e => throw e);
            Assert.Equal(m.Conditions, back.Conditions);
            Assert.Equal(new[] { 1.5, 2, 3 }, back.Materials.Select(x => x.Density));
            Assert.Equal((9.81, 0.25), (back.Gravity, back.Rotation));

            // the later support counts at a common corner, and a point before an edge
            m = new Model { MeshSize = 5, Contours = new[] { Rect(0, 0, 20, 10) } };
            m.Conditions = new[] { new Condition(ConditionKind.Support, 0, 0, 0, 1, 1) { MoveY = 0.3 }, On(0, ConditionKind.Support, 1, 1) with { MoveY = 0.1 }, On(1, ConditionKind.Support, 1, 1) };
            With(m).Analyse();
            double At(double x) => m.GetDeformationY(NodesWhere(m, n => n.X == x && n.Y == 0).Single());
            Assert.Equal((0.3, 0.1, 0.0), (At(0), At(10), At(20)));

            m.Density = -1;
            Assert.Throws<InvalidOperationException>(() => m.ValidateMaterial());

            var axis = Ring(2, 0, 10, 4, On(0, ConditionKind.Support, 1, 1) with { MoveX = 0.1 });
            Assert.Throws<InvalidOperationException>(() => axis.Analyse());

            // what cannot be right is refused: weight beside weightless ground, and under two wheels
            var ground = Sample("pavement");
            ground.Gravity = 9810;
            ground.Density = 2e-9;
            Assert.Throws<InvalidOperationException>(() => ground.Analyse());
            ground.Conditions = ground.Conditions.Select(c => c.Kind == ConditionKind.Infinite ? new Condition(ConditionKind.Support, c.Contour, c.First, c.Count, 1, 1) : c).ToArray();
            ground.Analyse();
            ground.WheelSpacing = 360;
            Assert.Throws<InvalidOperationException>(() => ground.Analyse());
        }

        [Fact]
        public void SectionFollowsTheBodyExactly()
        {
            // plate with a hole and an insert; a uniform strain makes displacements that are linear in x and y
            var m = new Model { YoungModulus = 1000, PoissonRatio = 0.25, MeshSize = 3, Contours = new[] { Rect(0, 0, 60, 40), Rect(10, 10, 20, 30), Rect(40, 10, 50, 30) } };
            m.Conditions = new[] { On(3, ConditionKind.Support, 1), On(0, ConditionKind.Support, 0, 1), On(1, ConditionKind.Support, 1) with { MoveX = 0.6 } };
            With(m, new Region(2, 1000, 0.25)).Analyse();

            var runs = m.Section((-10, 20), (70, 20));
            Assert.Equal(new[] { (10.0, 20.0), (30.0, 70.0) }, runs.Select(r => (Math.Round(r[0].Distance, 6), Math.Round(r[^1].Distance, 6))));
            Assert.Equal(new[] { 0, 1, 0 }, runs[1].Select(p => p.Material).Where((k, i) => i == 0 || k != runs[1][i - 1].Material));
            Assert.Empty(m.Section((-10, 50), (70, 50)));
            Assert.Empty(m.Section((5, 5), (5, 5)));

            // any direction: no point is missing, and the values are those of the nodes
            var random = new Random(3);
            var plain = new Model { YoungModulus = 1000, PoissonRatio = 0.25, MeshSize = 3, Contours = new[] { Rect(0, 0, 60, 40) }, Conditions = m.Conditions };
            With(plain).Analyse();
            double[] ux = plain.GetCornerValues(ResultType.Ux, out _, out _), uy = plain.GetCornerValues(ResultType.Uy, out _, out _), sx = plain.GetCornerValues(ResultType.SigmaX, out _, out _);
            var nodes = plain.Nodes;
            for (int k = 0; k < 300; k++)
            {
                // also from node to node, and along the outline
                (double X, double Y) a = (random.NextDouble() * 60, random.NextDouble() * 40), b = (random.NextDouble() * 60, random.NextDouble() * 40);
                if (k % 3 > 0) a = At(nodes[random.Next(nodes.Length)]);
                if (k % 3 > 1) b = At(nodes[random.Next(nodes.Length)]);
                if (k < 4) (a, b) = (Rect(0, 0, 60, 40)[k], Rect(0, 0, 60, 40)[(k + 1) % 4]);
                if (a == b) continue;
                var run = Assert.Single(plain.Section(a, b));
                Assert.Equal(0, run[0].Distance, 6);
                Assert.Equal(Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y)), run[^1].Distance, 6);
                for (int i = 0; i < run.Length; i++)
                {
                    if (i > 0) Assert.True(run[i].Distance > run[i - 1].Distance);
                    Assert.Equal(0.01 * run[i].X, run[i].Of(ux), 1e-9);
                    Assert.Equal(-0.0025 * run[i].Y, run[i].Of(uy), 1e-9);
                    Assert.Equal(10, run[i].Of(sx), 1e-6);
                }
            }

            static (double, double) At(Node n) => (n.X, n.Y);
        }

        [Fact]
        public void SectionShowsJumpsBetweenMaterials()
        {
            // two tubes on each other: the hoop stress jumps, the radial stress and the displacement do not
            var m = Ring(0.5, 10, 30, 2, On(0, ConditionKind.Support, 0, 1), On(3, ConditionKind.Pressure, 5));
            m.QuadraticElements = true;
            m.Contours = m.Contours.Append(Rect(10, 0, 20, 2)).ToArray();
            With(m, new Region(1, m.YoungModulus / 4, m.PoissonRatio)).Analyse();
            var run = Assert.Single(m.Section((10, 1), (30, 1)));
            int border = Enumerable.Range(1, run.Length - 1).Single(i => run[i].Distance == run[i - 1].Distance);
            Assert.Equal((10, 1, 0), (Math.Round(run[border].Distance, 6), run[border - 1].Material, run[border].Material));
            (double, double) Both(ResultType type) { var v = m.GetCornerValues(type, out _, out _); return (run[border - 1].Of(v), run[border].Of(v)); }
            var (inner, outer) = Both(ResultType.SigmaZ);
            Assert.True(outer > 2 * inner);
            (inner, outer) = Both(ResultType.SigmaX);
            Assert.Equal(inner, outer, 0.02);
            (inner, outer) = Both(ResultType.Ux);
            Assert.Equal(inner, outer, 12);
            Assert.Equal(-5, run[0].Of(m.GetCornerValues(ResultType.SigmaX, out _, out _)), 0.05);

            // along the border itself, all of it is in the first material
            var along = Assert.Single(m.Section((20, 0), (20, 2)));
            Assert.All(along, p => Assert.Equal(0, p.Material));
            Assert.Equal(2, along[^1].Distance, 6);
        }

        // Expected values: layered elastic theory; deflection, then the horizontal strain on the axis at the bottom of each layer.
        public static readonly TheoryData<string, double[][], double, double[]> Pavements = new TheoryData<string, double[][], double, double[]>
        {
            { "half-space", new[] { new[] { 0, 50, 0.4, -1 } }, 150, new[] { 3.5280 } },
            { "concrete on soft ground", new[] { new[] { 400, 30000, 0.2, -1 }, new[] { 0, 40, 0.4, -1 } }, 150, new[] { 0.208592, 1.40953e-5 } },
            { "soft on rock", new[] { new[] { 50, 3000, 0.35, -1 }, new[] { 300, 200, 0.35, -1 }, new[] { 200, 100, 0.4, -1 }, new[] { 0, 20000, 0.2, -1 } }, 150,
                new[] { 0.591027, 0.000452535, 0.000383424, 6.09626e-07 } },
            { "7 layers with bonds", new[] { new[] { 40, 6000, 0.35, -1 }, new[] { 60, 7000, 0.35, 1 }, new[] { 100, 5000, 0.35, 0.1 }, new[] { 200, 8000, 0.25, 0 },
                new[] { 200, 400, 0.35, -1 }, new[] { 300, 150, 0.4, -1 }, new[] { 0, 60, 0.4, -1 } }, 120,
                new[] { 0.288874 * 0.7 / 0.8, 7.32566e-05 * 0.7 / 0.8, 9.67319e-05 * 0.7 / 0.8, 9.62344e-05 * 0.7 / 0.8, 6.1438e-05 * 0.7 / 0.8, 6.62311e-05 * 0.7 / 0.8, 5.78095e-05 * 0.7 / 0.8 } },
            { "20 thin layers", Enumerable.Range(0, 20).Select(i => new[] { 20, i % 2 == 0 ? 6000 : 2500, 0.35, -1 }).Append(new[] { 0, 50, 0.4, -1 }).ToArray(), 150,
                new[] { 0.364267, -5.1529e-05, -3.13017e-05, -8.34657e-06, -3.30409e-06, 1.37902e-05, 9.88314e-06, 2.25828e-05, 1.60594e-05, 2.60967e-05, 2.0057e-05, 2.86642e-05,
                    2.42692e-05, 3.22839e-05, 3.0049e-05, 3.81294e-05, 3.86338e-05, 4.74402e-05, 5.18158e-05, 6.22021e-05, 7.27775e-05 } }
        };

        [Theory]
        [MemberData(nameof(Pavements))]
        public void PavementOfAnyLayersAgreesWithTheory(string name, double[][] layers, double radius, double[] expected)
        {
            var m = new Model();
            new Pavement(layers.Select(l => new PavementLayer(l[0], new Material(l[1], l[2]) { Bond = l[3] < 0 ? null : l[3] })).ToArray(), 0.7, radius).ApplyTo(m);
            m.Analyse();
            Assert.True(m.ElementsNo < 13000, name);
            Assert.Equal(layers.Length, m.Materials.Length);
            Assert.Equal(1, -m.GetDeformationY(NodesWhere(m, n => n.X == 0 && n.Y == 0).Single()) / expected[0], 0.005);
            var strain = m.GetCornerValues(ResultType.EpsilonX, out _, out _);
            for (int k = 0; k < m.Layers.Length; k++)
            {
                double at = Enumerable.Range(0, strain.Length).Where(i => Corner(m, i) is var n && n.X == 0 && n.Y == m.Layers[k].Top && m.MaterialOf(i / 3) == k).Average(i => strain[i]);
                Assert.Equal(expected[k + 1], at, 0.02 * expected.Skip(1).Max(Math.Abs));
            }
        }

        [Fact]
        public void PavementIsReadBackAndChanged()
        {
            var layers = new[]
            {
                new PavementLayer(40, new Material(6000, 0.35) { Relaxation = new[] { new PronyTerm(0.5, 1) } }), new PavementLayer(110, new Material(5000, 0.3) { Bond = 0.5, Density = 2e-9 }),
                new PavementLayer(0, new Material(50, 0.4) { Bond = 0 })
            };
            var m = new Model();
            Assert.Null(Pavement.Of(m));
            new Pavement(layers, 0.7, 150, 360).ApplyTo(m);
            m.AsphaltLayers = 2;
            m.Curves = new[] { TimeCurve.Sine("load", 2) };
            m.Conditions = m.Conditions.Select(c => c.Kind == ConditionKind.Pressure ? c with { Curve = 1 } : c).ToArray();

            // through a file, and with one layer more
            var text = new StringWriter();
            m.Write(text);
            var back = Model.Load(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(text.ToString())), e => throw e);
            Assert.Equal((m.MeshGrowth, 2, m.ElementsNo), (back.MeshGrowth, back.AsphaltLayers, back.ElementsNo));
            var read = Pavement.Of(back);
            Assert.Equal((0.7, 150.0, 360.0), (read.Pressure, read.Radius, read.WheelSpacing));
            Assert.Equal(new[] { 40.0, 110, 0 }, read.Layers.Select(l => l.Thickness));
            Assert.Equal(new double?[] { null, 0.5, 0 }, read.Layers.Select(l => l.Material.Bond));
            (read with { Pressure = 0.9, Layers = read.Layers.Take(2).Append(new PavementLayer(200, new Material(300, 0.35))).Append(read.Layers[2]).ToArray() }).ApplyTo(back);
            Assert.Equal(new[] { -40.0, -150, -350 }, back.Layers.Select(l => l.Top));
            Assert.Equal((0.9, 1), back.Conditions.Where(c => c.Kind == ConditionKind.Pressure).Select(c => (c.X, c.Curve)).Single());
            Assert.Equal(0.5, back.Relaxation.Single().Share);
            Assert.Equal(2e-9, back.Layers[0].Density);

            // down to a half-space
            (read with { Layers = read.Layers.TakeLast(1).ToArray() }).ApplyTo(back);
            Assert.Empty(back.Layers);
            Assert.Equal(50, back.YoungModulus);
            Assert.NotNull(Pavement.Of(back));

            foreach (var wrong in new[] { read with { Layers = Array.Empty<PavementLayer>() }, read with { Radius = 0 }, read with { WheelSpacing = -1 },
                read with { Layers = new[] { new PavementLayer(0, layers[0].Material), layers[2] } } })
                Assert.Throws<InvalidOperationException>(() => wrong.ApplyTo(new Model()));

            // the older sample is a pavement too, other models are not
            Assert.Equal(new[] { 150.0, 300, 0 }, Pavement.Of(Sample("pavement")).Layers.Select(l => l.Thickness));
            Assert.Null(Pavement.Of(Sample("plhole")));
            var moved = Sample("pavement");
            moved.Conditions = moved.Conditions.Append(On(2, ConditionKind.Support, 1)).ToArray();
            Assert.Null(Pavement.Of(moved));
        }

        [Fact]
        public void AsphaltOfSeveralLayersIsCheckedAtEachBottom()
        {
            var m = new Model();
            new Pavement(new[] { 6000.0, 5000, 300, 50 }.Select((e, i) => new PavementLayer(80, new Material(e, 0.35) { Bond = i == 1 ? 0 : null })).ToArray(), 0.7, 150).ApplyTo(m);
            m.Analyse();
            double one = m.AsphaltStrain.Value.Strain;
            m.AsphaltLayers = 2;
            Assert.True(m.AsphaltStrain.Value.Strain >= one);
            m.Layers = m.Layers.Select(l => l with { Bond = null }).ToArray();
            m.Analyse();
            double both = m.AsphaltStrain.Value.Strain;
            m.AsphaltLayers = 1;
            Assert.True(both > 2 * m.AsphaltStrain.Value.Strain); // bonded, only the lower one is stretched much
        }

        [Fact]
        public void ElementsGrowAwayFromTheLoad()
        {
            var m = new Model { YoungModulus = 1000, PoissonRatio = 0.3, MeshSize = 1, MeshGrowth = 0.2, Contours = new[] { Rect(0, 0, 100, 60) } };
            m.Conditions = new[] { On(0, ConditionKind.Support, 1, 1), new Condition(ConditionKind.Force, 0, 2, 0, 0, -5) };
            MeshGenerator.Generate(m);
            double Longest(TriangleElement e)
            {
                var p = new[] { e.Node1, e.Node2, e.Node3 }.Select(i => m.Nodes[i - 1]).ToArray();
                return Enumerable.Range(0, 3).Max(i => Math.Sqrt(Math.Pow(p[i].X - p[(i + 1) % 3].X, 2) + Math.Pow(p[i].Y - p[(i + 1) % 3].Y, 2)));
            }
            double Distance(TriangleElement e) => Math.Sqrt(Math.Pow(m.Nodes[e.Node1 - 1].X - 100, 2) + Math.Pow(m.Nodes[e.Node1 - 1].Y - 60, 2));
            Assert.InRange(m.ElementsNo, 100, 2000); // the same size everywhere would take 14000
            Assert.All(m.Elements, e => Assert.True(Longest(e) < 1.5 * (1 + 0.2 * (Distance(e) + Longest(e)))));
            Assert.Contains(m.Elements, e => Longest(e) > 8);
            Assert.Equal(6000, AreaOf(m, 0), 6);
            Assert.Equal(0.1, Refined(m).MeshGrowth);
        }

        // The next mesh must not be coarser than the refined one, in layers and outlines with their own size too.
        [Fact]
        public void ARefinedMeshKeepsItsSizesWhenItIsGeneratedAgain()
        {
            var m = new Model { MeshSize = 2, Contours = new[] { Rect(0, 0, 20, 10), Rect(2, 6, 8, 9) }, Layers = new[] { new Layer(4, 100, 0.3, 0.8) } };
            m.Regions = new[] { new Region(1, 50, 0.3, 0.6) };
            MeshGenerator.Generate(m);
            var editor = new ModelEditor();
            editor.Open(m);
            editor.RefineMesh();
            Assert.Equal(4 * m.ElementsNo, editor.Model.ElementsNo);
            Assert.Equal(new[] { 1, 0.4, 0.3 }, editor.Model.Materials.Select(x => x.MeshSize));
            Assert.Equal(new[] { 2, 0.8, 0.6 }, m.Materials.Select(x => x.MeshSize)); // undo gets the old ones back
        }

        [Fact]
        public void TheReportUsesOneDecimalSeparator()
        {
            var before = CultureInfo.CurrentCulture;
            try
            {
                CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("hu-HU");
                var m = Sample("rect");
                m.Analyse();
                Assert.DoesNotMatch(@"\d\.\d", m.Report());
            }
            finally { CultureInfo.CurrentCulture = before; }
        }

        // Expected values: layered elastic theory with slip = shear stress / bond between the asphalt and the base.
        [Theory]
        [InlineData(100, 0.59017, 184.37, 180.23)]
        [InlineData(1, 0.61768, 207.70, 14.31)]
        [InlineData(0.1, 0.68273, 238.13, -163.64)]
        [InlineData(0, 0.73209, 252.10, -238.19)]
        public void BondOfThePavementLayersAgreesWithTheory(double bond, double deflection, double asphalt, double below)
        {
            var m = Sample("pavement");
            m.Layers = m.Layers.Select((l, i) => i == 0 ? l with { Bond = bond, MeshSize = 20 } : l).ToArray();
            MeshGenerator.Generate(m);
            m.Analyse();
            Assert.Equal(-1, m.GetDeformationY(NodesWhere(m, n => n.X == 0 && n.Y == 0).Single()) / deflection, 0.01);
            var strain = m.GetCornerValues(ResultType.EpsilonX, out _, out _);
            double At(int material) => Enumerable.Range(0, strain.Length).Where(i =>
                { var n = Corner(m, i); return n.X == 0 && n.Y == -150 && m.MaterialOf(i / 3) == material; }).Average(i => strain[i]) * 1e6;
            Assert.Equal(asphalt, At(0), 0.01 * asphalt);
            Assert.Equal(below, At(1), 0.01 * asphalt);
        }

        private static Node Corner(Model m, int i)
        {
            var e = m.Elements[i / 3];
            return m.Nodes[(i % 3 == 0 ? e.Node1 : i % 3 == 1 ? e.Node2 : e.Node3) - 1];
        }

        [Fact]
        public void TwoWheelsAddUpOnSlidingLayers()
        {
            Model Pavement(double spacing)
            {
                var p = Sample("pavement");
                p.Layers = p.Layers.Select(l => l with { Bond = 0.5 }).ToArray();
                p.WheelSpacing = spacing;
                p.Analyse();
                return p;
            }
            Model one = Pavement(0), two = Pavement(360);
            int middle = NodesWhere(one, n => n.X == 0 && n.Y == -150).Single();
            Assert.Equal(two.EntriesNo, one.EntriesNo);
            Assert.Equal(2, one.Split.Origins.Count(o => one.Nodes[o].X == 0));
            // at the first wheel the second one adds what the first one does 360 away
            var far = NodesWhere(one, n => n.Y == -150 && Math.Abs(n.X - 360) < 25).OrderBy(n => one.Nodes[n].X).ToList();
            double At(Func<int, double> value)
            {
                int b = far.First(n => one.Nodes[n].X >= 360), a = far.Last(n => one.Nodes[n].X <= 360);
                double t = a == b ? 0 : (360 - one.Nodes[a].X) / (one.Nodes[b].X - one.Nodes[a].X);
                return value(a) * (1 - t) + value(b) * t;
            }
            int CopyOf(int n) => one.NodesNo + Array.IndexOf(one.Split.Origins, n);
            Assert.Equal(one.GetDeformationY(middle) + At(one.GetDeformationY), two.GetDeformationY(middle), 1e-6);
            Assert.Equal(-At(one.GetDeformationX), two.GetDeformationX(middle), 1e-6);
            Assert.Equal(-At(n => one.GetDeformationX(CopyOf(n))), two.GetDeformationX(CopyOf(middle)), 1e-6);
        }

        [Theory]
        [InlineData(false, false)]
        [InlineData(true, false)]
        [InlineData(true, true)]
        public void SlidingBarsBendAsTwoBars(bool quadratic, bool region)
        {
            // cantilever of two equal bars on each other
            double Deflection(double? bond)
            {
                var m = new Model { YoungModulus = 1000, PoissonRatio = 0, MeshSize = 0.25, QuadraticElements = quadratic, Contours = new[] { Rect(0, 0, 40, 2) } };
                m.Conditions = new[] { new Condition(ConditionKind.Support, 0, 3, 1, 1, 1), new Condition(ConditionKind.Force, 0, 1, 1, 0, -0.01) };
                if (region)
                {
                    m.Contours = m.Contours.Append(Rect(0, 0, 40, 1)).ToArray();
                    m.Regions = new[] { new Region(1, 1000, 0) { Bond = bond } };
                }
                else m.Layers = new[] { new Layer(1, 1000, 0) { Bond = bond } };
                MeshGenerator.Generate(m);
                m.Analyse();
                Assert.Equal(bond != null, m.Split != null);
                // both bars are held and loaded
                Assert.Equal(1, m.Reactions.Where((_, i) => i % 2 == 1).Sum() / 0.01, 1e-5);
                return -m.Deformations.Min();
            }
            const double load = 0.01, l = 40, e = 1000;
            double bonded = load * l * l * l / (3 * e * 8 / 12), free = load * l * l * l / (3 * e * 2 / 12);
            double tolerance = quadratic ? 0.01 : 0.11; // constant strain is too stiff in bending, with four elements over a bar
            Assert.Equal(1, Deflection(null) / bonded, tolerance);
            Assert.Equal(1, Deflection(0) / free, tolerance);
            Assert.Equal(1, Deflection(1e6) / Deflection(null), 0.001);
            // composite beam with an elastic bond k: the free part of the slip fades along the length with alpha
            double k = 0.5, alpha = Math.Sqrt(k * (2 / e + 1 / (e * 2 / 12)));
            double extra = (free - bonded) * 3 / (alpha * alpha * l * l) * (1 - Math.Tanh(alpha * l) / (alpha * l));
            Assert.Equal(1, Deflection(k) / (bonded + extra), tolerance);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void ARoundPinTurnsInItsHole(bool quadratic)
        {
            const double r = 5, k = 2, force = 30, arm = 4;
            var m = new Model { YoungModulus = 1e7, MeshSize = 1, Thickness = 2, QuadraticElements = quadratic, Contours = new[] { Rect(-10, -10, 10, 10), Circle(0, 0, r), Rect(-2, -2, 2, 2) } };
            m.Conditions = new[] { new Condition(ConditionKind.Support, 0, 0, 4, 1, 1), new Condition(ConditionKind.Force, 2, 1, 1, 0, force), new Condition(ConditionKind.Force, 2, 3, 1, 0, -force) };
            With(m, new Region(1, 1e7, 0.3) { Bond = k }).Analyse();
            double slip = force * arm / (k * 2 * Math.PI * r * r * 2);
            foreach (int n in m.Split.Origins) Assert.Equal(1, m.SlipAt(n).Value / slip, 0.03);

            // without friction nothing stops it
            m.Regions = m.Regions.Select(q => q with { Bond = 0 }).ToArray();
            m.Conditions = m.Conditions.Take(1).Concat(new[] { new Condition(ConditionKind.Pressure, 2, 0, 4, 1, 0) }).ToArray();
            Exception problem = Record.Exception(() => m.Analyse());
            Assert.True(problem is InvalidOperationException || m.Deformations.All(double.IsFinite));
        }

        [Fact]
        public void BondWorksWithTimeTemperatureAndFiles()
        {
            Model Blocks(double e, PronyTerm[] terms, double time) => new Model
            {
                YoungModulus = e, PoissonRatio = 0.2, MeshSize = 1, QuadraticElements = true, Contours = new[] { Rect(0, 0, 10, 4) }, Relaxation = terms, AnalysisTime = time,
                Layers = new[] { new Layer(2, e, 0.2) { Bond = 3.5, Relaxation = terms } },
                Conditions = new[] { new Condition(ConditionKind.Support, 0, 0, 1, 1, 1), new Condition(ConditionKind.Force, 0, 2, 1, 20, -30) }
            };
            Model soft = With(Blocks(50, Array.Empty<PronyTerm>(), 0)), creeping = With(Blocks(100, new[] { new PronyTerm(0.5, 1) }, 200));
            soft.Analyse();
            creeping.Analyse();
            creeping.ShowTimeStep(creeping.TimeSteps.Length - 1);
            for (int i = 0; i < soft.Deformations.Length; i++) Assert.Equal(soft.Deformations[i], creeping.Deformations[i], 1e-3); // out of 0.5; the springs across do not relax

            var text = new StringWriter();
            soft.Regions = Array.Empty<Region>();
            soft.Contours = soft.Contours.Append(Rect(1, 1, 2, 2)).ToArray();
            soft.Regions = new[] { new Region(1, 5, 0) { Bond = 0 } };
            soft.Write(text);
            var back = Model.Load(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(text.ToString())), e => throw e);
            Assert.Equal((3.5, 0.0), (back.Layers.Single().Bond, back.Regions.Single().Bond));
            soft.Layers = new[] { new Layer(2, 50, 0.2) { Bond = -1 } };
            Assert.Throws<InvalidOperationException>(() => soft.ValidateMaterial());

            // a hot upper layer that slides freely is not stressed
            var hot = Blocks(100, Array.Empty<PronyTerm>(), 0);
            hot.Layers = new[] { new Layer(2, 100, 0.2) { Bond = 0, Thermal = new Thermal(1, 0, 0, 0, 0, 0) } };
            hot.Thermal = new Thermal(1, 0, 0.01, 0, 0, 0);
            hot.Conditions = new[] { new Condition(ConditionKind.Support, 0, 0, 1, 1, 1), new Condition(ConditionKind.Support, 0, 3, 0, 1, 0),
                new Condition(ConditionKind.Temperature, 0, 0, 1, 10, 1), new Condition(ConditionKind.Temperature, 0, 2, 1, 10, 1) };
            With(hot).Analyse();
            Assert.Equal(1.0, hot.Deformations.Where((_, i) => i % 2 == 0).Max(), 4); // 10 long, 10 degrees, 0.01
            for (int i = 0; i < hot.ElementsNo; i++) Assert.Equal(0, hot.GetElementValue(ResultType.VonMises, i), 4);
        }

        // Expected values: layered elastic theory away from the axis, for two wheels with 360 between their centers.
        [Theory]
        [InlineData(false, 0.03)]
        [InlineData(true, 0.01)]
        public void TwoWheelsAgreeWithLayeredElasticTheory(bool quadratic, double tolerance)
        {
            var m = Sample("pavement");
            m.WheelSpacing = 360;
            m.QuadraticElements = quadratic;
            m.Analyse();
            var ex = m.GetCornerValues(ResultType.EpsilonX, out _, out _);
            var across = m.GetCornerValues(ResultType.EpsilonZ, out _, out _);
            var ez = m.GetCornerValues(ResultType.EpsilonY, out _, out _);
            var shear = m.GetCornerValues(ResultType.TauXY, out _, out _);
            var w = m.GetCornerValues(ResultType.Uy, out _, out _);

            // Value at a point on a layer border, seen from the layer whose elements lie above (+1) or below (-1) it.
            double At(double[] values, double x, double y, int side)
            {
                double value = 0, weight = 0;
                for (int i = 0; i < m.ElementsNo; i++)
                {
                    var e = m.Elements[i];
                    var n = new[] { m.Nodes[e.Node1 - 1], m.Nodes[e.Node2 - 1], m.Nodes[e.Node3 - 1] };
                    if ((n.Average(p => p.Y) - y) * side < 0) continue;
                    var on = Enumerable.Range(0, 3).Where(k => Math.Abs(n[k].Y - y) < 1e-9).ToArray();
                    if (on.Length != 2) continue;
                    double a = n[on[0]].X, b = n[on[1]].X, t = (x - a) / (b - a);
                    if (t < -1e-9 || t > 1 + 1e-9) continue;
                    value += values[i * 3 + on[0]] * (1 - t) + values[i * 3 + on[1]] * t;
                    weight++;
                }
                return value / weight;
            }
            void Check(string what, double expected, double actual)
                => Assert.True(Math.Abs(actual / expected - 1) < tolerance, $"{what}: {actual} instead of {expected}");

            foreach (double x in new[] { 0.0, 360 }) Check("deflection under a wheel", -1.04881, At(w, x, 0, -1));
            Check("deflection between", -1.07034, At(w, 180, 0, -1));
            if (!quadratic) return; // averages of constant strain are too coarse at a layer border
            Check("asphalt across, between", 266.79e-6, At(across, 180, -150, 1));
            Check("asphalt across, wheel", 251.10e-6, At(across, 0, -150, 1));
            Check("asphalt along, wheel", 162.87e-6, At(ex, 360, -150, 1));
                        Check("subgrade, between", -874.8e-6, At(ez, 180, -450, -1));
            Check("subgrade, wheel", -810.1e-6, At(ez, 0, -450, -1));
        }

        [Fact]
        public void TwoWheelsNeedLevelGroundOnBothSides()
        {
            var m = Sample("pavement");
            m.WheelSpacing = 7000;
            Assert.Throws<InvalidOperationException>(() => m.Analyse());
            Assert.False(m.HasResults);
            m.WheelSpacing = 0;
            m.Analyse();
        }

        [Theory]
        [InlineData(ProblemTypes.PlaneStress)]
        [InlineData(ProblemTypes.PlaneStrain)]
        public void QuadraticElementsBendExactly(ProblemTypes type)
        {
            // Pure bending: sigma x = -y on a beam from y = -1 to 1. The end load is linear, so it goes on the nodes by hand.
            const double e = 1000, nu = 0.3;
            var m = Meshed(0.9, Rect(0, -1, 6, 1));
            m.ProblemType = type;
            m.YoungModulus = e; m.PoissonRatio = nu;
            m.QuadraticElements = true;
            m.SetSupport(NodesWhere(m, n => n.X == 0), true, null);
            m.SetSupport(NodesWhere(m, n => n.X == 0 && n.Y == -1), true, true);
            var loads = new Dictionary<int, (double Fx, double Fy)>();
            foreach (var (a, b, _) in m.BoundaryEdges().Where(s => m.Nodes[s.A].X == 6 && m.Nodes[s.B].X == 6))
            {
                // linear traction: the ends take all of the moment, the middle node keeps none of its own here
                double ya = m.Nodes[a].Y, yb = m.Nodes[b].Y, l = Math.Abs(ya - yb);
                foreach (var (n, f) in new[] { (a, -l * (2 * ya + yb) / 6), (b, -l * (ya + 2 * yb) / 6) })
                {
                    loads.TryGetValue(n, out var old);
                    loads[n] = (old.Fx + f, 0);
                }
            }
            m.SetLoads(loads);
            m.Analyse();
            var sx = m.GetCornerValues(ResultType.SigmaX, out _, out _);
            for (int i = 0; i < m.ElementsNo; i++)
            {
                var t = m.Elements[i];
                int k = 0;
                foreach (int n in new[] { t.Node1 - 1, t.Node2 - 1, t.Node3 - 1 })
                {
                    if (m.Nodes[n].X < 3) Assert.Equal(-m.Nodes[n].Y, sx[i * 3 + k], 2); // away from the loaded end
                    k++;
                }
            }
        }

        [Theory]
        [InlineData(ProblemTypes.PlaneStress)]
        [InlineData(ProblemTypes.PlaneStrain)]
        [InlineData(ProblemTypes.Axisymmetric)]
        public void QuadraticElementsCarryUniformStressExactly(ProblemTypes type)
        {
            var m = Meshed(0.9, Rect(0, 0, 5, 4));
            m.ProblemType = type;
            m.Thickness = 2;
            m.QuadraticElements = true;
            m.Conditions = new[] { On(0, ConditionKind.Support, 0, 1), On(3, ConditionKind.Support, 1), On(2, ConditionKind.Pressure, -7) };
            m.Analyse();
            for (int i = 0; i < m.ElementsNo; i++)
            {
                Assert.Equal(7, m.GetElementValue(ResultType.SigmaY, i), 8);
                Assert.Equal(0, m.GetElementValue(ResultType.SigmaX, i), 8);
            }
            double area = type == ProblemTypes.Axisymmetric ? Math.PI * 25 : 10;
            Assert.Equal(-7 * area, m.Reactions.Where((_, i) => i % 2 == 1).Sum(), 6);
        }

        [Fact]
        public void QuadraticElementsAreFarMoreAccurateInATube()
        {
            // Lame: inner pressure p, sigma hoop at the inner face = p (b^2 + a^2) / (b^2 - a^2)
            double Error(bool quadratic)
            {
                var m = Ring(0.5, 2, 4, 2, On(0, ConditionKind.Support, 0, 1), On(2, ConditionKind.Support, 0, 1), On(3, ConditionKind.Pressure, 10));
                m.QuadraticElements = quadratic;
                m.Analyse();
                var hoop = m.GetCornerValues(ResultType.SigmaZ, out _, out _);
                double worst = 0;
                for (int i = 0; i < hoop.Length; i++)
                {
                    var e = m.Elements[i / 3];
                    if (m.Nodes[(i % 3 == 0 ? e.Node1 : i % 3 == 1 ? e.Node2 : e.Node3) - 1].X == 2) worst = Math.Max(worst, Math.Abs(hoop[i] / (10 * 20 / 12.0) - 1));
                }
                return worst;
            }
            double linear = Error(false), better = Error(true);
            Assert.True(better < 0.02 && better < linear / 5, $"{linear} -> {better}");
        }

        [Fact]
        public void QuadraticInfiniteEdgesAgreeWithBoussinesq()
        {
            const double q = 0.7, a = 1, e = 100, nu = 0.35;
            var m = Meshed(0.4, new[] { (0.0, -12.0), (12, -12), (12, 0), (a, 0), (0, 0) });
            m.ProblemType = ProblemTypes.Axisymmetric;
            m.QuadraticElements = true;
            m.YoungModulus = e; m.PoissonRatio = nu;
            m.Conditions = new[] { On(0, ConditionKind.Infinite, 1), On(1, ConditionKind.Infinite, 1), On(3, ConditionKind.Pressure, q) };
            m.Analyse();
            double deflection = -NodesWhere(m, n => n.X == 0 && n.Y == 0).Average(i => m.GetDeformationY(i));
            Assert.InRange(deflection / (2 * (1 - nu * nu) * q * a / e), 0.99, 1.01);
        }

        // Strains from layered elastic theory; the repetitions follow from the formula by hand.
        [Theory]
        [InlineData(0, 183.9e-6, 507.7e-6)]
        [InlineData(360, 266.79e-6, 874.8e-6)]
        public void PavementLifeFollowsFromTheLargestStrains(double spacing, double asphalt, double subgrade)
        {
            var m = Sample("pavement");
            m.WheelSpacing = spacing;
            Assert.Null(m.AsphaltStrain);
            m.Analyse();
            Assert.InRange(m.AsphaltStrain.Value.Strain / asphalt, 0.99, 1.01);
            Assert.InRange(m.SubgradeStrain.Value.Strain / subgrade, 0.99, 1.01);
            Assert.InRange(m.AsphaltStrain.Value.X, spacing / 2 - 30, spacing / 2 + 30);
            Assert.InRange(m.SubgradeStrain.Value.X, spacing / 2 - 60, spacing / 2 + 60);
            Assert.Null(m.AllowedRepetitions);

            m.AsphaltFatigue = new FatigueLaw(1e-6, 3);
            double byAsphalt = 1e-6 / Math.Pow(m.AsphaltStrain.Value.Strain, 3);
            Assert.Equal(1, m.AllowedRepetitions.Value / byAsphalt, 9);
            m.SubgradeFatigue = new FatigueLaw(1e-10, 4);
            double bySubgrade = 1e-10 / Math.Pow(m.SubgradeStrain.Value.Strain, 4);
            Assert.Equal(1, m.AllowedRepetitions.Value / Math.Min(byAsphalt, bySubgrade), 9);
            Assert.Contains("Allowed load repetitions", m.Report());
        }

        [Fact]
        public void FatigueConstantsKeepTheResults()
        {
            var editor = new ModelEditor();
            editor.Open(Sample("pavement"));
            editor.Model.Analyse();
            editor.Apply(m => m.AsphaltFatigue = new FatigueLaw(2, 3), keepResults: true);
            Assert.True(editor.Model.HasResults);
            editor.Apply(m => m.Thickness = 2);
            Assert.False(editor.Model.HasResults);
            Assert.True(double.IsPositiveInfinity(new FatigueLaw(2, 3).Repetitions(-1e-5)));
            editor.Model.SubgradeFatigue = new FatigueLaw(-1, 3);
            Assert.Throws<InvalidOperationException>(() => editor.Model.ValidateMaterial());
        }

        // Creep of a bar with E(t) = e * (1 - share + share * exp(-t / time)) under unit stress.
        private static double Creep(double e, double share, double time, double t)
            => t < 0 ? 0 : (1 - share * Math.Exp(-(1 - share) * t / time)) / (1 - share) / e;

        [Theory]
        [InlineData(ProblemTypes.PlaneStress, false, 1)]
        [InlineData(ProblemTypes.PlaneStrain, true, 1000)]
        [InlineData(ProblemTypes.Axisymmetric, true, 0.001)]
        public void ViscoelasticLayersCreepAndRecoverAsInTheory(ProblemTypes type, bool quadratic, double unit)
        {
            // a viscoelastic layer on an elastic one, no Poisson effect: the same stress everywhere
            const double p = 6, share = 0.8;
            double time = 2 * unit, unload = 3 * unit;
            var m = new Model
            {
                YoungModulus = 1000, PoissonRatio = 0, MeshSize = 1, ProblemType = type, QuadraticElements = quadratic,
                Contours = new[] { Rect(0, 0, 4, 6) }, Layers = new[] { new Layer(4, 200, 0) },
                Relaxation = new[] { new PronyTerm(share, time) }, AnalysisTime = 20 * unit, LoadDuration = unload,
                Conditions = new[] { On(0, ConditionKind.Support, 1, 1), On(2, ConditionKind.Pressure, p) }
            };
            MeshGenerator.Generate(m);
            m.Analyse();

            int top = NodesWhere(m, n => n.Y == 6)[0];
            double atOnce = p * (2.0 / 1000 + 4.0 / 200);
            foreach (var step in m.TimeSteps)
            {
                double creep = Creep(1000, share, time, step.Time) - (step.IsLoaded ? 0 : Creep(1000, share, time, step.Time - unload));
                double expected = p * (2 * creep + (step.IsLoaded ? 4.0 / 200 : 0));
                Assert.InRange(-step.Deformations[2 * top + 1] - expected, -0.002 * atOnce, 0.002 * atOnce);
                Assert.All(Enumerable.Range(0, m.ElementsNo * 3), k => Assert.Equal(step.IsLoaded ? -p : 0, step.CornerStresses[k * 4 + 1], 8));
            }
            Assert.Equal(20, m.TimeSteps[^1].Time / unit, 9);
            Assert.Equal(unload / unit, m.TimeSteps[m.CurrentStep].Time / unit, 9); // shown first: the end of the loading
            Assert.True(m.TimeSteps[m.CurrentStep].IsLoaded);
        }

        [Fact]
        public void ViscoelasticStressMovesOverToTheElasticPart()
        {
            // at first and at the end the body is elastic, with the full and with the remaining stiffness
            Model Slab(double e, params PronyTerm[] terms)
            {
                var m = new Model
                {
                    YoungModulus = e, PoissonRatio = 0.35, MeshSize = 1, ProblemType = ProblemTypes.PlaneStrain, QuadraticElements = true,
                    Contours = new[] { Rect(0, 0, 10, 4) }, Layers = new[] { new Layer(2, 300, 0.3) }, Relaxation = terms, AnalysisTime = 1000,
                    Conditions = new[] { On(0, ConditionKind.Support, 1, 1), On(1, ConditionKind.Force, 5, 2) }
                };
                MeshGenerator.Generate(m);
                m.Analyse();
                return m;
            }
            var m = Slab(4000, new PronyTerm(0.5, 0.1), new PronyTerm(0.4, 5));
            Same(Slab(4000).TimeSteps[0], m.TimeSteps[0], 1e-9);
            Same(Slab(400).TimeSteps[0], m.TimeSteps[^1], 1e-3);

            static void Same(TimeStep expected, TimeStep actual, double tolerance)
            {
                foreach (var (a, b) in new[] { (expected.Deformations, actual.Deformations), (expected.CornerStresses, actual.CornerStresses),
                    (expected.CornerStrains, actual.CornerStrains), (expected.Reactions, actual.Reactions) })
                {
                    double limit = tolerance * a.Max(Math.Abs);
                    for (int i = 0; i < a.Length; i++) Assert.InRange(b[i] - a[i], -limit, limit);
                }
            }
        }

        // Layered elastic theory with the correspondence principle: deflection, strain at the bottom of the asphalt
        // and at the top of the subgrade on the axis, loaded for one second.
        [Fact]
        public void ViscoelasticPavementAgreesWithTheory()
        {
            var m = Sample("pavement-viscoelastic");
            m.Analyse();
            int surface = NodesWhere(m, n => n.X == 0 && n.Y == 0)[0];
            Check(0, true, 0.51006, 121.91, -394.20);
            Check(0.01, true, 0.52810, 134.69, -419.76);
            Check(0.1, true, 0.56291, 161.30, -469.49);
            Check(1, true, 0.61811, 207.72, -547.85);
            Check(1.1, false, 0.05820, 49.03, -82.54);
            Check(2, false, 0.02341, 20.54, -32.45);
            Check(10, false, 0.00411, 3.44, -5.18);

            void Check(double time, bool loaded, double w, double asphalt, double subgrade)
            {
                // between the two nearest steps
                int next = Array.FindIndex(m.TimeSteps, s => s.IsLoaded == loaded && s.Time >= time * (1 - 1e-9));
                int last = Math.Max(next - 1, 0);
                double t0 = m.TimeSteps[last].Time, t1 = m.TimeSteps[next].Time, part = t1 > t0 ? (time - t0) / (t1 - t0) : 1;
                double At(Func<double> value)
                {
                    m.ShowTimeStep(last);
                    double before = value();
                    m.ShowTimeStep(next);
                    return before + part * (value() - before);
                }
                // 1% of the value, or of the largest one where little is left
                Assert.InRange(-At(() => m.GetDeformationY(surface)) - w, -0.006, 0.006);
                Assert.InRange(At(() => m.AsphaltStrain.Value.Strain) * 1e6 - asphalt, -2, 2);
                Assert.InRange(-At(() => m.SubgradeStrain.Value.Strain) * 1e6 - subgrade, -5, 5);
            }
        }

        [Theory]
        [InlineData(0.5, 0.5, 1)] // nothing would hold in the end
        [InlineData(-0.1, 0.5, 1)]
        [InlineData(0.1, 0.5, 0)]
        public void BadRelaxationIsRejected(double share1, double share2, double time)
        {
            var terms = new[] { new PronyTerm(share1, 1), new PronyTerm(share2, time) };
            Assert.Throws<InvalidOperationException>(() => new Model { Relaxation = terms }.ValidateMaterial());
            Assert.Throws<InvalidOperationException>(() => new Model { Layers = new[] { new Layer(0, 1, 0) { Relaxation = terms } } }.ValidateMaterial());
        }

        private static Condition Warm(int edge, double temperature) => On(edge, ConditionKind.Temperature, temperature, 1);

        private static Model Heated(bool quadratic, ProblemTypes type, (double, double)[] shape, double size, params Condition[] conditions)
        {
            var m = Meshed(size, shape);
            (m.QuadraticElements, m.ProblemType, m.Conditions, m.YoungModulus, m.PoissonRatio) = (quadratic, type, conditions, 1000, 0.3);
            m.Thermal = new Thermal(2, 0, 1e-3, 0, 0, 0);
            return m;
        }

        [Theory]
        [InlineData(ProblemTypes.PlaneStress, false)]
        [InlineData(ProblemTypes.PlaneStrain, false)]
        [InlineData(ProblemTypes.Axisymmetric, false)]
        [InlineData(ProblemTypes.PlaneStress, true)]
        [InlineData(ProblemTypes.PlaneStrain, true)]
        [InlineData(ProblemTypes.Axisymmetric, true)]
        public void EvenlyHeatedBodyExpandsExactly(ProblemTypes type, bool quadratic)
        {
            // from 10 to 30 degrees on two edges; no heat leaves through the others
            var m = Heated(quadratic, type, Rect(0, 0, 4, 3), 0.8, Warm(2, 30), Warm(1, 30), On(0, ConditionKind.Support, 0, 1), On(3, ConditionKind.Support, 1));
            m.InitialTemperature = 10;
            m.Analyse();

            bool plane = type == ProblemTypes.PlaneStrain; // held between two walls in the third direction
            double strain = 0.02 * (plane ? 1.3 : 1);
            for (int i = 0; i < m.NodesNo; i++)
            {
                Assert.Equal(30, m.Temperatures[i], 9);
                Assert.Equal(strain * m.Nodes[i].X, m.GetDeformationX(i), 9);
                Assert.Equal(strain * m.Nodes[i].Y, m.GetDeformationY(i), 9);
            }
            for (int i = 0; i < m.ElementsNo * 3; i++)
            {
                foreach (int k in new[] { 0, 1, 2 }) Assert.Equal(0, m.CornerStresses[i * 4 + k], 7);
                Assert.Equal(plane ? -20 : 0, m.CornerStresses[i * 4 + 3], 7);
                Assert.Equal(strain, m.CornerStrains[i * 4], 9);
                Assert.Equal(plane ? 0 : 0.02, m.CornerStrains[i * 4 + 3], 9);
            }
        }

        [Fact]
        public void HotTubeAgreesWithTimoshenko()
        {
            // steady heat flow from the hot inside to the outside, ends held
            const double a = 1, b = 3, hot = 50;
            var m = Heated(true, ProblemTypes.Axisymmetric, Rect(a, 0, b, 0.5), 0.1, Warm(3, hot), Warm(1, 0),
                On(0, ConditionKind.Support, 0, 1), On(2, ConditionKind.Support, 0, 1));
            m.Analyse();

            double log = Math.Log(b / a), scale = 1000 * 1e-3 * hot / (2 * 0.7 * log), ring = a * a / (b * b - a * a) * log;
            double[] radial = m.GetCornerValues(ResultType.SigmaX, out _, out _), hoop = m.GetCornerValues(ResultType.SigmaZ, out _, out _);
            for (int i = 0; i < radial.Length; i++)
            {
                var e = m.Elements[i / 3];
                int n = new[] { e.Node1, e.Node2, e.Node3 }[i % 3] - 1;
                double r = m.Nodes[n].X, fall = Math.Log(b / r);
                Assert.InRange(m.Temperatures[n] - hot * fall / log, -0.003 * hot, 0.003 * hot);
                Assert.InRange(radial[i] - scale * (-fall - ring * (1 - b * b / (r * r))), -0.02 * scale, 0.02 * scale);
                Assert.InRange(hoop[i] - scale * (1 - fall - ring * (1 + b * b / (r * r))), -0.02 * scale, 0.02 * scale);
            }
        }

        [Fact]
        public void TemperatureFallsMoreInTheLayerThatConductsLess()
        {
            var m = new Model
            {
                MeshSize = 1, Contours = new[] { Rect(0, 0, 4, 10) }, Conditions = new[] { Warm(2, 50), Warm(0, 0), On(0, ConditionKind.Support, 1, 1) },
                Thermal = new Thermal(3, 0, 0, 0, 0, 0), Layers = new[] { new Layer(6, 100, 0.3) { Thermal = new Thermal(1, 0, 0, 0, 0, 0) } }
            };
            MeshGenerator.Generate(m);
            m.Analyse();
            double flow = 50 / (4 / 3.0 + 6); // resistances in series
            for (int i = 0; i < m.NodesNo; i++)
                Assert.Equal(Math.Min(flow * m.Nodes[i].Y, 50 - flow * (10 - m.Nodes[i].Y) / 3), m.Temperatures[i], 8);

            m.Layers = new[] { new Layer(6, 100, 0.3) };
            Assert.Throws<InvalidOperationException>(() => m.Analyse());
        }

        // Temperature at the insulated end of a slab of thickness 1 and diffusivity 1 whose other side jumps from 0 to 1.
        private static double SlabEnd(double t)
        {
            if (t < 0.005) return 0;
            double sum = 0;
            for (int n = 0; n < 60; n++)
                sum += (n % 2 == 0 ? 1 : -1) * Math.Exp(-(2 * n + 1) * (2 * n + 1) * Math.PI * Math.PI * t / 4) / (2 * n + 1);
            return 1 - 4 / Math.PI * sum;
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void StressOfAHeatingViscoelasticSlabAgreesWithTheory(bool quadratic)
        {
            // Held sideways, free upwards, no Poisson effect: every point is on its own, so its stress is one integral over time.
            const double rise = 40, share = 0.9, time = 1, e = 1000, alpha = 1e-3;
            var m = Heated(quadratic, ProblemTypes.PlaneStress, Rect(0, 0, 0.3, 1), 0.05, Warm(2, rise),
                On(0, ConditionKind.Support, 1, 1), On(1, ConditionKind.Support, 1), On(3, ConditionKind.Support, 1));
            m.PoissonRatio = 0;
            m.Thermal = new Thermal(3, 3, alpha, 2, 100, 0);
            m.Relaxation = new[] { new PronyTerm(share, time) };
            m.AnalysisTime = 1.5;
            m.Analyse();

            double Exact(double end)
            {
                const int n = 3000;
                double own = 0, stress = 0, before = 0, memory = 0;
                for (int i = 1; i <= n; i++)
                {
                    double now = rise * SlabEnd(end * i / n), mean = (now + before) / 2;
                    own = end / n / m.Thermal.Shift(mean);
                    double change = -e * alpha * (now - before);
                    memory = memory * Math.Exp(-own / time) + share * change * Math.Exp(-own / time / 2);
                    stress += (1 - share) * change;
                    before = now;
                }
                return stress + memory;
            }
            int corner = Enumerable.Range(0, m.ElementsNo * 3).First(i =>
            {
                var el = m.Elements[i / 3];
                return m.Nodes[new[] { el.Node1, el.Node2, el.Node3 }[i % 3] - 1].Y == 0;
            });
            int node = NodesWhere(m, n => n.Y == 0)[0];
            double largest = 0;
            for (int s = 0; s < m.TimeSteps.Length; s += 4)
            {
                m.ShowTimeStep(s);
                double t = m.TimeSteps[s].Time, exact = t == 0 ? 0 : Exact(t);
                largest = Math.Max(largest, Math.Abs(exact));
                Assert.InRange(m.Temperatures[node] - rise * SlabEnd(t), -0.01 * rise, 0.01 * rise);
                Assert.InRange(m.GetCornerValues(ResultType.SigmaX, out _, out _)[corner] - exact, -0.15, 0.15);
            }
            Assert.InRange(largest, 15, 25); // 40 without relaxation, so the limit above is 1%
        }

        [Fact]
        public void WarmMaterialCreepsFaster()
        {
            Model Bar(double temperature, double time)
            {
                var m = Heated(true, ProblemTypes.PlaneStrain, Rect(0, 0, 2, 2), 0.7, On(0, ConditionKind.Support, 1, 1), On(2, ConditionKind.Pressure, 5));
                m.InitialTemperature = temperature;
                m.Thermal = new Thermal(0, 0, 1e-3, 10, 100, 20);
                m.Relaxation = new[] { new PronyTerm(0.8, time) };
                m.AnalysisTime = 5;
                m.Analyse();
                return m;
            }
            Model warm = Bar(45, 2), same = Bar(20, 2 * Math.Pow(10, -10 * 25 / 125.0)), cold = Bar(-5, 2);
            for (int i = 0; i < warm.Deformations.Length; i++) Assert.Equal(same.Deformations[i], warm.Deformations[i], 10);
            Assert.True(cold.TimeSteps[^1].LargestDisplacement < 0.5 * warm.TimeSteps[^1].LargestDisplacement);
            Assert.Throws<InvalidOperationException>(() => Bar(-80, 2)); // the WLF equation ends here
        }

        [Fact]
        public void TwoWheelsAllowTemperatureInDepthOnly()
        {
            var m = Sample("pavement-viscoelastic");
            m.WheelSpacing = 360;
            m.AnalysisTime = 0.01;
            m.Thermal = new Thermal(1, 0, 0, 10, 100, 20);
            m.InitialTemperature = 20;
            m.Layers = m.Layers.Select(l => l with { Thermal = new Thermal(1, 0, 0, 0, 0, 0) }).ToArray();
            m.Conditions = m.Conditions.Append(Warm(3, 40)).Append(Warm(2, 40)).Append(Warm(0, 20)).ToArray();
            m.Analyse();
            Assert.Equal(40, m.Temperatures.Max(), 9);

            m.Thermal = m.Thermal with { Expansion = 1e-5 };
            Assert.Throws<InvalidOperationException>(() => m.Analyse());
            m.Thermal = m.Thermal with { Expansion = 0 };
            m.Conditions = m.Conditions.Append(Warm(1, 20)).ToArray();
            Assert.Throws<InvalidOperationException>(() => m.Analyse());
        }

        private static readonly TimeCurve Pulses = new TimeCurve("wheel pass", 5, new[] { (0.0, 0.0), (0.5, 1.0), (1.0, 1.0), (1.0, 0.25), (2.0, 0.0) });

        [Fact]
        public void TimeCurveJumpsHoldsAndRepeats()
        {
            foreach (double start in new[] { 0, 5, 5000.0 })
            {
                Assert.Equal(0.5, Pulses.At(start + 0.25, true), 9);
                Assert.Equal((1.0, 0.25), (Pulses.At(start + 1, false), Pulses.At(start + 1, true)));
                Assert.Equal(0, Pulses.At(start + 4, true));
            }
            var saw = new TimeCurve("", 0.1, new[] { (0.02, 3.0), (0.1, 7.0) });
            Assert.Equal((3.0, 7.0, 3.0), (saw.At(0, true), saw.At(0.1 * 3, false), saw.At(0.1 * 3, true)));
            Assert.Equal(7, (saw with { Period = 0 }).At(9, true));
            Assert.Throws<InvalidOperationException>(() => (saw with { Period = 0.05 }).Validate());
            Assert.Throws<InvalidOperationException>(() => (saw with { Points = new[] { (1.0, 0.0), (0.5, 0.0) } }).Validate());
        }

        [Theory]
        [InlineData(ProblemTypes.PlaneStress, false)]
        [InlineData(ProblemTypes.PlaneStrain, true)]
        [InlineData(ProblemTypes.Axisymmetric, true)]
        public void RepeatedLoadOnViscoelasticBodyAgreesWithTheory(ProblemTypes type, bool quadratic)
        {
            const double p = 6, share = 0.8, time = 2, e = 1000, lambda = (1 - share) / time;
            var m = new Model
            {
                YoungModulus = e, PoissonRatio = 0, MeshSize = 2, ProblemType = type, QuadraticElements = quadratic, Contours = new[] { Rect(0, 0, 4, 1) },
                Relaxation = new[] { new PronyTerm(share, time) }, AnalysisTime = 52, Curves = new[] { Pulses },
                Conditions = new[] { On(0, ConditionKind.Support, 1, 1), On(2, ConditionKind.Pressure, p) with { Curve = 1 } }
            };
            MeshGenerator.Generate(m);
            m.Analyse();

            // the creep after a sudden load, and its integral: the creep under a load that grows evenly
            double Sudden(double t) => t < 0 ? 0 : (1 - share * Math.Exp(-lambda * t)) / (1 - share) / e;
            double Growing(double t) => t < 0 ? 0 : (t - share * (1 - Math.Exp(-lambda * t)) / lambda) / (1 - share) / e;
            int top = NodesWhere(m, n => n.Y == 1)[0];
            double largest = 0, worst = 0;
            foreach (var step in m.TimeSteps)
            {
                double u = 0;
                for (double s = 0; s <= step.Time; s += 5)
                {
                    double t = step.Time - s;
                    u += 2 * Growing(t) - 2 * Growing(t - 0.5) - 0.25 * Growing(t - 1) + 0.25 * Growing(t - 2);
                    if (t > 1 || (t == 1 && Math.Abs(step.CornerStresses[1]) < 0.5 * p)) u -= 0.75 * Sudden(t - 1);
                }
                largest = Math.Max(largest, p * u);
                worst = Math.Max(worst, Math.Abs(-step.Deformations[2 * top + 1] - p * u));
            }
            Assert.InRange(worst / largest, 0, 0.005);
            Assert.Equal(52, m.TimeSteps[^1].Time);
        }

        [Fact]
        public void EachLoadFollowsItsOwnCurve()
        {
            // elastic: at every moment the sum of the two loads, each times its factor
            var m = Meshed(1, Rect(0, 0, 6, 2));
            Model With(params Condition[] conditions)
            {
                var one = m.Snapshot();
                one.Conditions = conditions.Prepend(On(3, ConditionKind.Support, 1, 1)).ToArray();
                one.Analyse();
                return one;
            }
            m.Curves = new[] { Pulses, new TimeCurve("ramp", 0, new[] { (0.0, 0.0), (7.0, 1.0) }) };
            Condition push = On(1, ConditionKind.Force, 5, 1), press = On(2, ConditionKind.Pressure, 3);
            Model a = With(push), b = With(press);
            Assert.Throws<InvalidOperationException>(() => With(push with { Curve = 1 })); // no analysis time

            m.AnalysisTime = 12;
            var both = With(push with { Curve = 1 }, press with { Curve = 2 });
            Assert.True(both.TimeSteps.Length > 20);
            Assert.Equal(both.TimeSteps.Max(s => s.LargestDisplacement), both.TimeSteps[both.CurrentStep].LargestDisplacement);
            for (int s = 0; s < both.TimeSteps.Length; s++)
            {
                var step = both.TimeSteps[s];
                bool after = s == 0 || both.TimeSteps[s - 1].Time == step.Time;
                double fa = Pulses.At(step.Time, after), fb = Math.Min(step.Time / 7, 1);
                for (int i = 0; i < step.Deformations.Length; i++)
                {
                    Assert.Equal(fa * a.Deformations[i] + fb * b.Deformations[i], step.Deformations[i], 9);
                    Assert.Equal(fa * a.Reactions[i] + fb * b.Reactions[i], step.Reactions[i], 7);
                }
            }
            int node = NodesWhere(both, n => n.X == 6)[0];
            both.ShowTimeStep(7);
            Assert.Equal(both.GetDeformationY(node), both.History(ResultType.Uy, node)[7].Value);
            int corner = Enumerable.Range(0, both.ElementsNo * 3).First(i => new[] { both.Elements[i / 3].Node1, both.Elements[i / 3].Node2, both.Elements[i / 3].Node3 }[i % 3] == node + 1);
            Assert.Equal(both.GetCornerValues(ResultType.VonMises, out _, out _)[corner], both.History(ResultType.VonMises, node)[7].Value, 9);
        }

        [Fact]
        public void DailyTemperatureFadesWithDepthAsInTheory()
        {
            // 15 +- 10 degrees at the surface of deep ground; the wave gets smaller and later with depth
            const double day = 24, diffusivity = 0.5, amplitude = 10;
            double depth = Math.Sqrt(2 * diffusivity * day / (2 * Math.PI));
            var m = Heated(false, ProblemTypes.PlaneStrain, Rect(0, -8 * depth, 0.5, 0), 0.25, Warm(2, 15 + amplitude) with { Curve = 1 }, On(0, ConditionKind.Support, 1, 1));
            m.InitialTemperature = 15;
            m.Thermal = new Thermal(diffusivity * 2, 2, 0, 0, 0, 0);
            m.Curves = new[] { TimeCurve.Sine("day", day) };
            m.AnalysisTime = 4 * day;
            m.Analyse();
            Assert.Equal(4 * day, m.TimeSteps[^1].Time, 9);
            foreach (var step in m.TimeSteps.Where(s => s.Time >= 3 * day))
                for (int i = 0; i < m.NodesNo; i++)
                {
                    double x = -m.Nodes[i].Y / depth;
                    double exact = 15 + amplitude * Math.Exp(-x) * Math.Sin(2 * Math.PI * step.Time / day - x);
                    Assert.InRange(step.Temperatures[i] - exact, -0.02 * amplitude, 0.02 * amplitude);
                }
        }

        [Fact]
        public void SteadyTemperatureFollowsItsCurveAtOnce()
        {
            var m = Heated(true, ProblemTypes.PlaneStress, Rect(0, 0, 4, 3), 1.5, Warm(2, 30) with { Curve = 1 }, On(0, ConditionKind.Support, 0, 1), On(3, ConditionKind.Support, 1));
            m.InitialTemperature = 10;
            m.Curves = new[] { Pulses };
            m.AnalysisTime = 7;
            m.Analyse();
            for (int s = 0; s < m.TimeSteps.Length; s++)
            {
                var step = m.TimeSteps[s];
                double rise = 20 * Pulses.At(step.Time, s == 0 || m.TimeSteps[s - 1].Time == step.Time);
                for (int i = 0; i < m.NodesNo; i++)
                {
                    Assert.Equal(10 + rise, step.Temperatures[i], 8);
                    Assert.Equal(1e-3 * rise * m.Nodes[i].Y, step.Deformations[2 * i + 1], 8);
                }
            }
        }

        [Fact]
        public void ManyRepetitionsKeepTheCornersOnly()
        {
            var m = Meshed(2, Rect(0, 0, 12, 6));
            m.ResultMemory = 0; // room for 50 moments
            m.Curves = new[] { new TimeCurve("on and off", 1, new[] { (0.0, 1.0), (0.5, 1.0), (0.5, 0.0) }) };
            m.Conditions = new[] { On(0, ConditionKind.Support, 1, 1), On(2, ConditionKind.Pressure, 1) with { Curve = 1 } };
            m.AnalysisTime = 12;
            m.Analyse();
            Assert.Equal(4 * 12, m.TimeSteps.Length);
            Assert.All(m.TimeSteps, s => Assert.Equal(0, s.Time * 2 % 1, 6));
            m.AnalysisTime = 13;
            Assert.Throws<InvalidOperationException>(() => m.Analyse());
        }

        [Fact]
        public void PulsesHaveTheirShapeAndAddUp()
        {
            foreach (var (shape, quarter, area) in new[] { (PulseShape.Haversine, 0.5, 0.5), (PulseShape.HalfSine, Math.Sqrt(0.5), 2 / Math.PI), (PulseShape.Triangle, 0.5, 0.5), (PulseShape.Trapezoid, 1, 0.75), (PulseShape.Block, 1, 1.0) })
            {
                var one = TimeCurve.Pulses("", shape, 0.1, new[] { 0.0 }, new[] { 2.0 }, 1);
                Assert.Equal(2 * quarter, one.At(0.025, true), 8);
                Assert.Equal(2, one.At(1.05, true), 8);
                Assert.Equal(0, one.At(0.5, true), 8);
                Assert.Equal(0, one.At(0, false), 8);
                Assert.InRange(one.Points.Zip(one.Points.Skip(1)).Sum(p => (p.Second.Time - p.First.Time) * (p.First.Factor + p.Second.Factor) / 2) / (0.2 * area), 0.99, 1.0001);

                // two axles so near that their pulses overlap
                var both = TimeCurve.Pulses("", shape, 0.1, new[] { 0.3, 0.36 }, new[] { 1, 0.5 }, 0);
                TimeCurve first = TimeCurve.Pulses("", shape, 0.1, new[] { 0.3 }, new[] { 1.0 }, 0), second = TimeCurve.Pulses("", shape, 0.1, new[] { 0.36 }, new[] { 0.5 }, 0);
                foreach (double t in new[] { 0.1, 0.3, 0.31, 0.36, 0.377, 0.4, 0.45, 0.46, 0.7 })
                    foreach (bool after in new[] { false, true }) Assert.Equal(first.At(t, after) + second.At(t, after), both.At(t, after), 7);
            }
            Assert.Throws<InvalidOperationException>(() => TimeCurve.Pulses("", PulseShape.Block, 0, new[] { 0.0 }, new[] { 1.0 }, 0));
            Assert.Throws<InvalidOperationException>(() => TimeCurve.Pulses("", PulseShape.Block, 1, new[] { 0.0, 2 }, new[] { 1.0 }, 0));
            Assert.Throws<InvalidOperationException>(() => TimeCurve.Pulses("", PulseShape.Block, 1, new[] { 0.0 }, new[] { 1.0 }, 0.5));
        }

        [Fact]
        public void TimeCurvesAreSavedAndReplaced()
        {
            var m = Meshed(2, Rect(0, 0, 10, 10));
            m.Curves = new[] { Pulses, TimeCurve.Sine("day", 24) };
            m.Conditions = new[] { On(0, ConditionKind.Force, 1, 2) with { Curve = 2 }, On(1, ConditionKind.Pressure, 3) with { Curve = 1 }, On(2, ConditionKind.Pressure, 4) };
            var text = new StringWriter();
            m.Write(text);
            var back = Model.Load(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(text.ToString())), e => throw e);
            Assert.Equal(m.Conditions, back.Conditions);
            Assert.Equal(m.Curves.Select(c => (c.Name, c.Period)), back.Curves.Select(c => (c.Name, c.Period)));
            for (int i = 0; i < 2; i++) Assert.Equal(m.Curves[i].Points, back.Curves[i].Points);

            back.SetCurves(new[] { (-1, Pulses with { Name = "new" }), (1, back.Curves[1]) }); // the first one is deleted
            Assert.Equal(new[] { 2, 0, 0 }, back.Conditions.Select(c => c.Curve));
        }

        [Fact]
        public void ElementTypeAndWheelsAreSaved()
        {
            var m = Meshed(2, Rect(0, 0, 10, 10));
            m.QuadraticElements = true;
            m.WheelSpacing = 3.5;
            m.InitialTemperature = -4.5;
            m.Thermal = new Thermal(1.2, 2.3e6, 2.5e-5, 19, 92.5, 20);
            m.AnalysisTime = 12.5;
            m.LoadDuration = 0.75;
            m.Relaxation = new[] { new PronyTerm(0.3, 0.02), new PronyTerm(0.25, 40) };
            m.Layers = new[] { new Layer(0.5, 10, 0.3), new Layer(0.25, 5, 0.3) { Thermal = new Thermal(3, 0, 0, 0, 0, 0), Relaxation = new[] { new PronyTerm(0.5, 3) } } };
            m.AsphaltFatigue = new FatigueLaw(1.5e-7, 3.25);
            m.SubgradeFatigue = new FatigueLaw(2, 4);
            var text = new StringWriter();
            m.Write(text);
            var back = Model.Load(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(text.ToString())), e => throw e);
            Assert.True(back.QuadraticElements);
            Assert.Equal(3.5, back.WheelSpacing);
            Assert.Equal(-4.5, back.InitialTemperature);
            Assert.Equal(m.Thermal, back.Thermal);
            Assert.Equal(default, back.Layers[0].Thermal);
            Assert.Equal(m.Layers[1].Thermal, back.Layers[1].Thermal);
            Assert.Equal((12.5, 0.75), (back.AnalysisTime, back.LoadDuration));
            Assert.Equal(m.Relaxation, back.Relaxation);
            Assert.Empty(back.Layers[0].Relaxation);
            Assert.Equal(m.Layers[1].Relaxation, back.Layers[1].Relaxation);
            Assert.Equal(m.AsphaltFatigue, back.AsphaltFatigue);
            Assert.Equal(m.SubgradeFatigue, back.SubgradeFatigue);
        }

        [Fact]
        public void ClockwiseElementsAreSolvedToo()
        {
            var m = Sample("coarse");
            m.Elements = m.Elements.Select(e => new TriangleElement(e.ElementNo, e.Node1, e.Node3, e.Node2)).ToArray();
            m.Analyse();
            Assert.Equal(1.8643115912, m.Deformations.Max(Math.Abs), 8);
        }

        [Theory]
        [InlineData(0, 0)]
        [InlineData(1, 0)]
        [InlineData(1, 2)]
        public void MechanismIsReported(int supportedNodes, int refinements)
        {
            var m = Sample("smallrect");
            m.Supports = Array.Empty<Support>();
            m.SetSupport(Enumerable.Range(0, supportedNodes).ToList(), true, true); // can still rotate
            for (int i = 0; i < refinements; i++) m = Refined(m);
            Assert.Throws<InvalidOperationException>(() => m.Analyse());
            Assert.False(m.HasResults);
        }

        [Theory]
        [InlineData(0)]
        [InlineData(3)]
        [InlineData(0.9)]
        public void MeshFillsTheShapeWithGoodTriangles(double size)
        {
            var hole = Circle(50, 25, 10);
            var m = Meshed(size, Rect(0, 0, 100, 50), hole);
            double holeArea = 0.5 * 32 * 100 * Math.Sin(2 * Math.PI / 32);
            Assert.Equal(5000 - holeArea, Area(m), 6);

            foreach (var e in m.Elements)
            {
                var p = new[] { m.Nodes[e.Node1 - 1], m.Nodes[e.Node2 - 1], m.Nodes[e.Node3 - 1] };
                for (int i = 0; i < 3; i++)
                {
                    var a = p[i]; var b = p[(i + 1) % 3]; var c = p[(i + 2) % 3];
                    double angle = Math.Atan2(CsTriangle.SignedDoubleArea(a, b, c),
                        (b.X - a.X) * (c.X - a.X) + (b.Y - a.Y) * (c.Y - a.Y)) * 180 / Math.PI;
                    Assert.True(angle > 20, $"angle {angle}");
                }
            }
        }

        [Fact]
        public void RandomShapesAreMeshedCompletely()
        {
            for (int seed = 0; seed < 150; seed++)
            {
                var random = new Random(seed);
                int n = random.Next(3, 14);
                double offset = seed % 3 == 0 ? 1e4 : 0;
                // star-shaped, so it never crosses itself; may have very sharp corners
                var shape = Enumerable.Range(0, n).Select(i =>
                {
                    double t = 2 * Math.PI * (i + 0.6 * random.NextDouble()) / n, r = 10 + 90 * random.NextDouble();
                    return (offset + r * Math.Cos(t), offset + r * Math.Sin(t));
                }).ToArray();
                double area = Math.Abs(shape.Select((p, i) =>
                {
                    var q = shape[(i + 1) % n];
                    return (p.Item1 - offset) * (q.Item2 - offset) - (q.Item1 - offset) * (p.Item2 - offset);
                }).Sum()) / 2;

                var m = Meshed(0, shape);
                Assert.True(Math.Abs(Area(m) / area - 1) < 1e-6, $"seed {seed}: {Area(m)} instead of {area}");
                Assert.True(m.ElementsNo < 20000, $"seed {seed}: {m.ElementsNo} elements");
            }
        }

        [Fact]
        public void BadOutlinesAreRejected()
        {
            Assert.Throws<InvalidOperationException>(() => Meshed(1, new[] { (0.0, 0.0), (10, 10), (10, 0), (0, 10) }));
            Assert.Throws<InvalidOperationException>(() => Meshed(1, Rect(0, 0, 10, 10), Rect(5, 5, 15, 15)));
            Assert.Throws<InvalidOperationException>(() => Meshed(1, new[] { (0.0, 0.0), (10, 0), (5, 0) }));
            Assert.Throws<InvalidOperationException>(() => Meshed(1e-6, Rect(0, 0, 10, 10)));
        }

        [Fact]
        public void RemeshingKeepsSupportsAndLoads()
        {
            var m = Meshed(2, Rect(0, 0, 10, 10));
            m.SetSupport(NodesWhere(m, n => n.X == 0), true, true);
            m.DistributeLoad(NodesWhere(m, n => n.X == 10), 0, -100);

            foreach (double size in new[] { 0.5, 3 })
            {
                m.MeshSize = size;
                MeshGenerator.Generate(m);
                Assert.Equal(NodesWhere(m, n => n.X == 0), m.Supports.Select(s => s.NodeNo - 1).OrderBy(i => i));
                Assert.Equal(-100, m.PointLoads.Sum(l => l.Fy), 9);
                Assert.All(m.PointLoads, l => Assert.Equal(10, m.Nodes[l.NodeNo - 1].X));
            }
        }

        [Fact]
        public void SupportsAndLoadsFollowAMovedEdge()
        {
            var m = Meshed(2, Rect(0, 0, 10, 10));
            m.SetSupport(NodesWhere(m, n => n.X == 0), true, true);
            m.DistributeLoad(NodesWhere(m, n => n.X == 10), 0, -100);
            MeshGenerator.Generate(m, new[] { new[] { (-6.0, 0.0), (10, 0), (18, 10), (0, 10) } });

            bool OnLeft(Node n) => Math.Abs(n.X + 6 - 0.6 * n.Y) < 1e-9;
            Assert.Equal(NodesWhere(m, OnLeft), m.Supports.Select(s => s.NodeNo - 1).OrderBy(i => i));
            Assert.All(m.PointLoads, l => Assert.Equal(10 + 0.8 * m.Nodes[l.NodeNo - 1].Y, m.Nodes[l.NodeNo - 1].X, 9));
            Assert.Equal(-100, m.PointLoads.Sum(l => l.Fy), 9);
        }

        [Fact]
        public void RefiningKeepsAnEdgeSupported()
        {
            var m = Meshed(5, Rect(0, 0, 10, 10));
            m.SetSupport(NodesWhere(m, n => n.X == 0), true, false);
            m = Refined(m);
            Assert.Equal(NodesWhere(m, n => n.X == 0), m.Supports.Select(s => s.NodeNo - 1).OrderBy(i => i));
            Assert.All(m.Supports, s => Assert.Equal((1, 0), (s.RestraintX, s.RestraintY)));
        }

        [Fact]
        public void SavedModelLoadsBackIdentically()
        {
            var m = Meshed(3, Rect(0, 0, 10, 10), Circle(5, 5, 1.0 / 3));
            m.ProblemType = ProblemTypes.PlaneStrain;
            m.Thickness = 1e-17;
            m.SetSupport(new[] { 0, 1 }, true, false);
            m.SetLoad(new[] { 2 }, 0.1, -1e-20);

            string path = Path.GetTempFileName();
            try
            {
                m.Save(path);
                var copy = Model.Load(File.OpenRead(path), e => throw e);
                var a = new StringWriter(); m.Write(a);
                var b = new StringWriter(); copy.Write(b);
                Assert.Equal(a.ToString(), b.ToString());
                Assert.Equal(m.Contours, copy.Contours);
                Assert.True(copy.IsMeshGenerated);
                Assert.Equal(ProblemTypes.PlaneStrain, copy.ProblemType);
            }
            finally { File.Delete(path); }
        }

        [Theory]
        [InlineData("3,1,0,0,1,0.3,1\n1,0,0\n2,1,0\n3,0,1\n1,1,2,9")]   // unknown node
        [InlineData("3,1,0,0,1,0.3,1\n1,0,0\n2,1,0\n3,0,x\n1,1,2,3")]   // not a number
        [InlineData("3,1,0,0,1,0.3,1\n1,0,0\n2,1,0")]                   // cut short
        [InlineData("")]
        public void BrokenFileGivesOneError(string text)
        {
            int errors = 0;
            Assert.Null(Model.Load(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(text)), e => errors++));
            Assert.Equal(1, errors);
        }

        [Fact]
        public void EditingOneDirectionKeepsTheOther()
        {
            var m = Sample("coarse"); // node 1 fixed in X and Y, node 4 in X only
            m.SetSupport(new[] { 0, 3 }, false, null);
            Assert.Equal((1, 0, 1), (m.Supports.Single().NodeNo, m.Supports.Single().RestraintX, m.Supports.Single().RestraintY));
            m.SetLoad(new[] { 7 }, 5, null);
            Assert.Equal((8, 5.0, -10000.0), (m.PointLoads.Single().NodeNo, m.PointLoads.Single().Fx, m.PointLoads.Single().Fy));
        }

        [Fact]
        public void UndoRestoresModelAndResults()
        {
            var editor = new ModelEditor();
            editor.Open(Sample("coarse"));
            editor.Model.Analyse();
            var before = editor.Model;

            editor.Apply(m => m.DeleteNodes(new HashSet<int> { 7 }));
            Assert.Equal((7, 4, 0), (editor.Model.NodesNo, editor.Model.ElementsNo, editor.Model.LoadsNo));
            Assert.False(editor.Model.HasResults);
            Assert.True(editor.IsDirty);

            editor.Undo();
            Assert.Same(before, editor.Model);
            Assert.Equal(8, editor.Model.NodesNo);
            Assert.True(editor.Model.HasResults);
            Assert.False(editor.IsDirty);

            editor.Redo();
            Assert.Equal(7, editor.Model.NodesNo);
        }

        [Fact]
        public void RejectedEditLeavesTheModelAlone()
        {
            var editor = new ModelEditor();
            editor.Open(Sample("coarse"));
            Assert.Throws<InvalidOperationException>(() => editor.Apply(m => m.MoveNodes(new[] { 0 }, 500, 500)));
            Assert.False(editor.IsDirty);
            Assert.Equal(0, editor.Model.Nodes[0].X);
        }
    }
}
