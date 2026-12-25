using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace FEMaster.Core
{
    /// <param name="Temperature">Mean temperature of the surface (not of the air) in the middle of the month.</param>
    /// <param name="Swing">How far the surface goes above and below the mean on a day.</param>
    /// <param name="Wheels">Passes in the wheel track on a day.</param>
    /// <param name="Ground">Stiffness of the lowest layer, as a share of the one in the model; below 1 when it is wet or thaws.</param>
    public readonly record struct PavementMonth(double Temperature, double Swing, double Wheels, double Ground = 1);

    /// <summary>What a wheel does in one part of the day in one month.</summary>
    /// <param name="Part">Index of the part of the day.</param>
    /// <param name="Asphalt">Mean temperature in the middle of the asphalt.</param>
    /// <param name="Wheels">Passes in a year.</param>
    /// <param name="AsphaltStrain">Largest tension at the bottom of the asphalt while a wheel passes.</param>
    /// <param name="AsphaltDamage">Share of the life of the asphalt that the wheels of a year use up; NaN without a fatigue law.</param>
    /// <param name="Settlement">What the first wheel leaves for good at the middle of its track; NaN if no material yields.</param>
    public sealed record PavementState(int Month, int Part, double Surface, double Asphalt, double Wheels, double AsphaltStrain, double SubgradeStrain, double AsphaltDamage, double SubgradeDamage, double Settlement);

    /// <param name="States">Month by month, with the parts of the day inside.</param>
    /// <param name="Constant">All wheels of the year at the mean temperature of the year, to see what the climate does.</param>
    /// <param name="AsphaltTemperatures">In the middle of the asphalt, for every hour of the year.</param>
    public sealed record PavementYearResult(PavementState[] States, PavementState Constant, double[] SurfaceTemperatures, double[] AsphaltTemperatures)
    {
        /// <summary>Shares of the vehicles in the fatigue of the asphalt, the damage of the ground and the rut of a year; empty if the wheel of the model passed.</summary>
        public (string Name, double Asphalt, double Ground, double Rut)[] Vehicles { get; init; } = Array.Empty<(string, double, double, double)>();
    }

    /// <summary>
    /// A year of temperature and traffic on a layered pavement. The heat goes down through the layers hour by hour; then one wheel passes in every
    /// part of the day of every month, and what it does is multiplied by the number of wheels and added up. Times are in seconds.
    /// </summary>
    /// <param name="Traffic">Share of the wheels in equal parts of the day, from midnight on; only their ratio counts.</param>
    /// <param name="HottestHour">When the surface is warmest.</param>
    /// <param name="Speed">Of the wheels, in units of length per second.</param>
    /// <param name="Growth">More traffic each year, 0.02 = 2 %.</param>
    /// <param name="FatigueTemperature">At which the fatigue law of the asphalt was measured.</param>
    /// <param name="FatigueStiffness">Exponent K3 of the stiffness: N = K1 * strain^-K2 * (E / E at that temperature)^-K3. 0 = the law is the same at every temperature.</param>
    /// <param name="RutExponent">b of the settlement after N equal wheels, that of the first * N^b. 1 = every wheel leaves as much as the first.</param>
    /// <param name="RutLimit">Depth of the rut that ends the life of the pavement.</param>
    public sealed record PavementYear(PavementMonth[] Months, double[] Traffic, double HottestHour, double Speed, double Growth, double FatigueTemperature, double FatigueStiffness, double RutExponent, double RutLimit)
    {
        private const int Hours = 8760, Day = 24;

        internal const double Rest = 1e6; // seconds after the wheel, until what comes back by itself has done so

        public void Validate()
        {
            if (Months.Length != 12) throw new InvalidOperationException("A year needs 12 months.");
            if (!Months.All(m => double.IsFinite(m.Temperature) && m.Swing >= 0 && double.IsFinite(m.Swing) && m.Wheels >= 0 && double.IsFinite(m.Wheels) && m.Ground > 0 && double.IsFinite(m.Ground)))
                throw new InvalidOperationException("Daily swing and wheels cannot be negative, and the stiffness of the ground must be above 0.");
            ValidateShares(Traffic);
            if (!(HottestHour >= 0 && HottestHour <= Day)) throw new InvalidOperationException("The hottest hour must be from 0 to 24.");
            if (!(Speed > 0) || double.IsInfinity(Speed)) throw new InvalidOperationException("The speed must be above 0.");
            if (!(RutExponent > 0 && RutExponent <= 1)) throw new InvalidOperationException("The exponent of the rut must be above 0 and at most 1.");
            if (!(RutLimit > 0) || double.IsInfinity(RutLimit)) throw new InvalidOperationException("The depth of the rut must be above 0.");
            if (!(Growth > -1) || !double.IsFinite(Growth + FatigueTemperature + FatigueStiffness)) throw new InvalidOperationException("The growth of the traffic must be above -100 %.");
        }

        /// <summary>Mean, swing and hottest hour of the surface of a pavement under weather that is the same every day; the closest wave of a day.</summary>
        public static (double Mean, double Swing, double HottestHour) SurfaceOf(Model model, TimeCurve surroundings, double exchange)
        {
            var hours = new HeatDown(model, Day).OneDay(surroundings, exchange).Select(t => t[0]).ToArray();
            double Wave(Func<double, double> of) => hours.Select((t, h) => t * of(2 * Math.PI * (h + 0.5) / Day)).Sum() * 2 / Day;
            double cos = Wave(Math.Cos), sin = Wave(Math.Sin);
            return (hours.Average(), Math.Sqrt(cos * cos + sin * sin), (Math.Atan2(sin, cos) / (2 * Math.PI) * Day + Day) % Day);
        }

        /// <summary>Whether asphalt gains so much strength under the pressure of the wheel that it yields below, where it is pulled, and not near the hot surface.</summary>
        public static bool RutIsBelow(Model model) => Enumerable.Range(0, LowestAsphalt(model) + 1).Any(i => model.Materials[i].Plasticity is { IsSet: true, Friction: > 0 });

        internal static void ValidateShares(double[] parts)
        {
            if (parts.Length == 0 || Day % parts.Length != 0 || !parts.All(t => t >= 0 && double.IsFinite(t)) || !(parts.Sum() > 0))
                throw new InvalidOperationException("The traffic needs 1, 2, 3, 4, 6, 8, 12 or 24 parts of the day, with shares from 0 on and not all 0.");
        }

        /// <summary>
        /// Settlement^(1/b) * wheels. These can be added up over different states, in any order, because each state goes on
        /// from the settlement that is there already ("strain hardening"); the rut is their sum^b.
        /// </summary>
        public double RutShare(PavementState s) => Math.Pow(Math.Max(s.Settlement, 0), 1 / RutExponent) * s.Wheels;

        public double Rut(double shares) => Math.Pow(shares, RutExponent);

        public double RutLife(double sharesOfOneYear) => Life(sharesOfOneYear, Math.Pow(RutLimit, 1 / RutExponent));

        /// <summary>How many times the first year the traffic adds up to in some years.</summary>
        public double Traffics(double years) => Growth == 0 ? years : (Math.Pow(1 + Growth, years) - 1) / Growth;

        /// <summary>Years until the damage reaches the limit, if the first year does this much and the traffic grows; infinite if it never does.</summary>
        public double Life(double ofOneYear, double limit = 1)
        {
            if (!(ofOneYear > 0)) return double.PositiveInfinity;
            double years = limit / ofOneYear;
            if (Growth == 0) return years;
            double inside = 1 + years * Growth; // first year * ((1 + g)^n - 1) / g = limit
            return inside > 0 ? Math.Log(inside) / Math.Log(1 + Growth) : double.PositiveInfinity;
        }

        /// <param name="done">Told after each part, with how many there are.</param>
        /// <param name="traffic">Vehicles that pass instead of the wheel of the model. The wheels of the months then only tell how the traffic changes over the year.</param>
        public PavementYearResult Run(Model model, Action<int, int> done = null, CancellationToken cancel = default, VehicleTraffic traffic = null)
        {
            Validate();
            var pavement = Pavement.Of(model) ?? throw new InvalidOperationException("The year needs a pavement: level layers under one load, as made by File, Pavement.");
            if (model.Layers.Length == 0) throw new InvalidOperationException("The year needs at least one layer on the ground.");

            double asphalt = -model.Layers[LowestAsphalt(model)].Top;
            var (depths, profiles) = Heat(model);
            // the load spreads with the depth; in the middle of the asphalt the wheel is felt over this length
            double duration = (2 * pavement.Radius + asphalt) / Speed;

            int parts = Traffic.Length;
            double year = Hours / Day, all = Traffic.Sum(), wheels = Months.Sum(m => m.Wheels) * year / 12;
            double[] Mean(IEnumerable<int> hours)
            {
                var sum = new double[depths.Length];
                int count = 0;
                foreach (int h in hours)
                {
                    for (int i = 0; i < sum.Length; i++) sum[i] += profiles[h][i];
                    count++;
                }
                return sum.Select(s => s / count).ToArray();
            }

            var cases = (from m in Enumerable.Range(0, 12)
                         from p in Enumerable.Range(0, parts)
                         select (Month: m, Part: p, Profile: Mean(Enumerable.Range(0, Hours).Where(h => MonthOf(h) == m && h % Day * parts / Day == p)),
                             Wheels: Months[m].Wheels * year / 12 * Traffic[p] / all, Months[m].Ground))
                .Append((-1, -1, Mean(Enumerable.Range(0, Hours)), wheels, 1)).ToList();
            if (traffic != null) return WithVehicles();
            int ready = 0;
            var states = Model.InParallel(cases, c =>
            {
                var state = Pass(model, duration, asphalt, depths, c.Profile, c.Month, c.Part, c.Wheels, c.Ground, cancel);
                done?.Invoke(Interlocked.Increment(ref ready), cases.Count);
                return state;
            }, cancel);
            return Result(states);

            PavementYearResult Result(IReadOnlyList<PavementState> all)
                => new PavementYearResult(all.SkipLast(1).ToArray(), all[^1], profiles.Select(p => p[0]).ToArray(), profiles.Select(p => At(depths, p, asphalt / 2)).ToArray());

            PavementYearResult WithVehicles()
            {
                if (!(wheels > 0)) throw new InvalidOperationException("Some month needs wheels above 0, which tell how the vehicles are spread over the year.");
                var own = traffic with { FatigueTemperature = FatigueTemperature, FatigueStiffness = FatigueStiffness, RutExponent = RutExponent, RutLimit = RutLimit };
                double Days(double wheelsNow) => year * wheelsNow / wheels;
                // the last one is only for comparison, so nothing passes in it
                var found = own.Run(model, depths, cases.Select(c => new RoadState(c.Profile, c.Month < 0 ? 0 : Days(c.Wheels), c.Ground)).ToArray(), true, done, cancel);
                double perDay = own.Vehicles.Sum(v => v.PerDay);
                double Sum(VehicleState s, Func<VehiclePass, double> of) => s.Passes.Where(p => p.Vehicle.PerDay > 0).Sum(of);
                var sums = found.Select((s, i) =>
                {
                    var c = cases[i];
                    double days = Days(c.Wheels);
                    return new PavementState(c.Month, c.Part, c.Profile[0], At(depths, c.Profile, asphalt / 2), days * perDay, s.Passes.Max(p => Math.Max(p.Across.Max(), p.Along.Max())), s.Passes.Max(p => p.Ground.Max()),
                        days * Sum(s, p => p.Vehicle.PerDay * p.AsphaltDamage), days * Sum(s, p => p.Vehicle.PerDay * p.GroundDamage),
                        Rut(Sum(s, own.RutShare) / perDay)); // of a pass that stands for all of them
                }).ToArray();
                double Of(int vehicle, Func<VehiclePass, double> of) => own.Vehicles[vehicle].PerDay > 0 ? found.Sum(s => s.Road.Days * of(s.Passes[vehicle])) : 0;
                double cracks = sums.SkipLast(1).Sum(s => s.AsphaltDamage), deep = sums.SkipLast(1).Sum(s => s.SubgradeDamage), rut = sums.SkipLast(1).Sum(RutShare);
                return Result(sums) with
                {
                    Vehicles = own.Vehicles.Select((v, k) => (v.Name, Of(k, p => v.PerDay * p.AsphaltDamage) / cracks, Of(k, p => v.PerDay * p.GroundDamage) / deep, Of(k, own.RutShare) / rut)).ToArray()
                };
            }
        }

        // Its index among the materials, and that of the layer below it.
        internal static int LowestAsphalt(Model m) => Math.Clamp(m.AsphaltLayers, 1, m.Layers.Length) - 1;

        private static int MonthOf(int hour) => hour * 12 / Hours;

        /// <summary>Temperature of the surface at an hour of the year.</summary>
        public double Surface(double hour)
        {
            double at = hour / Hours * 12 - 0.5;
            int before = (int)Math.Floor(at);
            double share = at - before;
            var (a, b) = (Months[(before + 12) % 12], Months[(before + 1) % 12]);
            return a.Temperature + share * (b.Temperature - a.Temperature) + (a.Swing + share * (b.Swing - a.Swing)) * Math.Cos(2 * Math.PI * (hour - HottestHour) / Day);
        }

        internal static double At(double[] depths, double[] profile, double depth)
        {
            int i = Array.FindIndex(depths, d => d >= depth);
            if (i <= 0) return i == 0 ? profile[0] : profile[^1];
            return profile[i - 1] + (depth - depths[i - 1]) / (depths[i] - depths[i - 1]) * (profile[i] - profile[i - 1]);
        }

        // Heat that goes straight down, through as much ground as a year reaches. The surface has the given temperature.
        internal (double[] Depths, double[][] Hourly) Heat(Model model)
        {
            var heat = new HeatDown(model, Hours);
            var now = new double[heat.Depths.Length];
            Array.Fill(now, Months.Average(m => m.Temperature));
            var result = new double[Hours][];
            const int years = 3; // the first two take away what the start left
            for (int s = 1; s <= years * Hours; s++)
            {
                now = heat.Step(now, 3600, 0, Surface(s % Hours), double.PositiveInfinity);
                if (s >= (years - 1) * Hours) result[s % Hours] = now;
            }
            return (heat.Depths, result);
        }

        // How many times more repetitions asphalt can take at a temperature than at the one of its fatigue law, for the same strain.
        internal static double Softening(Material asphalt, double temperature, double lawTemperature, double exponent, double frequency)
        {
            double Stiffness(double at) => MaterialFit.Modulus(asphalt, at, frequency).Size;
            return exponent == 0 ? 1 : Math.Pow(Stiffness(temperature) / Stiffness(lawTemperature), -exponent);
        }

        private PavementState Pass(Model model, double duration, double asphalt, double[] depths, double[] profile, int month, int part, double wheels, double ground, CancellationToken cancel)
        {
            var m = model.Snapshot();
            m.ClearResults();
            // the slow change of the temperature gives no stress here; it only makes the layers softer or stiffer
            m.ProjectMaterial = m.ProjectMaterial with { Thermal = m.Thermal with { Expansion = 0 } };
            m.Layers = m.Layers.Select((l, i) => l with { Thermal = l.Thermal with { Expansion = 0 }, YoungModulus = l.YoungModulus * (i == m.Layers.Length - 1 ? ground : 1) }).ToArray();
            m.HasFewSteps = true;
            m.Cancel = cancel;
            m.GivenTemperatures = m.Nodes.Select(p => At(depths, profile, -p.Y)).ToArray();
            m.Conditions = m.Conditions.Where(c => !c.IsHeat).Select(c => c.Kind == ConditionKind.Pressure ? c with { Curve = 1 } : c).ToArray();
            bool yields = m.Materials.Any(l => l.Plasticity.IsSet);
            var pulses = TimeCurve.Pulses("", PulseShape.Haversine, duration, new[] { 0.0 }, new[] { 1.0 }, 0);
            m.Curves = new[] { pulses };
            string name = month < 0 ? "At the mean temperature" : $"In month {month + 1}, from {part * Day / Traffic.Length} to {(part + 1) * Day / Traffic.Length} h";
            double settlement = double.NaN;
            if (yields)
            {
                Follow(Rest);
                settlement = -m.TimeSteps[^1].Deformations[2 * Enumerable.Range(0, m.NodesNo).MinBy(i => Math.Abs(m.Nodes[i].X) + Math.Abs(m.Nodes[i].Y)) + 1];
                // fatigue laws are meant for the strain that comes back, so it is found without the yielding
                m.ProjectMaterial = m.ProjectMaterial with { Plasticity = default };
                m.Layers = m.Layers.Select(l => l with { Plasticity = default }).ToArray();
            }
            Follow(0);

            double tension = 0, compression = 0;
            for (int s = 0; s < m.TimeSteps.Length; s++)
            {
                m.ShowTimeStep(s);
                tension = Math.Max(tension, m.AsphaltStrain?.Strain ?? 0);
                compression = Math.Max(compression, m.SubgradeStrain?.Strain ?? 0);
            }

            // the asphalt that cracks first is at the bottom
            var lowest = m.Materials[LowestAsphalt(m)];
            double softer = Softening(lowest, At(depths, profile, asphalt), FatigueTemperature, FatigueStiffness, 1 / duration);
            return new PavementState(month, part, profile[0], At(depths, profile, asphalt / 2), wheels, tension, compression,
                m.AsphaltFatigue.IsSet ? wheels / (m.AsphaltFatigue.Repetitions(tension) * softer) : double.NaN,
                m.SubgradeFatigue.IsSet ? wheels / m.SubgradeFatigue.Repetitions(compression) : double.NaN, settlement);

            void Follow(double rest)
            {
                m.AnalysisTime = pulses.Points[^1].Time + rest;
                try
                {
                    m.Analyse();
                }
                catch (InvalidOperationException e)
                {
                    throw new InvalidOperationException($"{name}: {e.Message}", e);
                }
                if (m.Failure != null) throw new InvalidOperationException($"{name}: {m.Failure}");
            }
        }
    }
}
