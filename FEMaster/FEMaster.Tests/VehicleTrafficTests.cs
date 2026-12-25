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

        [Fact]
        public void VehiclesAreSavedAndWrongOnesRefused()
        {
            var m = Road();
            m.Traffic = new VehicleTraffic(new[] { Truck(16667, (0, 30000.5, 0), (3600, 55000, 330)) with { Name = "Truck with 2 axles" }, Truck(20000, (0, 7000, 0)) }, 10, 2.5);
            var text = new StringWriter();
            m.Write(text);
            var back = Model.Load(new MemoryStream(Encoding.UTF8.GetBytes(text.ToString())), e => throw e).Traffic;
            Assert.Equal((10, 2.5, 2), (back.FatigueTemperature, back.FatigueStiffness, back.Vehicles.Length));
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
