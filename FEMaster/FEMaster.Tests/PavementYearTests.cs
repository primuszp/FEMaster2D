using System;
using System.IO;
using System.Linq;
using System.Text;
using FEMaster.Core;
using Xunit;

namespace FEMaster.Tests
{
    public class PavementYearTests
    {
        private static readonly Thermal Heat = new Thermal(1.5, 2, 0, 0, 0, 0);

        private static PavementMonth[] Months(Func<int, PavementMonth> of) => Enumerable.Range(0, 12).Select(of).ToArray();

        private static readonly PavementYear Seasons = new PavementYear(Months(i => new PavementMonth(14 - 14 * Math.Cos(Math.PI * i / 6), 8, 1000)), new[] { 1.0, 3 }, 14, 16667, 0, 10, 0, 0.5, 10);

        private static Model Road(bool yields)
        {
            var asphalt = new Material(15000, 0.35)
            {
                Relaxation = new[] { new PronyTerm(0.3, 0.001), new PronyTerm(0.3, 0.05), new PronyTerm(0.3, 2) }, Thermal = Heat with { C1 = 12, C2 = 120, Reference = 20 },
                Plasticity = yields ? new Plasticity(0, 0, 0.25, 30, 0, 200) : default
            };
            var m = new Model();
            new Pavement(new[] { new PavementLayer(150, asphalt), new PavementLayer(300, new Material(300, 0.35) { Thermal = Heat }), new PavementLayer(0, new Material(60, 0.4) { Thermal = Heat }) }, 0.7, 150).ApplyTo(m);
            m.AsphaltFatigue = new FatigueLaw(1e-14, 5);
            m.SubgradeFatigue = new FatigueLaw(1e-9, 4);
            return m;
        }

        // Expected: a wave on a half-space, T = mean + swing * exp(-z / d) * cos(w t - z / d) with d = sqrt(2 a / w).
        [Fact]
        public void HeatGoesDownAsInTheory()
        {
            var year = Seasons with { Months = Months(_ => new PavementMonth(10, 8, 1)) };
            var (depths, hourly) = year.Heat(Road(false));
            double w = 2 * Math.PI / 86400, d = Math.Sqrt(2 * 0.75 / w);
            for (int hour = 4000; hour < 4024; hour++)
                for (int i = 0; i < depths.Length; i++)
                    Assert.InRange(hourly[hour][i] - (10 + 8 * Math.Exp(-depths[i] / d) * Math.Cos(w * 3600 * (hour - 14) - depths[i] / d)), -0.1, 0.1);
        }

        [Fact]
        public void SummerAndWinterReachTheGroundLate()
        {
            var (depths, hourly) = Seasons.Heat(Road(false));
            int deep = Array.FindIndex(depths, z => z > 2000);
            double[] Daily(int i) => Enumerable.Range(0, 365).Select(day => Enumerable.Range(0, 24).Average(h => hourly[day * 24 + h][i])).ToArray();
            double[] top = Daily(0), below = Daily(deep);
            Assert.InRange(Array.IndexOf(below, below.Max()) - Array.IndexOf(top, top.Max()), 25, 60); // z / (d w) = 42 days for d = 2.74 m
            Assert.InRange((below.Max() - below.Min()) / (top.Max() - top.Min()), 0.42, 0.55); // exp(-z / d) = 0.48
            Assert.InRange(below.Average(), 13.8, 14.2);
        }

        [Fact]
        public void WithoutClimateAYearIsTheSameWheelAgainAndAgain()
        {
            var year = Seasons with { Months = Months(_ => new PavementMonth(20, 0, 1000)) };
            var model = Road(false);
            var r = year.Run(model);
            Assert.Equal(24, r.States.Length);
            Assert.All(r.States, s => Assert.Equal(20, s.Asphalt, 6));
            Assert.Equal(365000, r.States.Sum(s => s.Wheels), 3);
            Assert.Equal(r.Constant.AsphaltDamage, r.States.Sum(s => s.AsphaltDamage), 9);
            Assert.True(double.IsNaN(r.Constant.Settlement));

            // the same wheel in the usual analysis, with all its steps
            model.Curves = new[] { TimeCurve.Pulses("", PulseShape.Haversine, 450 / 16667.0, new[] { 0.0 }, new[] { 1.0 }, 0) };
            model.Conditions = model.Conditions.Select(c => c.Kind == ConditionKind.Pressure ? c with { Curve = 1 } : c).ToArray();
            (model.InitialTemperature, model.AnalysisTime) = (20, 450 / 16667.0);
            model.Analyse();
            double strain = Enumerable.Range(0, model.TimeSteps.Length).Max(i => { model.ShowTimeStep(i); return model.AsphaltStrain.Value.Strain; });
            Assert.InRange(r.Constant.AsphaltStrain / strain, 0.99, 1.01);
            Assert.Equal(365000 / model.AsphaltFatigue.Repetitions(r.Constant.AsphaltStrain), r.Constant.AsphaltDamage, 9);
        }

        [Fact]
        public void HeatDoesTheDamageAndTheRut()
        {
            var r = Seasons.Run(Road(true));
            PavementState At(int month, int part) => r.States.Single(s => s.Month == month && s.Part == part);
            Assert.True(At(6, 1).AsphaltStrain > 1.3 * At(0, 1).AsphaltStrain);
            Assert.True(At(6, 1).Settlement > 10 * At(0, 1).Settlement);
            Assert.True(At(6, 1).Settlement > At(6, 0).Settlement); // day and night
            Assert.True(r.States.Sum(s => s.SubgradeDamage) > 1.05 * r.Constant.SubgradeDamage); // the hot days take more than the cold ones give back
            Assert.True(Seasons.Rut(r.States.Sum(Seasons.RutShare)) > 1.2 * Seasons.Rut(Seasons.RutShare(r.Constant)));

            // a soft ground in spring, and a law that knows the stiffness, change only what they should
            var spring = (Seasons with { FatigueStiffness = 2, Months = Seasons.Months.Select((m, i) => i == 2 ? m with { Ground = 0.5 } : m).ToArray() }).Run(Road(false));
            Assert.True(spring.States.First(s => s.Month == 2).SubgradeStrain > 1.2 * At(2, 0).SubgradeStrain);
            var july = spring.States.Single(s => s.Month == 6 && s.Part == 1);
            Assert.True(july.AsphaltDamage < 0.5 * At(6, 1).AsphaltDamage);
        }

        [Fact]
        public void LifeWithGrowingTrafficAndRutsAddUp()
        {
            Assert.Equal(10, Seasons.Life(0.1), 9);
            var growing = Seasons with { Growth = 0.05 };
            double years = growing.Life(0.1);
            Assert.Equal(1, 0.1 * growing.Traffics(years), 9);
            Assert.True(double.IsPositiveInfinity(Seasons.Life(0)));
            Assert.True(double.IsPositiveInfinity((Seasons with { Growth = -0.2 }).Life(0.1))); // never more than 0.5

            // b = 0.5: 100 wheels leave ten times as much as the first, in one state or in two equal ones
            PavementState Of(double wheels, double first) => new PavementState(0, 0, 0, 0, wheels, 0, 0, 0, 0, first);
            Assert.Equal(1, Seasons.Rut(Seasons.RutShare(Of(100, 0.1))), 9);
            Assert.Equal(1, Seasons.Rut(Seasons.RutShare(Of(30, 0.1)) + Seasons.RutShare(Of(70, 0.1))), 9);
            Assert.Equal(400, Seasons.RutLife(Seasons.RutShare(Of(25, 0.1))), 6); // 10 deep = 10000 wheels
        }

        [Fact]
        public void YearIsSavedAndBadOnesAreRefused()
        {
            var m = Road(false);
            m.Year = Seasons with { Growth = 0.02 };
            var text = new StringWriter();
            m.Write(text);
            var back = Model.Load(new MemoryStream(Encoding.UTF8.GetBytes(text.ToString()))).Year;
            Assert.Equal(m.Year.Months, back.Months);
            Assert.Equal(m.Year.Traffic, back.Traffic);
            Assert.Equal(m.Year with { Months = null, Traffic = null }, back with { Months = null, Traffic = null });

            void Refused(PavementYear year, Model model) => Assert.Throws<InvalidOperationException>(() => year.Run(model));
            Refused(Seasons with { Traffic = new double[5] }, m);
            Refused(Seasons with { Speed = 0 }, m);
            Refused(Seasons with { RutExponent = 0 }, m);
            Refused(Seasons with { Months = Months(_ => new PavementMonth(10, 5, -1)) }, m);
            Refused(Seasons, new Model());
            m.Layers = m.Layers.Select(l => l with { Thermal = default }).ToArray();
            Refused(Seasons, m);
            var cold = Seasons with { Months = Months(_ => new PavementMonth(-110, 0, 1)) }; // below the reach of WLF
            Refused(cold, Road(false));
        }
    }
}
