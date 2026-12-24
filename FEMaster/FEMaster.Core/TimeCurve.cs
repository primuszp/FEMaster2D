using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace FEMaster.Core
{
    public enum PulseShape
    {
        /// <summary>sin², smooth at both ends.</summary>
        Haversine,
        HalfSine,
        Triangle,
        /// <summary>A quarter of the time up, half of it at the top, a quarter down.</summary>
        Trapezoid,
        Block
    }

    /// <summary>
    /// How a load or temperature changes with time: straight lines between points, the first and last values held outside.
    /// Two points with the same time are a jump. A period above 0 repeats the curve.
    /// </summary>
    public sealed record TimeCurve(string Name, double Period, (double Time, double Factor)[] Points)
    {
        /// <summary>A sine wave between -1 and 1, drawn with 24 straight lines.</summary>
        public static TimeCurve Sine(string name, double period)
            => new TimeCurve(name, period, Enumerable.Range(0, 25).Select(i => (i / 24.0 * period, Math.Round(Math.Sin(Math.PI * i / 12), 9))).ToArray());

        /// <summary>Pulses of one shape that start at the given times, each with its own size. Where they overlap they add up.</summary>
        public static TimeCurve Pulses(string name, PulseShape shape, double duration, double[] starts, double[] sizes, double period)
        {
            if (!(duration > 0) || double.IsInfinity(duration)) throw new InvalidOperationException("A pulse must last longer than 0.");
            if (starts.Length == 0 || !starts.All(t => t >= 0 && double.IsFinite(t))) throw new InvalidOperationException("Pulses start at 0 or later.");
            if (sizes.Length != starts.Length) throw new InvalidOperationException($"{starts.Length} pulses need {starts.Length} sizes.");

            // shortcut: 12 straight lines, at most 2 % of the peak beside the round shapes; every corner is a step of the analysis
            (double, double)[] one = shape switch
            {
                PulseShape.Triangle => new[] { (0.0, 0.0), (0.5, 1), (1, 0) },
                PulseShape.Trapezoid => new[] { (0.0, 0.0), (0.25, 1), (0.75, 1), (1, 0) },
                PulseShape.Block => new[] { (0.0, 0.0), (0, 1), (1, 1), (1, 0) },
                _ => Enumerable.Range(0, 13).Select(i => (i / 12.0, Math.Pow(Math.Sin(Math.PI * i / 12), shape == PulseShape.Haversine ? 2 : 1))).ToArray()
            };
            var pulses = starts.Select((start, i) => new TimeCurve("", 0, one.Select(p => (Short(start + p.Item1 * duration), p.Item2 * sizes[i])).ToArray())).ToArray();
            var points = new List<(double Time, double Factor)>();
            foreach (double t in pulses.SelectMany(p => p.Points).Select(p => p.Time).Append(0).Distinct().OrderBy(t => t))
            {
                double before = Math.Round(pulses.Sum(p => p.At(t, false)), 9), after = Math.Round(pulses.Sum(p => p.At(t, true)), 9);
                points.Add((t, before));
                if (after != before) points.Add((t, after));
            }
            var curve = new TimeCurve(name, Short(period), points.ToArray());
            curve.Validate();
            return curve;

            // short enough to read in a table
            static double Short(double t) => double.Parse(t.ToString("G9", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
        }

        /// <summary>The factor at a time; where the curve jumps, just before or just after it.</summary>
        public double At(double time, bool after)
        {
            double rounding = 1e-12 * time;
            if (Period > 0)
            {
                double cycles = Math.Floor((time + rounding) / Period);
                time = Math.Max(time - cycles * Period, 0);
                if (cycles > 0 && !after && time <= rounding) time = Period;
            }

            int next = Array.FindIndex(Points, p => p.Time >= time - rounding);
            if (next < 0) return Points[^1].Factor;
            if (Points[next].Time <= time + rounding)
                return after ? Points.Last(p => p.Time <= time + rounding).Factor : Points[next].Factor;
            if (next == 0) return Points[0].Factor;
            var (a, b) = (Points[next - 1], Points[next]);
            return a.Factor + (b.Factor - a.Factor) * (time - a.Time) / (b.Time - a.Time);
        }

        /// <summary>Times after 0 and before the end where the curve bends or jumps.</summary>
        internal IEnumerable<double> Corners(double end)
        {
            if (Period > 0 && end / Period * Points.Length > 1e5)
                throw new InvalidOperationException($"The time curve \"{Name}\" repeats too often during the analysis time.");
            for (int cycle = 0; cycle == 0 || (Period > 0 && cycle * Period < end); cycle++)
                foreach (double t in Points.Select(p => p.Time).Prepend(0))
                    if (cycle * Period + t > 0 && cycle * Period + t < end) yield return cycle * Period + t;
        }

        public void Validate()
        {
            if (Points.Length == 0 || !Points.All(p => p.Time >= 0 && double.IsFinite(p.Time) && double.IsFinite(p.Factor)))
                throw new InvalidOperationException($"The time curve \"{Name}\" needs at least one point, with times from 0 on.");
            if (Points.Zip(Points.Skip(1)).Any(p => p.Second.Time < p.First.Time))
                throw new InvalidOperationException($"The times of the curve \"{Name}\" must not go backwards.");
            if (!(Period >= 0) || double.IsInfinity(Period) || (Period > 0 && Points[^1].Time > Period))
                throw new InvalidOperationException($"The curve \"{Name}\" is longer than the time after which it repeats.");
        }
    }
}
