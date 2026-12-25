using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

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
    public sealed record VehiclePass(Vehicle Vehicle, double[] Distances, double[] Along, double[] Across, double[] Ground, double AsphaltDamage, double GroundDamage, double AsphaltWheels, double GroundWheels)
    {
        /// <summary>What the first pass leaves for good at the middle of the track; NaN if no material yields or it was not asked for.</summary>
        public double Settlement { get; init; }

        /// <summary>How many wheels of the model leave the same rut.</summary>
        public double RutWheels { get; init; }
    }

    /// <param name="Temperatures">At the depths that belong to it.</param>
    /// <param name="Days">How many days of traffic pass in this state; less than 1 for a part of a day.</param>
    /// <param name="Ground">Stiffness of the lowest layer, as a share of the one in the model.</param>
    public sealed record RoadState(double[] Temperatures, double Days, double Ground = 1);

    /// <summary>What each vehicle does in one state of the road, at the places where all of them do the most in all states.</summary>
    public sealed record VehicleState(RoadState Road, VehiclePass[] Passes);

    /// <summary>
    /// Vehicles that roll over a layered pavement. The answer of the pavement to a load that is put on and stays, at every distance and time,
    /// is computed for each size of wheel; a rolling wheel is the sum of such loads, and a vehicle is the sum of its wheels.
    /// This is exact for elastic and viscoelastic layers. Every wheel has the pressure of the model, a heavier one a larger circle.
    /// </summary>
    /// <param name="FatigueTemperature">As in <see cref="PavementYear"/>.</param>
    /// <param name="FatigueStiffness">As in <see cref="PavementYear"/>.</param>
    public sealed record VehicleTraffic(Vehicle[] Vehicles, double FatigueTemperature, double FatigueStiffness)
    {
        /// <summary>As in <see cref="PavementYear"/>.</summary>
        public double RutExponent { get; init; } = 0.45;

        /// <summary>As in <see cref="PavementYear"/>.</summary>
        public double RutLimit { get; init; } = 15;

        /// <summary>Traffic in equal parts of the day, from midnight on; only their ratio counts.</summary>
        public double[] Shares { get; init; } = { 1 };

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
            PavementYear.ValidateShares(Shares);
            if (!(RutExponent > 0 && RutExponent <= 1)) throw new InvalidOperationException("The exponent of the rut must be above 0 and at most 1.");
            if (!(RutLimit > 0) || double.IsInfinity(RutLimit)) throw new InvalidOperationException("The depth of the rut must be above 0.");
            if (!double.IsFinite(FatigueTemperature + FatigueStiffness)) throw new InvalidOperationException("The temperature and the exponent of the fatigue law must be finite numbers.");
        }

        /// <summary>The temperature over the depth below the middle of the load, as the model shows it now. It must have temperatures.</summary>
        public static (double[] Depths, double[] Temperatures) Profile(Model m)
        {
            var axis = Enumerable.Range(0, m.NodesNo).Where(i => m.Nodes[i].X == 0).DistinctBy(i => m.Nodes[i].Y).OrderByDescending(i => m.Nodes[i].Y).ToArray();
            return (axis.Select(i => -m.Nodes[i].Y).ToArray(), axis.Select(i => m.Temperatures[i]).ToArray());
        }

        /// <summary>The depths, and the temperature of each hour of a day that is like the day before, from the air or the given temperature at the surface of a pavement.</summary>
        public static (double[] Depths, double[][] Hourly) Day(Model m)
        {
            // the load is on the last but one edge of the outline of a pavement
            var beside = m.Conditions.FirstOrDefault(c => c.IsHeat && !c.IsPoint && c.First <= Pavement.LoadedEdge && c.First + c.Count > Pavement.LoadedEdge);
            if (beside is not { Curve: > 0 } || m.Curves[beside.Curve - 1] is not { Period: 86400 } curve)
                throw new InvalidOperationException("A day needs weather at the surface: draw Air on its edges, with \"Weather of a day...\" as the time curve, which repeats after 86400 s.");
            bool isAir = beside.Kind == ConditionKind.HeatExchange;
            // as the analysis of the model does it
            var outside = curve with { Points = curve.Points.Select(p => (p.Time, m.TemperatureFor(beside, p.Factor))).ToArray() };
            var heat = new HeatDown(m, 24);
            return (heat.Depths, heat.OneDay(outside, isAir ? beside.Y : double.PositiveInfinity));
        }

        /// <summary>The states of the 24 hours, each with its share of the traffic of a day.</summary>
        public RoadState[] Hours(double[][] hourly)
            => hourly.Select((t, h) => new RoadState(t, Shares[h * Shares.Length / 24] / Shares.Sum() * Shares.Length / 24)).ToArray();

        public VehiclePass[] Run(Model model, double[] depths, double[] temperatures) => Run(model, depths, new[] { new RoadState(temperatures, 1) }, false)[0].Passes;

        /// <summary>Lets the vehicles pass in several states of the road, and finds the places where all of them together do the most.</summary>
        /// <param name="withRuts">Also what each vehicle leaves for good, if a material yields.</param>
        /// <param name="done">Told after each part, with how many there are.</param>
        public VehicleState[] Run(Model model, double[] depths, RoadState[] states, bool withRuts, Action<int, int> done = null, CancellationToken cancel = default)
        {
            Validate();
            var pavement = Pavement.Of(model);
            if (pavement is not { Type: ProblemTypes.Axisymmetric } || model.Layers.Length == 0)
                throw new InvalidOperationException("Vehicles need an axisymmetric pavement with at least one layer on the ground, as made by File, Pavement.");
            if (!(pavement.Pressure > 0)) throw new InvalidOperationException("Vehicles need the pressure of the wheels: that of the model must be above 0.");
            if (model.Materials.Any(m => m.Friction != null)) throw new InvalidOperationException("Wheels can only be added up on layers that do not open or slip with friction: use bonds.");
            withRuts &= model.Materials.Any(m => m.Plasticity.IsSet);

            double RadiusOf(Axle a) => Math.Round(Math.Sqrt(a.Load / (a.Twin > 0 ? 2 : 1) / (Math.PI * pavement.Pressure)), 6);
            var standard = new Axle(0, Math.PI * pavement.Radius * pavement.Radius * pavement.Pressure * (pavement.WheelSpacing > 0 ? 2 : 1), pavement.WheelSpacing);
            double slowest = Vehicles.Min(v => v.Speed), longest = Vehicles.Max(v => v.Axles.Max(a => a.Position));
            var radii = Vehicles.SelectMany(v => v.Axles).Append(standard).Select(RadiusOf).Distinct().ToArray();
            // the wheel of the model, and the largest one of all, roll as fast as the first vehicle
            var rutting = !withRuts ? Array.Empty<Vehicle>() : Vehicles.Append(new Vehicle("The wheel of the model", 1, Vehicles[0].Speed, new[] { standard })).ToArray();
            var largest = new Vehicle("The largest wheel", 1, Vehicles[0].Speed, new[] { rutting.SelectMany(v => v.Axles).Append(standard).MaxBy(RadiusOf) with { Position = 0 } });
            int ready = 0, count = states.Length * (radii.Length + (withRuts ? 1 : 0));
            T Told<T>(T result)
            {
                done?.Invoke(Interlocked.Increment(ref ready), count);
                return result;
            }

            var answers = Model.InParallel(states.SelectMany(s => radii.Select(r => (State: s, Radius: r))),
                p => Told(Respond(model, pavement, p.Radius, slowest, longest, depths, p.State, states.Length > 1, cancel)), cancel);
            double cell = radii.Min() / 10, reach = answers.Min(a => a.Reach);
            int half = (int)Math.Floor(reach / cell), length = 2 * half + 1 + (int)Math.Ceiling(longest / cell); // the strain comes back slowly, so it is followed until the last axle is away
            int lowest = PavementYear.LowestAsphalt(model), ground = lowest + 1;

            // every place that may be the worst one: below the middle of the track, or below one wheel of a pair
            double[] SidesOf(IEnumerable<Axle> axles) => axles.Select(a => a.Twin / 2).Prepend(0).Distinct().ToArray();
            var places = (from side in SidesOf(Vehicles.SelectMany(v => v.Axles)) from border in Enumerable.Range(0, lowest + 1) from direction in new[] { 0, 1 } select (Side: side, Border: border, Direction: direction)).ToArray();
            var sides = SidesOf(Vehicles.SelectMany(v => v.Axles));

            var roads = Model.InParallel(Enumerable.Range(0, states.Length), s =>
            {
                var road = new Road(radii.Select((r, i) => (r, answers[s * radii.Length + i])).ToDictionary(r => r.r, r => r.Item2), RadiusOf, cell, half, length);
                double Asphalt(Vehicle v, (double Side, int Border, int Direction) at)
                {
                    double depth = -model.Layers[at.Border].Top;
                    double softer = PavementYear.Softening(model.Materials[at.Border], PavementYear.At(depths, states[s].Temperatures, depth), FatigueTemperature, FatigueStiffness, v.Speed / (2 * pavement.Radius + depth));
                    return Damage(road.Pass(v, at.Border, at.Side)[at.Direction], model.AsphaltFatigue) / softer;
                }
                double Ground(Vehicle v, double side) => Damage(road.Pass(v, ground, side)[2], model.SubgradeFatigue);
                return (Road: road, Asphalt: Vehicles.Select(v => places.Select(p => Asphalt(v, p)).ToArray()).ToArray(), Ground: Vehicles.Select(v => sides.Select(p => Ground(v, p)).ToArray()).ToArray(),
                    Wheels: Vehicles.Select(v =>
                    {
                        var wheel = new Vehicle("", 1, v.Speed, new[] { standard });
                        return (Asphalt: (from side in SidesOf(wheel.Axles) from border in Enumerable.Range(0, lowest + 1) from direction in new[] { 0, 1 } select Asphalt(wheel, (side, border, direction))).Max(),
                            Ground: SidesOf(wheel.Axles).Max(side => Ground(wheel, side)));
                    }).ToArray());
            }, cancel);
            int Worst(int among, Func<int, int, int, double> of)
                => Enumerable.Range(0, among).MaxBy(p => Enumerable.Range(0, states.Length).Sum(s => states[s].Days * Vehicles.Select((v, k) => v.PerDay > 0 ? v.PerDay * of(s, k, p) : 0).Sum()));
            int worst = Worst(places.Length, (s, k, p) => roads[s].Asphalt[k][p]), below = Worst(sides.Length, (s, k, p) => roads[s].Ground[k][p]);

            var ruts = withRuts ? Ruts() : null;
            var distances = Enumerable.Range(0, length).Select(i => (i - half) * cell).ToArray();
            double Known(FatigueLaw law, double damage) => law.IsSet ? damage : double.NaN;
            return states.Select((state, s) => new VehicleState(state, Vehicles.Select((v, k) =>
            {
                var (road, asphalt, deep, wheels) = roads[s];
                var strains = road.Pass(v, places[worst].Border, places[worst].Side);
                return new VehiclePass(v, distances, strains[0], strains[1], road.Pass(v, ground, sides[below])[2],
                    Known(model.AsphaltFatigue, asphalt[k][worst]), Known(model.SubgradeFatigue, deep[k][below]),
                    Known(model.AsphaltFatigue, asphalt[k][worst] / wheels[k].Asphalt), Known(model.SubgradeFatigue, deep[k][below] / wheels[k].Ground))
                {
                    Settlement = withRuts ? ruts[s][k] : double.NaN,
                    RutWheels = withRuts ? Math.Pow(ruts[s][k] / ruts[s][Vehicles.Length], 1 / RutExponent) : double.NaN
                };
            }).ToArray())).ToArray();

            // Settlement by each vehicle in each state. The largest wheel passes in all of them, and every vehicle in those that make up 90 % of its rut.
            // In the others, which matter little, the share of that wheel is taken over from states where it leaves about as much.
            // shortcut: the sum stays within about 1 %, but a light vehicle in a cool hour can be 30 % off; follow every vehicle in every state if that is needed.
            double[][] Ruts()
            {
                var wheel = Model.InParallel(states, s => Told(Settle(model, pavement, largest, RadiusOf, depths, s, cancel)), cancel);
                double Share(int s) => Math.Pow(Math.Max(wheel[s], 0), 1 / RutExponent);
                var order = Enumerable.Range(0, states.Length).OrderByDescending(s => wheel[s]).ToArray();
                double all = order.Sum(Share), sum = 0;
                int most = order.TakeWhile(s => (sum += Share(s)) - Share(s) < 0.9 * all).Count();
                var rest = order.Skip(most).Where(s => wheel[s] > 0.01 * wheel[order[0]]).ToArray();
                // few states are all followed; otherwise also two of the rest, one in the middle and the coolest
                var followed = (states.Length <= 5 ? order : order.Take(most).Concat(rest.Length > 0 ? new[] { rest[rest.Length / 2], rest[^1] } : rest)).Distinct().OrderBy(s => wheel[s]).ToArray();
                count += followed.Length * rutting.Length;
                var left = Model.InParallel(followed.SelectMany(s => rutting.Select(v => (State: s, Vehicle: v))), p => Told(Settle(model, pavement, p.Vehicle, RadiusOf, depths, states[p.State], cancel)), cancel);
                return Enumerable.Range(0, states.Length).Select(s => rutting.Select((_, k) =>
                {
                    int same = Array.IndexOf(followed, s);
                    if (same >= 0) return left[same * rutting.Length + k];
                    if (!(wheel[s] > 0)) return 0;
                    double Part(int i) => wheel[followed[i]] > 0 ? left[i * rutting.Length + k] / wheel[followed[i]] : 0;
                    int next = Array.FindIndex(followed, f => wheel[f] >= wheel[s]);
                    if (next <= 0) return wheel[s] * Part(next < 0 ? followed.Length - 1 : 0);
                    double low = Math.Max(wheel[followed[next - 1]], 1e-9 * wheel[s]), high = wheel[followed[next]];
                    double share = high > low ? Math.Log(wheel[s] / low) / Math.Log(high / low) : 0;
                    return wheel[s] * (Part(next - 1) + share * (Part(next) - Part(next - 1)));
                }).ToArray()).ToArray();
            }
        }

        /// <summary>What passes in one state add to the rut: settlement^(1/b) * passes, as in <see cref="PavementYear.RutShare"/>.</summary>
        public double RutShare(VehiclePass pass) => Math.Pow(Math.Max(pass.Settlement, 0), 1 / RutExponent) * pass.Vehicle.PerDay;

        // Strains while vehicles roll over the road in one state.
        private sealed class Road
        {
            private readonly Dictionary<double, Response> responses;
            private readonly Func<Axle, double> radiusOf;
            private readonly double cell;
            private readonly int half, length;

            // one wheel that rolls past at some distance to the side; the same for many axles
            private readonly Dictionary<(double Radius, double Speed, int Border, double Side), double[][]> rolling = new Dictionary<(double, double, int, double), double[][]>();

            public Road(Dictionary<double, Response> responses, Func<Axle, double> radiusOf, double cell, int half, int length)
                => (this.responses, this.radiusOf, this.cell, this.half, this.length) = (responses, radiusOf, cell, half, length);

            private double[][] Rolling(double radius, double speed, int border, double side)
            {
                var key = (radius, speed, border, Math.Round(Math.Abs(side), 6));
                return rolling.TryGetValue(key, out var found) ? found : rolling[key] = Roll(responses[radius], border, key.Item4, speed, cell, half, length);
            }

            /// <summary>Strains along, across and down at a place beside the middle of the track, while the vehicle rolls over it.</summary>
            public double[][] Pass(Vehicle v, int border, double side)
            {
                var sum = new[] { new double[length], new double[length], new double[length] };
                foreach (var axle in v.Axles)
                    foreach (double middle in axle.Twin > 0 ? new[] { -axle.Twin / 2, axle.Twin / 2 } : new[] { 0.0 })
                    {
                        var one = Rolling(radiusOf(axle), v.Speed, border, side - middle);
                        for (int c = 0; c < 3; c++)
                            for (int i = 0; i < length; i++) sum[c][i] += Between(one[c], i - axle.Position / cell);
                    }
                return sum;
            }
        }

        // What one pass leaves for good at the middle of the track. The axles press one after the other on the same place, each for as long as its wheel is
        // felt in the middle of the asphalt; of a pair of wheels only one, because two of them would not be axisymmetric.
        private static double Settle(Model model, Pavement pavement, Vehicle v, Func<Axle, double> radiusOf, double[] depths, RoadState state, CancellationToken cancel)
        {
            const double alike = 1.06; // radii that differ by less become one, with a little more or less pressure
            var circles = new List<List<double>>();
            foreach (double r in v.Axles.Select(radiusOf).Distinct().OrderBy(r => r))
                if (circles.Count > 0 && r < alike * circles[^1][0]) circles[^1].Add(r);
                else circles.Add(new List<double> { r });
            var radii = circles.Select(c => (c[0] + c[^1]) / 2).ToArray();

            var m = On(model, pavement, radii[^1], depths, state, true);
            m.HasFewSteps = true;
            m.Cancel = cancel;
            // the axis, the circles from the outside in, and one curve for each ring between them
            if (radii.Length > 1)
            {
                var outline = m.Contours[0];
                m.MeshSize = Math.Min(m.MeshSize, radii[0] / 8);
                MeshGenerator.Generate(m, new[] { outline.SkipLast(1).Concat(radii.SkipLast(1).Reverse().Select(r => (r, 0.0))).Append(outline[^1]).ToArray() });
                m.GivenTemperatures = m.Nodes.Select(p => PavementYear.At(depths, state.Temperatures, -p.Y)).ToArray();
            }
            double asphalt = -model.Layers[PavementYear.LowestAsphalt(model)].Top;
            var pulses = v.Axles.Select(a =>
            {
                double own = radiusOf(a);
                int circle = circles.FindIndex(c => c.Contains(own));
                return (Circle: circle, Curve: TimeCurve.Pulses("", PulseShape.Haversine, (2 * radii[circle] + asphalt) / v.Speed, new[] { a.Position / v.Speed }, new[] { own * own / (radii[circle] * radii[circle]) }, 0));
            }).ToArray();
            m.Curves = Enumerable.Range(0, radii.Length).Select(i => radii.Length - 1 - i).Select(ring =>
            {
                var on = pulses.Where(p => p.Circle >= ring).Select(p => p.Curve).ToArray();
                return new TimeCurve("", 0, on.SelectMany(c => c.Points.Select(p => p.Time)).Append(0).Distinct().OrderBy(t => t).Select(t => (t, on.Sum(c => c.At(t, true)))).ToArray());
            }).ToArray();
            var pressure = m.Conditions.Single(c => c.Kind == ConditionKind.Pressure);
            m.Conditions = m.Conditions.Where(c => c != pressure).Concat(m.Curves.Select((_, i) => pressure with { First = pressure.First + i, Curve = i + 1 })).ToArray();
            m.AnalysisTime = m.Curves.Max(c => c.Points[^1].Time) + PavementYear.Rest;
            string name = $"{v.Name}, surface at {state.Temperatures[0]:F0}\u00b0";
            try
            {
                m.Analyse();
            }
            catch (InvalidOperationException e)
            {
                throw new InvalidOperationException($"{name}: {e.Message}", e);
            }
            if (m.Failure != null) throw new InvalidOperationException($"{name}: {m.Failure}");
            return -m.TimeSteps[^1].Deformations[2 * Enumerable.Range(0, m.NodesNo).MinBy(i => Math.Abs(m.Nodes[i].X) + Math.Abs(m.Nodes[i].Y)) + 1];
        }

        // The pavement in a state, under one wheel. The slow strain of the temperature is left out.
        private static Model On(Model model, Pavement pavement, double radius, double[] depths, RoadState state, bool yields)
        {
            var m = new Model();
            (pavement with
            {
                Radius = radius, WheelSpacing = 0,
                Layers = pavement.Layers.Select((l, i) => l with
                {
                    Material = l.Material with
                    {
                        YoungModulus = l.Material.YoungModulus * (i == pavement.Layers.Length - 1 ? state.Ground : 1),
                        Plasticity = yields ? l.Material.Plasticity : default, Thermal = l.Material.Thermal with { Expansion = 0 }
                    }
                }).ToArray()
            }).ApplyTo(m);
            m.GivenTemperatures = m.Nodes.Select(p => PavementYear.At(depths, state.Temperatures, -p.Y)).ToArray();
            return m;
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

        private static Response Respond(Model model, Pavement pavement, double radius, double slowest, double longest, double[] depths, RoadState state, bool hasFewSteps, CancellationToken cancel)
        {
            var m = On(model, pavement, radius, depths, state, false); // what does not come back is not wanted here
            m.HasFewSteps = hasFewSteps;
            m.Cancel = cancel;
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
