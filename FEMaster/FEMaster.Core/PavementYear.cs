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
    public sealed record PavementYearResult(PavementState[] States, PavementState Constant, double[] SurfaceTemperatures, double[] AsphaltTemperatures);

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

        private const double Rest = 1e6; // seconds after the wheel, until what comes back by itself has done so

        public void Validate()
        {
            if (Months.Length != 12) throw new InvalidOperationException("A year needs 12 months.");
            if (!Months.All(m => double.IsFinite(m.Temperature) && m.Swing >= 0 && double.IsFinite(m.Swing) && m.Wheels >= 0 && double.IsFinite(m.Wheels) && m.Ground > 0 && double.IsFinite(m.Ground)))
                throw new InvalidOperationException("Daily swing and wheels cannot be negative, and the stiffness of the ground must be above 0.");
            if (Traffic.Length == 0 || Day % Traffic.Length != 0 || !Traffic.All(t => t >= 0 && double.IsFinite(t)) || !(Traffic.Sum() > 0))
                throw new InvalidOperationException("The traffic needs 1, 2, 3, 4, 6, 8, 12 or 24 parts of the day, with shares from 0 on and not all 0.");
            if (!(HottestHour >= 0 && HottestHour <= Day)) throw new InvalidOperationException("The hottest hour must be from 0 to 24.");
            if (!(Speed > 0) || double.IsInfinity(Speed)) throw new InvalidOperationException("The speed must be above 0.");
            if (!(RutExponent > 0 && RutExponent <= 1)) throw new InvalidOperationException("The exponent of the rut must be above 0 and at most 1.");
            if (!(RutLimit > 0) || double.IsInfinity(RutLimit)) throw new InvalidOperationException("The depth of the rut must be above 0.");
            if (!(Growth > -1) || !double.IsFinite(Growth + FatigueTemperature + FatigueStiffness)) throw new InvalidOperationException("The growth of the traffic must be above -100 %.");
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
        public PavementYearResult Run(Model model, Action<int, int> done = null, CancellationToken cancel = default)
        {
            Validate();
            var pavement = Pavement.Of(model) ?? throw new InvalidOperationException("The year needs a pavement: level layers under one load, as made by File, Pavement.");
            if (model.Layers.Length == 0) throw new InvalidOperationException("The year needs at least one layer on the ground.");
            if (!model.Materials.All(m => m.Thermal.Conductivity > 0 && m.Thermal.Capacity > 0))
                throw new InvalidOperationException("The year needs the heat conductivity and the heat capacity of every layer.");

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
            int ready = 0;
            var states = Model.InParallel(cases, c =>
            {
                var state = Pass(model, duration, asphalt, depths, c.Profile, c.Month, c.Part, c.Wheels, c.Ground);
                done?.Invoke(Interlocked.Increment(ref ready), cases.Count);
                return state;
            }, cancel);
            return new PavementYearResult(states.SkipLast(1).ToArray(), states[^1], profiles.Select(p => p[0]).ToArray(), profiles.Select(p => At(depths, p, asphalt / 2)).ToArray());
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
            var materials = model.Materials;
            var tops = model.Layers.Select(l => -l.Top).Prepend(0).ToArray();
            double Reach(Thermal t, double hours) => Math.Sqrt(2 * t.Conductivity / t.Capacity * hours * 3600 / (2 * Math.PI)); // a wave falls to 37 % over this depth
            double finest = materials.Min(m => Reach(m.Thermal, Day)) / 20;
            var depths = new List<double> { 0 };
            var of = new List<Thermal>(); // of the piece below each depth
            for (int l = 0; l < tops.Length; l++)
            {
                double end = l + 1 < tops.Length ? tops[l + 1] : tops[l] + 5 * Reach(materials[l].Thermal, Hours), length = end - tops[l], size = finest + 0.1 * tops[l];
                var pieces = new List<double>();
                for (double z = 0; z < length; z += size + 0.1 * z) pieces.Add(size + 0.1 * z);
                double scale = length / pieces.Sum();
                foreach (double piece in pieces)
                {
                    depths.Add(depths[^1] + piece * scale);
                    of.Add(materials[l].Thermal);
                }
            }

            // Second order steps of an hour (Crank-Nicolson); no heat passes through the lowest point.
            int n = depths.Count;
            var flow = of.Select((t, i) => t.Conductivity / (depths[i + 1] - depths[i])).ToArray();
            var capacity = new double[n];
            for (int i = 0; i < n - 1; i++)
            {
                double half = of[i].Capacity * (depths[i + 1] - depths[i]) / 2;
                capacity[i] += half;
                capacity[i + 1] += half;
            }
            const double halfStep = 1800;
            var upper = new double[n];
            var now = new double[n];
            Array.Fill(now, Months.Average(m => m.Temperature));
            var result = new double[Hours][];
            const int years = 3; // the first two take away what the start left
            for (int s = 1; s <= years * Hours; s++)
            {
                var next = new double[n];
                next[0] = Surface(s % Hours);
                upper[0] = 0;
                for (int i = 1; i < n; i++)
                {
                    double above = halfStep * flow[i - 1], below = i < n - 1 ? halfStep * flow[i] : 0;
                    double right = capacity[i] * now[i] + above * (now[i - 1] - now[i]) + (i < n - 1 ? below * (now[i + 1] - now[i]) : 0);
                    double pivot = capacity[i] + above + below - above * upper[i - 1];
                    upper[i] = below / pivot;
                    next[i] = (right + above * next[i - 1]) / pivot;
                }
                for (int i = n - 2; i >= 1; i--) next[i] += upper[i] * next[i + 1];
                now = next;
                if (s >= (years - 1) * Hours) result[s % Hours] = now;
            }
            return (depths.ToArray(), result);
        }

        // How many times more repetitions asphalt can take at a temperature than at the one of its fatigue law, for the same strain.
        internal static double Softening(Material asphalt, double temperature, double lawTemperature, double exponent, double frequency)
        {
            double Stiffness(double at) => MaterialFit.Modulus(asphalt, at, frequency).Size;
            return exponent == 0 ? 1 : Math.Pow(Stiffness(temperature) / Stiffness(lawTemperature), -exponent);
        }

        private PavementState Pass(Model model, double duration, double asphalt, double[] depths, double[] profile, int month, int part, double wheels, double ground)
        {
            var m = model.Snapshot();
            m.ClearResults();
            // the slow change of the temperature gives no stress here; it only makes the layers softer or stiffer
            m.ProjectMaterial = m.ProjectMaterial with { Thermal = m.Thermal with { Expansion = 0 } };
            m.Layers = m.Layers.Select((l, i) => l with { Thermal = l.Thermal with { Expansion = 0 }, YoungModulus = l.YoungModulus * (i == m.Layers.Length - 1 ? ground : 1) }).ToArray();
            m.HasFewSteps = true;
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
