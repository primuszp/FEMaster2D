using System;
using System.Collections.Generic;
using System.Linq;

namespace FEMaster.Core
{
    /// <param name="Position">Distance behind the front of the vehicle, at which the first axle often is.</param>
    /// <param name="Load">On one side of the axle, so on one wheel or on a pair of them.</param>
    /// <param name="Twin">Distance between the centers of a pair of wheels; 0 = one wheel.</param>
    public readonly record struct Axle(double Position, double Load, double Twin);

    /// <param name="PerDay">How many pass on a day.</param>
    /// <param name="Speed">In units of length per second.</param>
    public sealed record Vehicle(string Name, double PerDay, double Speed, Axle[] Axles);

    /// <summary>What one pass of a vehicle does at the places where all vehicles together do the most.</summary>
    /// <param name="Distances">How far the front of the vehicle is beyond the place.</param>
    /// <param name="Along">Horizontal strain at the bottom of the asphalt in the direction of the road, tension is positive.</param>
    /// <param name="Across">The same at right angles to the road.</param>
    /// <param name="Ground">Vertical strain at the top of the ground, compression is positive.</param>
    /// <param name="AsphaltDamage">Share of the life of the asphalt; NaN without a fatigue law.</param>
    /// <param name="AsphaltWheels">How many wheels of the model, at the same speed, do the same to the asphalt.</param>
    public sealed record VehiclePass(Vehicle Vehicle, double[] Distances, double[] Along, double[] Across, double[] Ground, double AsphaltDamage, double GroundDamage, double AsphaltWheels, double GroundWheels);

    /// <summary>
    /// Vehicles that roll over a layered pavement. The answer of the pavement to a load that is put on and stays, at every distance and time,
    /// is computed for each size of wheel; a rolling wheel is the sum of such loads, and a vehicle is the sum of its wheels.
    /// This is exact for elastic and viscoelastic layers. Every wheel has the pressure of the model, a heavier one a larger circle.
    /// </summary>
    /// <param name="FatigueTemperature">As in <see cref="PavementYear"/>.</param>
    /// <param name="FatigueStiffness">As in <see cref="PavementYear"/>.</param>
    public sealed record VehicleTraffic(Vehicle[] Vehicles, double FatigueTemperature, double FatigueStiffness)
    {
        // Strains at a border over the distance from the wheel, at each moment after it was put on.
        private sealed record Response(double[] Times, Border[] Borders, double Reach);

        private sealed record Border(double[] Radii, double[][] Radial, double[][] Hoop, double[][] Vertical);

        public void Validate()
        {
            if (Vehicles.Length == 0 || !Vehicles.All(v => v.PerDay >= 0 && double.IsFinite(v.PerDay)) || !Vehicles.Any(v => v.PerDay > 0))
                throw new InvalidOperationException("At least one vehicle must pass on a day, and none less than 0 times.");
            foreach (var v in Vehicles)
            {
                if (!(v.Speed > 0) || double.IsInfinity(v.Speed)) throw new InvalidOperationException($"{v.Name}: the speed must be above 0.");
                if (v.Axles.Length == 0 || !v.Axles.All(a => a.Position >= 0 && a.Load > 0 && a.Twin >= 0 && double.IsFinite(a.Position + a.Load + a.Twin)))
                    throw new InvalidOperationException($"{v.Name}: it needs axles with a load above 0; places and distances cannot be negative.");
            }
            if (!double.IsFinite(FatigueTemperature + FatigueStiffness)) throw new InvalidOperationException("The temperature and the exponent of the fatigue law must be finite numbers.");
        }

        /// <summary>The temperature over the depth below the middle of the load, as the model shows it now. It must have temperatures.</summary>
        public static (double[] Depths, double[] Temperatures) Profile(Model m)
        {
            var axis = Enumerable.Range(0, m.NodesNo).Where(i => m.Nodes[i].X == 0).DistinctBy(i => m.Nodes[i].Y).OrderByDescending(i => m.Nodes[i].Y).ToArray();
            return (axis.Select(i => -m.Nodes[i].Y).ToArray(), axis.Select(i => m.Temperatures[i]).ToArray());
        }

        public VehiclePass[] Run(Model model, double[] depths, double[] temperatures)
        {
            Validate();
            var pavement = Pavement.Of(model);
            if (pavement is not { Type: ProblemTypes.Axisymmetric } || model.Layers.Length == 0)
                throw new InvalidOperationException("Vehicles need an axisymmetric pavement with at least one layer on the ground, as made by File, Pavement.");
            if (!(pavement.Pressure > 0)) throw new InvalidOperationException("Vehicles need the pressure of the wheels: that of the model must be above 0.");
            if (model.Materials.Any(m => m.Friction != null)) throw new InvalidOperationException("Wheels can only be added up on layers that do not open or slip with friction: use bonds.");

            double RadiusOf(Axle a) => Math.Round(Math.Sqrt(a.Load / (a.Twin > 0 ? 2 : 1) / (Math.PI * pavement.Pressure)), 6);
            var standard = new Axle(0, Math.PI * pavement.Radius * pavement.Radius * pavement.Pressure * (pavement.WheelSpacing > 0 ? 2 : 1), pavement.WheelSpacing);
            double slowest = Vehicles.Min(v => v.Speed), longest = Vehicles.Max(v => v.Axles.Max(a => a.Position));
            var responses = Model.InParallel(Vehicles.SelectMany(v => v.Axles).Append(standard).Select(RadiusOf).Distinct().ToList(),
                r => (Radius: r, Answer: Respond(model, pavement, r, slowest, longest, depths, temperatures))).ToDictionary(r => r.Radius, r => r.Answer);
            double cell = responses.Keys.Min() / 10, reach = responses.Values.Min(r => r.Reach);
            int half = (int)Math.Floor(reach / cell), length = 2 * half + 1 + (int)Math.Ceiling(longest / cell); // the strain comes back slowly, so it is followed until the last axle is away

            // one wheel that rolls past at some distance to the side; the same for many axles
            var rolling = new Dictionary<(double Radius, double Speed, int Border, double Side), double[][]>();
            double[][] Rolling(double radius, double speed, int border, double side)
            {
                var key = (radius, speed, border, Math.Round(Math.Abs(side), 6));
                return rolling.TryGetValue(key, out var found) ? found : rolling[key] = Roll(responses[radius], border, key.Item4, speed, cell, half, length);
            }

            // strains along, across and down at a place beside the middle of the track, while the vehicle rolls over it
            (double[] Distances, double[][] Strains) Pass(Vehicle v, int border, double side)
            {
                var sum = new[] { new double[length], new double[length], new double[length] };
                foreach (var axle in v.Axles)
                    foreach (double middle in axle.Twin > 0 ? new[] { -axle.Twin / 2, axle.Twin / 2 } : new[] { 0.0 })
                    {
                        var one = Rolling(RadiusOf(axle), v.Speed, border, side - middle);
                        for (int c = 0; c < 3; c++)
                            for (int i = 0; i < length; i++) sum[c][i] += Between(one[c], i - axle.Position / cell);
                    }
                return (Enumerable.Range(0, length).Select(i => (i - half) * cell).ToArray(), sum);
            }

            int lowest = PavementYear.LowestAsphalt(model), ground = lowest + 1;
            double Asphalt(double[] strain, int border, double speed)
            {
                double depth = -model.Layers[border].Top;
                double softer = PavementYear.Softening(model.Materials[border], PavementYear.At(depths, temperatures, depth), FatigueTemperature, FatigueStiffness, speed / (2 * pavement.Radius + depth));
                return Damage(strain, model.AsphaltFatigue) / softer;
            }

            // every place that may be the worst one: below the middle of the track, or below one wheel of a pair
            double[] SidesOf(IEnumerable<Axle> axles) => axles.Select(a => a.Twin / 2).Prepend(0).Distinct().ToArray();
            (double Asphalt, int Border, double Side, int Direction) worst = (-1, 0, 0, 0);
            (double Ground, double Side) below = (-1, 0);
            foreach (double side in SidesOf(Vehicles.SelectMany(v => v.Axles)))
            {
                for (int border = 0; border <= lowest; border++)
                    for (int direction = 0; direction < 2; direction++)
                    {
                        double all = Vehicles.Where(v => v.PerDay > 0).Sum(v => v.PerDay * Asphalt(Pass(v, border, side).Strains[direction], border, v.Speed));
                        if (all > worst.Asphalt) worst = (all, border, side, direction);
                    }
                double allGround = Vehicles.Where(v => v.PerDay > 0).Sum(v => v.PerDay * Damage(Pass(v, ground, side).Strains[2], model.SubgradeFatigue));
                if (allGround > below.Ground) below = (allGround, side);
            }

            return Vehicles.Select(v =>
            {
                var (distances, strains) = Pass(v, worst.Border, worst.Side);
                var down = Pass(v, ground, below.Side).Strains[2];
                var wheel = new Vehicle("", 1, v.Speed, new[] { standard });
                double asphalt = Asphalt(strains[worst.Direction], worst.Border, v.Speed), deep = Damage(down, model.SubgradeFatigue);
                double byWheel = SidesOf(wheel.Axles).Max(s => Enumerable.Range(0, lowest + 1).Max(b => Enumerable.Range(0, 2).Max(d => Asphalt(Pass(wheel, b, s).Strains[d], b, v.Speed))));
                double byWheelDeep = SidesOf(wheel.Axles).Max(s => Damage(Pass(wheel, ground, s).Strains[2], model.SubgradeFatigue));
                return new VehiclePass(v, distances, strains[0], strains[1], down,
                    model.AsphaltFatigue.IsSet ? asphalt : double.NaN, model.SubgradeFatigue.IsSet ? deep : double.NaN,
                    model.AsphaltFatigue.IsSet ? asphalt / byWheel : double.NaN, model.SubgradeFatigue.IsSet ? deep / byWheelDeep : double.NaN);
            }).ToArray();
        }

        /// <summary>
        /// The rises that a strain makes, starting and ending at 0: each peak with the fall before or after it ("rainflow"), so two axles
        /// that are close together count as one full rise and one small one. What is below 0 closes cracks and counts as 0.
        /// </summary>
        internal static List<double> Rises(IEnumerable<double> strain)
        {
            var turns = new List<double> { 0 };
            var rises = new List<double>();
            foreach (double value in strain.Select(s => Math.Max(s, 0)).Append(0))
            {
                if (value == turns[^1]) continue;
                // still on the same way up or down
                if (turns.Count > 1 && (value > turns[^1]) == (turns[^1] > turns[^2])) turns.RemoveAt(turns.Count - 1);
                turns.Add(value);
                while (turns.Count > 2 && Math.Abs(turns[^1] - turns[^2]) >= Math.Abs(turns[^2] - turns[^3]))
                {
                    rises.Add(Math.Abs(turns[^2] - turns[^3]));
                    turns.RemoveRange(turns.Count - 3, 2);
                    // what is left goes on in the direction it had before
                    if (turns.Count > 2 && (turns[^1] > turns[^2]) == (turns[^2] > turns[^3])) turns.RemoveAt(turns.Count - 2);
                }
            }
            return rises;
        }

        // Without a law, the fourth power still tells where the most happens.
        private static double Damage(double[] strain, FatigueLaw law) => Rises(strain).Sum(r => law.IsSet ? 1 / law.Repetitions(r) : Math.Pow(r, 4));

        private static Response Respond(Model model, Pavement pavement, double radius, double slowest, double longest, double[] depths, double[] temperatures)
        {
            var m = new Model();
            // what does not come back is left out, and so is the slow strain of the temperature
            (pavement with
            {
                Radius = radius, WheelSpacing = 0,
                Layers = pavement.Layers.Select(l => l with { Material = l.Material with { Plasticity = default, Thermal = l.Material.Thermal with { Expansion = 0 } } }).ToArray()
            }).ApplyTo(m);
            m.GivenTemperatures = m.Nodes.Select(p => PavementYear.At(depths, temperatures, -p.Y)).ToArray();
            double reach = m.Nodes.Max(n => n.X);
            if (m.Materials.Any(l => l.Relaxation.Length > 0)) m.AnalysisTime = (2 * reach + longest) / slowest;
            m.Analyse();

            int lowest = PavementYear.LowestAsphalt(model);
            var corners = Enumerable.Range(0, lowest + 1).Select(b => (Material: b, m.Layers[b].Top)).Append((Material: m.Layers.Length, m.Layers[^1].Top)).Select(b =>
                Enumerable.Range(0, m.ElementsNo * 3).Where(i => m.MaterialOf(i / 3) == b.Material && Math.Abs(m.Nodes[m.CornerNode(i)].Y - b.Top) <= 1e-9 * (1 + Math.Abs(b.Top)))
                    .GroupBy(i => m.Nodes[m.CornerNode(i)].X).OrderBy(g => g.Key).Select(g => (Radius: g.Key, Corner: g.First())).ToArray()).ToArray();
            var steps = Enumerable.Range(0, m.TimeSteps.Length).Select(s =>
            {
                m.ShowTimeStep(s);
                return new[] { ResultType.EpsilonX, ResultType.EpsilonZ, ResultType.EpsilonY }.Select(t => m.GetCornerValues(t, out _, out _)).ToArray();
            }).ToArray();
            double[][] Of(int type, (double Radius, int Corner)[] at) => steps.Select(s => at.Select(p => s[type][p.Corner]).ToArray()).ToArray();
            return new Response(m.TimeSteps.Select(s => s.Time).ToArray(),
                corners.Select(at => new Border(at.Select(p => p.Radius).ToArray(), Of(0, at), Of(1, at), Of(2, at))).ToArray(), reach);
        }

        // Entry i is for a wheel that is (i - half) cells beyond the place. The wheel is put on everywhere on its way and taken off again:
        // what was put on a time ago has grown since, by as much as the answer to a lasting load grew over the time.
        private static double[][] Roll(Response response, int border, double side, double speed, double cell, int half, int length)
        {
            var b = response.Borders[border];
            int count = 2 * half + 1;
            var result = new[] { new double[length], new double[length], new double[length] };
            var before = new[] { new double[count], new double[count], new double[count] };
            for (int s = 0; s < response.Times.Length; s++)
            {
                var now = new[] { new double[count], new double[count], new double[count] };
                for (int i = 0, k = 0; i <= half; i++)
                {
                    double x = i * cell, r = Math.Sqrt(x * x + side * side);
                    if (r > b.Radii[^1]) continue;
                    while (k < b.Radii.Length - 2 && b.Radii[k + 1] < r) k++;
                    double t = (r - b.Radii[k]) / (b.Radii[k + 1] - b.Radii[k]);
                    double On(double[] v) => v[k] + t * (v[k + 1] - v[k]);
                    double radial = On(b.Radial[s]), hoop = On(b.Hoop[s]), cos2 = r > 0 ? x * x / (r * r) : 1;
                    now[0][half + i] = now[0][half - i] = radial * cos2 + hoop * (1 - cos2);
                    now[1][half + i] = now[1][half - i] = radial * (1 - cos2) + hoop * cos2;
                    now[2][half + i] = now[2][half - i] = -On(b.Vertical[s]);
                }
                for (int c = 0; c < 3; c++)
                {
                    if (s == 0) Array.Copy(now[c], result[c], count);
                    else
                    {
                        var growth = now[c].Zip(before[c], (n, o) => n - o).ToArray();
                        double near = speed * response.Times[s - 1] / cell, far = speed * response.Times[s] / cell; // how far back, in cells
                        if (far - near < 1)
                            for (int i = 0; i < length; i++) result[c][i] += (Between(growth, i - near) + Between(growth, i - far)) / 2;
                        else
                        {
                            // the mean over the way in between
                            var sum = new double[count];
                            for (int i = 1; i < count; i++) sum[i] = sum[i - 1] + (growth[i] + growth[i - 1]) / 2;
                            double Until(double at) => at <= 0 ? 0 : at >= count - 1 ? sum[^1] : Between(sum, at);
                            for (int i = 0; i < length; i++) result[c][i] += (Until(i - near) - Until(i - far)) / (far - near);
                        }
                    }
                    before[c] = now[c];
                }
            }
            return result;
        }

        private static double Between(double[] values, double at)
        {
            // shortcut: nothing comes from beyond the mesh, where a wheel is hardly felt; use a larger mesh if that matters
            if (at < 0 || at > values.Length - 1) return 0;
            int i = Math.Min((int)at, values.Length - 2);
            return values[i] + (at - i) * (values[i + 1] - values[i]);
        }
    }
}
