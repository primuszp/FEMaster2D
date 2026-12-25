using System;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;
using FEMaster.Core;
using Xunit;

namespace FEMaster.Tests
{
    public class HeatExchangeTests
    {
        private static Condition On(int edge, ConditionKind kind, double x, double y, int curve = 0) => new Condition(kind, 0, edge, 1, x, y) { Curve = curve };

        // A block, or a cylinder, with its bottom at height 0; edge 1 is the outer side and edge 2 the top.
        private static Model Block(ProblemTypes type, bool sixNodes, double width, double height, double size, Thermal thermal, params Condition[] conditions)
        {
            var m = new Model
            {
                ProblemType = type, QuadraticElements = sixNodes, YoungModulus = 1000, PoissonRatio = 0.3, Thickness = type == ProblemTypes.Axisymmetric ? 1 : 2.5, MeshSize = size, Thermal = thermal,
                Contours = new[] { new[] { (0.0, 0.0), (width, 0), (width, height), (0, height) } },
                Conditions = conditions.Append(On(0, ConditionKind.Support, 1, 1)).ToArray()
            };
            MeshGenerator.Generate(m);
            return m;
        }

        private static int NodeAt(Model m, double x, double y) => Enumerable.Range(0, m.NodesNo).MinBy(i => Math.Abs(m.Nodes[i].X - x) + Math.Abs(m.Nodes[i].Y - y));

        [Theory]
        [MemberData(nameof(EveryCombinationTests.Kinds), MemberType = typeof(EveryCombinationTests))]
        public void HeatThroughAWallIsExact(ProblemTypes type, bool sixNodes)
        {
            // resistances per area: air 1/4, wall 6/3, air 1/0.8
            var m = Block(type, sixNodes, 4, 6, 1, new Thermal(3, 0, 0, 0, 0, 0), On(2, ConditionKind.HeatExchange, 40, 4), On(0, ConditionKind.HeatExchange, 5, 0.8));
            m.InitialTemperature = 12; // must not matter
            m.Analyse();
            double flow = 35 / (1 / 4.0 + 6 / 3.0 + 1 / 0.8);
            for (int i = 0; i < m.NodesNo; i++) Assert.Equal(5 + flow * (1 / 0.8 + m.Nodes[i].Y / 3), m.Temperatures[i], 8);
        }

        [Theory]
        [InlineData(ProblemTypes.PlaneStress)]
        [InlineData(ProblemTypes.PlaneStrain)]
        [InlineData(ProblemTypes.Axisymmetric)]
        public void AWellConductingBodyCoolsLikeOnePiece(ProblemTypes type)
        {
            var m = Block(type, false, 2, 3, 0.5, new Thermal(1e5, 2, 0, 0, 0, 0), On(1, ConditionKind.HeatExchange, 10, 0.6), On(2, ConditionKind.HeatExchange, 10, 0.6));
            (m.InitialTemperature, m.AnalysisTime) = (90, 5);
            m.Analyse();
            double surfaceOverVolume = type == ProblemTypes.Axisymmetric ? 2 / 2.0 + 1 / 3.0 : 1 / 2.0 + 1 / 3.0;
            foreach (var s in m.TimeSteps)
                Assert.InRange(s.Temperatures[0] - (10 + 80 * Math.Exp(-0.6 * surfaceOverVolume / 2 * s.Time)), -0.05, 0.05);
        }

        [Fact]
        public void DeepGroundWarmsUpAsInTheory()
        {
            // conductivity 1.5, capacity 2, exchange 0.02: one hour of air at 50 on ground at 10
            var m = Block(ProblemTypes.PlaneStrain, false, 40, 600, 10, new Thermal(1.5, 2, 0, 0, 0, 0), On(2, ConditionKind.HeatExchange, 50, 0.02));
            (m.InitialTemperature, m.AnalysisTime) = (10, 3600);
            m.Analyse();
            foreach (var s in m.TimeSteps.Where(s => s.Time >= 600))
                foreach (double depth in new[] { 0.0, 20, 50, 100 })
                {
                    double spread = Math.Sqrt(0.75 * s.Time), a = depth / (2 * spread), b = 0.02 / 1.5 * spread;
                    double share = Erfc(a) - Math.Exp(0.02 / 1.5 * depth + b * b) * Erfc(a + b);
                    Assert.InRange(s.Temperatures[NodeAt(m, 0, 600 - depth)] - (10 + 40 * share), -0.4, 0.4); // 1 % of 40
                }

            static double Erfc(double x) => 2 / Math.Sqrt(Math.PI) * Enumerable.Range(0, 4000).Sum(i => Math.Exp(-Math.Pow(x + (i + 0.5) / 500, 2)) / 500);
        }

        // Air that swings between 10 and 30 over a day, on ground that starts at 0.
        private static Model Swinging(double height)
        {
            var m = Block(ProblemTypes.PlaneStrain, false, 100, height, 25, new Thermal(1.5, 2, 0, 0, 0, 0), On(2, ConditionKind.HeatExchange, 20, 0.02, 1));
            var sine = TimeCurve.Sine("Day", 86400);
            m.Curves = new[] { sine with { Points = sine.Points.Select(p => (p.Time, 10 * p.Factor)).ToArray() } };
            (m.AnalysisTime, m.IsWarmedUp) = (86400, true);
            return m;
        }

        [Fact]
        public void AWarmedUpDayIsLikeEveryOtherDay()
        {
            var m = Swinging(3000);
            m.Analyse();
            foreach (int i in Enumerable.Range(0, m.NodesNo)) Assert.InRange(m.TimeSteps[^1].Temperatures[i] - m.TimeSteps[0].Temperatures[i], -0.05, 0.05);

            // a wave of heat that gets smaller and later with depth
            Complex wave = Complex.Sqrt(new Complex(0, 2 * Math.PI / 86400 * 2 / 1.5)), top = 0.02 / (0.02 + 1.5 * wave);
            foreach (var s in m.TimeSteps)
                foreach (double depth in new[] { 0.0, 100, 200, 1000 })
                {
                    var swing = 10 * top * Complex.Exp(-wave * depth + new Complex(0, 2 * Math.PI * s.Time / 86400));
                    Assert.InRange(s.Temperatures[NodeAt(m, 0, 3000 - depth)] - (20 + swing.Imaginary), -0.15, 0.15);
                }
        }

        // Expected values: finite differences straight down, with the sun as it is and radiation to the fourth power.
        [Theory]
        [InlineData(0, 55.4, 14.3, 21.4)]
        [InlineData(50, 49.7, 15.8, 25.9)]
        [InlineData(100, 45.7, 17.1, 29.2)]
        [InlineData(200, 41.2, 19.8, 33.2)]
        public void ASunnyDayWarmsThePavementFromTheTop(double depth, double warmest, double hour, double coldest)
        {
            var m = sunny.Value;
            int node = NodeAt(m, 0, -depth);
            var hot = m.TimeSteps.MaxBy(s => s.Temperatures[node]);
            Assert.InRange(hot.Temperatures[node], warmest - 1, warmest + 1);
            Assert.InRange(hot.Time / 3600, hour - 0.35, hour + 0.35);
            Assert.InRange(m.TimeSteps.Min(s => s.Temperatures[node]), coldest - 1, coldest + 1);
        }

        private static readonly Lazy<Model> sunny = new Lazy<Model>(() =>
        {
            var m = Model.Load(File.OpenRead(Path.Combine(AppContext.BaseDirectory, "Samples", "sunny-day.fem")), e => throw e);
            m.Analyse();
            return m;
        });

        [Fact]
        public void WarmingUpNeedsCurvesThatRepeatTogether()
        {
            var m = Swinging(300);
            m.Curves = new[] { m.Curves[0] with { Period = 0 } };
            Assert.Throws<InvalidOperationException>(m.Analyse);

            m = Swinging(300);
            m.Curves = m.Curves.Append(TimeCurve.Sine("Other", 50000)).ToArray();
            m.Conditions = m.Conditions.Append(On(0, ConditionKind.Temperature, 20, 1, 2)).ToArray();
            Assert.Throws<InvalidOperationException>(m.Analyse);
        }

        [Fact]
        public void HeatExchangeIsSavedAndTakesThePlaceOfATemperature()
        {
            var m = Swinging(300);
            var text = new StringWriter();
            m.Write(text);
            var back = Model.Load(new MemoryStream(Encoding.UTF8.GetBytes(text.ToString())), e => throw e);
            Assert.True(back.IsWarmedUp);
            Assert.Equal(m.Conditions, back.Conditions);

            back.SetCondition(On(2, ConditionKind.Temperature, 5, 1));
            Assert.DoesNotContain(back.Conditions, c => c.Kind == ConditionKind.HeatExchange);
            back.SetCondition(On(2, ConditionKind.HeatExchange, 0, 3));
            Assert.Equal(ConditionKind.HeatExchange, back.Conditions.Single(c => c.IsHeat).Kind);
            back.SetCondition(On(2, ConditionKind.HeatExchange, 0, -3));
            Assert.Throws<InvalidOperationException>(back.Analyse);
        }

        [Fact]
        public void TheWeatherOfADayRunsOnIntoTheNext()
        {
            var day = Weather.ClearDay(17, 33, 5, 20, 900);
            Assert.Equal((17, 33, 0), (day[5].Air, day[15].Air, day[4].Sun));
            Assert.InRange(day.Max(h => h.Sun), 890, 900);

            // without sun, and under a sky as warm as the air, only the air is left
            var (curve, exchange) = Weather.OnSurface(day.Select(h => h with { Sun = 0 }).ToArray(), 0.9, 2, 0);
            Assert.Equal(86400, curve.Period);
            foreach (var h in day) Assert.Equal(h.Air, curve.At(h.Hour * 3600, false), 2);
            Assert.InRange(exchange, 5.7 + 3.8 * 2 + 5, 5.7 + 3.8 * 2 + 7);

            // measured from 6 h on, over two days
            var (measured, _) = Weather.OnSurface(new[] { new WeatherHour(6, 10, 0), new WeatherHour(30, 20, 0), new WeatherHour(42, 16, 0) }, 0.9, 2, 0);
            Assert.Equal(2 * 86400, measured.Period);
            Assert.Equal(13, measured.At(0, false), 2);
            Assert.Throws<InvalidOperationException>(() => Weather.OnSurface(Enumerable.Reverse(day).ToArray(), 0.9, 2, 0));
            Assert.Throws<InvalidOperationException>(() => Weather.ClearDay(10, 20, 16, 20, 500));
        }
    }
}
