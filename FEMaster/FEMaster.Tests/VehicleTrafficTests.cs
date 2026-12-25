using System;
using System.IO;
using System.Linq;
using System.Text;
using FEMaster.Core;
using Xunit;

namespace FEMaster.Tests
{
    public class VehicleTrafficTests
    {
        private const double Radius = 150, Pressure = 0.7, Load = Math.PI * Radius * Radius * Pressure;

        private static Model Road(double twin = 0, params PronyTerm[] relaxation)
        {
            var m = new Model();
            new Pavement(new[] { new PavementLayer(150, new Material(6000, 0.35) { Relaxation = relaxation }), new PavementLayer(300, new Material(300, 0.35)), new PavementLayer(0, new Material(60, 0.4)) }, Pressure, Radius, twin).ApplyTo(m);
            (m.AsphaltFatigue, m.SubgradeFatigue) = (new FatigueLaw(1e-14, 5), new FatigueLaw(1e-9, 4));
            return m;
        }

        private static Vehicle Truck(double speed, params (double At, double Load, double Twin)[] axles) => new Vehicle("Truck", 10, speed, axles.Select(a => new Axle(a.At, a.Load, a.Twin)).ToArray());

        private static VehiclePass[] Pass(Model m, params Vehicle[] vehicles) => new VehicleTraffic(vehicles, 20, 0).Run(m, new[] { 0.0 }, new[] { 20.0 });

        private static void Near(double expected, double actual, double share) => Assert.InRange(actual / expected, 1 - share, 1 + share);

        [Fact]
        public void EveryRiseIsCountedOnce()
        {
            double[] Rises(params double[] strain) => VehicleTraffic.Rises(strain).OrderBy(r => r).ToArray();
            Assert.Equal(new[] { 5.0 }, Rises(-2, 1, 5, 3, -1));
            Assert.Equal(new[] { 3.0, 5 }, Rises(3, 0, 5)); // far apart
            Assert.Equal(new[] { 1.0, 5 }, Rises(3, 2, 5)); // close: one large rise and one small one
            Assert.Equal(new[] { 1.0, 5 }, Rises(5, 2, 3));
            Assert.Equal(new[] { 1.0, 1.5, 3, 3, 6 }, Rises(4, 2, 3, 1, 6, 6, 4, 5.5, 2, 5, 0));
            Assert.Empty(Rises(-1, -3));
        }

        [Fact]
        public void OneElasticWheelIsTheWheelOfTheModel()
        {
            var m = Road();
            m.Analyse();
            foreach (double speed in new[] { 10.0, 20000 })
            {
                var pass = Pass(m, Truck(speed, (0, Load, 0))).Single();
                Near(m.AsphaltStrain.Value.Strain, pass.Along.Max(), 0.01); // along and across are only equal but for the elements
                Near(m.AsphaltStrain.Value.Strain, pass.Across.Max(), 0.01);
                Near(m.SubgradeStrain.Value.Strain, pass.Ground.Max(), 1e-6);
                Near(1 / m.AsphaltFatigue.Repetitions(m.AsphaltStrain.Value.Strain), pass.AsphaltDamage, 0.05);
                Near(1, pass.AsphaltWheels, 1e-9);
                Near(1, pass.GroundWheels, 1e-9);
                Assert.InRange(pass.Distances[Array.IndexOf(pass.Along, pass.Along.Max())], -30, 30);
            }
        }

        [Fact]
        public void APairOfWheelsIsThatOfTheModel()
        {
            var m = Road(360);
            m.Analyse();
            var pass = Pass(m, Truck(1000, (0, 2 * Load, 360))).Single();
            Near(m.AsphaltStrain.Value.Strain, Math.Max(pass.Along.Max(), pass.Across.Max()), 0.02);
            Near(m.SubgradeStrain.Value.Strain, pass.Ground.Max(), 0.02);
            Near(1, pass.AsphaltWheels, 1e-9);
        }

        [Fact]
        public void AxlesFarApartCountOneByOneAndCloseOnesHelpOrHurt()
        {
            var m = Road();
            var one = Pass(m, Truck(1000, (0, Load, 0))).Single();
            Near(2, Pass(m, Truck(1000, (0, Load, 0), (20000, Load, 0))).Single().AsphaltWheels, 0.005);

            // elastic: the strain at the second axle is that of both, each at its distance
            var close = Pass(m, Truck(1000, (0, Load, 0), (1300, Load, 0))).Single();
            double[] At(VehiclePass p, double distance) => new[] { p.Along, p.Across, p.Ground }.Select(v => v[Enumerable.Range(0, v.Length).MinBy(i => Math.Abs(p.Distances[i] - distance))]).ToArray();
            for (int c = 0; c < 3; c++) Near(At(one, 0)[c] + At(one, 1300)[c], At(close, 1300)[c], 0.005);
            Assert.True(close.Along.Max() < one.Along.Max() && close.Across.Max() > one.Across.Max());

            // a heavier wheel at the same pressure has a larger circle
            var heavy = Pass(m, Truck(1000, (0, 1.5 * Load, 0))).Single();
            Assert.InRange(heavy.Across.Max() / one.Across.Max(), 1.1, 1.5);
        }

        [Fact]
        public void SlowWheelsFindSoftAsphaltAndFastOnesStiff()
        {
            var term = new PronyTerm(0.6, 0.02);
            Model soft = Road(), stiff = Road(), creeping = Road(0, term);
            soft.ProjectMaterial = soft.ProjectMaterial with { YoungModulus = 2400 };
            double Peak(Model m, double speed) => Pass(m, Truck(speed, (0, Load, 0))).Single().Across.Max();
            Near(Peak(soft, 1000), Peak(creeping, 20), 0.03); // the elements follow the stiffness, which alone changes the strain by 2 %
            Near(Peak(stiff, 1000), Peak(creeping, 1e8), 0.005);
            double between = Peak(creeping, 16667);
            Assert.InRange(between, 1.02 * Peak(stiff, 1000), 0.98 * Peak(soft, 1000));

            // the whole push of a wheel is felt in the end: sums over the way are those of the soft road at any speed
            double Sum(Model m, double speed) => Pass(m, Truck(speed, (0, Load, 0))).Single() is var p ? p.Ground.Sum() * (p.Distances[1] - p.Distances[0]) : 0;
            Near(Sum(soft, 1000), Sum(creeping, 16667), 0.01);

            // and it fades away without a jump, also long after the first axle
            var fading = Pass(Road(0, new PronyTerm(0.6, 0.5)), Truck(16667, (0, Load, 0), (9000, Load, 0))).Single();
            Assert.True(Enumerable.Range(1, fading.Across.Length - 1).Where(i => fading.Distances[i] > 11000 || fading.Distances[i] is > 2000 and < 7000).Max(i => Math.Abs(fading.Across[i] - fading.Across[i - 1])) < 0.003 * fading.Across.Max());

            // the strain comes late
            var late = Pass(creeping, Truck(16667, (0, Load, 0))).Single();
            Assert.InRange(late.Distances[Array.IndexOf(late.Across, late.Across.Max())], 10, 150);
        }

        private static readonly PronyTerm[] Terms = { new PronyTerm(0.3, 0.001), new PronyTerm(0.3, 0.05), new PronyTerm(0.3, 2) };

        // Asphalt that yields and grows soft in the heat, under a sunny day.
        private static Model WarmRoad()
        {
            var asphalt = new Material(15000, 0.35) { Relaxation = Terms, Thermal = new Thermal(1.5, 2, 0, 12, 120, 20), Plasticity = new Plasticity(0, 0, 0.25, 30, 0, 200, 0.03) };
            var stone = new Thermal(1.5, 2, 0, 0, 0, 0);
            var m = new Model();
            new Pavement(new[] { new PavementLayer(150, asphalt), new PavementLayer(300, new Material(300, 0.35) { Thermal = stone }), new PavementLayer(0, new Material(60, 0.4) { Thermal = stone }) }, Pressure, Radius).ApplyTo(m);
            (m.AsphaltFatigue, m.SubgradeFatigue) = (new FatigueLaw(1e-14, 5), new FatigueLaw(1e-9, 4));
            var (curve, exchange) = Weather.OnSurface(Weather.ClearDay(17, 33, 5, 20, 900), 0.9, 2, 15);
            m.Curves = new[] { curve };
            m.Conditions = m.Conditions.Append(new Condition(ConditionKind.HeatExchange, 0, 2, 2, 0, exchange / 1000) { Curve = 1 }).ToArray();
            (m.InitialTemperature, m.IsWarmedUp) = (20, true);
            return m;
        }

        [Fact]
        public void TheDayIsThatOfTheModel()
        {
            var m = WarmRoad();
            var (depths, hourly) = VehicleTraffic.Day(m);
            // the same day in the analysis of the model, without a load
            m.Conditions = m.Conditions.Where(c => c.Kind != ConditionKind.Pressure).Append(new Condition(ConditionKind.Pressure, 0, 3, 1, 1e-6, 0)).ToArray();
            m.SetMaterial(0, m.ProjectMaterial with { Plasticity = default, Relaxation = Array.Empty<PronyTerm>() });
            m.AnalysisTime = 86400;
            m.Analyse();
            foreach (double depth in new[] { 0.0, 150 })
            {
                int node = Enumerable.Range(0, m.NodesNo).Single(i => m.Nodes[i].X == 0 && m.Nodes[i].Y == -depth), d = Array.FindIndex(depths, z => Math.Abs(z - depth) < 1e-6);
                for (int hour = 0; hour < 24; hour++)
                {
                    var at = m.TimeSteps.Where(s => s.Time >= hour * 3600 && s.Time <= (hour + 1) * 3600).Select(s => s.Temperatures[node]).ToArray();
                    Assert.InRange(hourly[hour][d], at.Min() - 0.3, at.Max() + 0.3);
                }
            }
            // as a wave for the months of a year
            var (mean, swing, hottest) = PavementYear.SurfaceOf(m, m.Curves[0], m.Conditions.Single(c => c.Kind == ConditionKind.HeatExchange).Y);
            Assert.Equal(hourly.Average(h => h[0]), mean, 6);
            Assert.InRange(swing, 0.7 * (hourly.Max(h => h[0]) - mean), hourly.Max(h => h[0]) - mean);
            Assert.InRange(hottest, 12, 16);
            Assert.True(PavementYear.RutIsBelow(WarmRoad()));

            var traffic = new VehicleTraffic(new[] { Truck(1000, (0, Load, 0)) }, 20, 0) { Shares = new double[] { 0, 1, 3 } };
            var hours = traffic.Hours(hourly);
            Assert.Equal(1, hours.Sum(h => h.Days), 9);
            Assert.Equal((0, 0.25 / 8, 0.75 / 8), (hours[7].Days, hours[8].Days, hours[23].Days));

            m.Curves = new[] { m.Curves[0] with { Period = 0 } };
            Assert.Throws<InvalidOperationException>(() => VehicleTraffic.Day(m));
        }

        [Fact]
        public void HeatHeavyWheelsAndMoreAxlesMakeTheRut()
        {
            var m = WarmRoad();
            RoadState At(double temperature, double days) => new RoadState(new[] { temperature }, days);
            var traffic = new VehicleTraffic(new[] { Truck(16667, (0, Load, 0)), Truck(16667, (0, 1.4 * Load, 0)), Truck(16667, (0, Load, 0), (1300, 1.4 * Load, 0)), Truck(16667, (0, 2 * Load, 340)) }, 20, 0);
            var states = traffic.Run(m, new[] { 0.0 }, new[] { At(20, 0.7), At(45, 0.3) }, true);
            foreach (var s in states)
            {
                var p = s.Passes;
                Near(1, p[0].RutWheels, 1e-6);
                Assert.Equal(p[0].Settlement, p[3].Settlement, 9); // one wheel of a pair
                Assert.True(p[1].Settlement > 1.15 * p[0].Settlement);
                Assert.InRange(p[2].Settlement, 1.02 * p[1].Settlement, 1.05 * (p[0].Settlement + p[1].Settlement));
            }
            Assert.All(states[1].Passes.Zip(states[0].Passes), p => Assert.True(p.First.Settlement > 1.2 * p.Second.Settlement));

            Assert.True(double.IsNaN(traffic.Run(Road(), new[] { 0.0 }, new[] { At(20, 1) }, true)[0].Passes[0].Settlement));
        }

        [Fact]
        public void AYearOfVehiclesLikeTheWheelIsTheYearOfTheWheel()
        {
            var m = WarmRoad();
            // without creep only the strength follows the temperature, which is much faster
            m.SetMaterial(0, new Material(5000, 0.35) { Thermal = m.Materials[0].Thermal, Plasticity = new Plasticity(0.9, Softening: 0.03) });
            var year = new PavementYear(Enumerable.Range(0, 12).Select(i => new PavementMonth(20 - 14 * Math.Cos(Math.PI * i / 6), 8, 500)).ToArray(), new[] { 1.0 }, 14, 16667, 0, 20, 0, 0.5, 10);
            var truck = new Vehicle("Wheel", 400, 16667, new[] { new Axle(0, Load, 0) });
            var wheel = year.Run(m);
            var both = year.Run(m, traffic: new VehicleTraffic(new[] { truck, truck with { PerDay = 100, Axles = new[] { new Axle(0, 1.3 * Load, 0) } }, truck with { PerDay = 0, Axles = new[] { new Axle(0, 1.3 * Load, 0) } } }, 0, 9));
            Assert.Equal(500 * 365, both.States.Sum(s => s.Wheels), 3);
            Assert.Equal(1, both.Vehicles.Sum(v => v.Rut), 6);
            Assert.Equal(1, both.Vehicles.Sum(v => v.Asphalt), 6);
            Assert.Equal((0, 0, 0), (both.Vehicles[2].Asphalt, both.Vehicles[2].Ground, both.Vehicles[2].Rut));
            Assert.True(both.Vehicles[1].Rut > 0.3 && both.Vehicles[1].Asphalt < both.Vehicles[0].Asphalt);

            var same = year.Run(m, traffic: new VehicleTraffic(new[] { truck with { PerDay = 7 } }, 0, 9));
            foreach (var (a, b) in wheel.States.Append(wheel.Constant).Zip(same.States.Append(same.Constant)))
            {
                Assert.Equal((a.Month, a.Part), (b.Month, b.Part));
                Assert.InRange(b.Settlement - a.Settlement, -0.01 * a.Settlement - 1e-4, 0.01 * a.Settlement + 1e-4); // close to the strength the mesh is felt
                Assert.InRange(b.AsphaltStrain / a.AsphaltStrain, 0.95, 1.2); // it rolls, instead of a pulse
            }
        }

        [Fact]
        public void VehiclesAreSavedAndWrongOnesRefused()
        {
            var m = Road();
            m.Traffic = new VehicleTraffic(new[] { Truck(16667, (0, 30000.5, 0), (3600, 55000, 330)) with { Name = "Truck with 2 axles" }, Truck(20000, (0, 7000, 0)) }, 10, 2.5) { RutExponent = 0.4, RutLimit = 12, Shares = new double[] { 1, 2.5 } };
            var text = new StringWriter();
            m.Write(text);
            var back = Model.Load(new MemoryStream(Encoding.UTF8.GetBytes(text.ToString())), e => throw e).Traffic;
            Assert.Equal((10, 2.5, 2), (back.FatigueTemperature, back.FatigueStiffness, back.Vehicles.Length));
            Assert.Equal((0.4, 12), (back.RutExponent, back.RutLimit));
            Assert.Equal(new[] { 1, 2.5 }, back.Shares);
            foreach (var (a, b) in m.Traffic.Vehicles.Zip(back.Vehicles))
            {
                Assert.Equal(a.Axles, b.Axles);
                Assert.Equal((a.Name, a.PerDay, a.Speed), (b.Name, b.PerDay, b.Speed));
            }

            Assert.Throws<InvalidOperationException>(() => Pass(m));
            Assert.Throws<InvalidOperationException>(() => Pass(m, Truck(0, (0, Load, 0))));
            Assert.Throws<InvalidOperationException>(() => Pass(m, Truck(1000)));
            Assert.Throws<InvalidOperationException>(() => Pass(m, Truck(1000, (0, -1, 0))));
            m.Layers = m.Layers.Select(l => l with { Friction = 0.5 }).ToArray();
            Assert.Throws<InvalidOperationException>(() => Pass(m, Truck(1000, (0, Load, 0))));
        }
    }
}
