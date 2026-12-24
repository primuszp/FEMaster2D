using System;
using System.Collections.Generic;
using System.Linq;

namespace FEMaster.Core
{
    /// <summary>
    /// How a load or temperature changes with time: straight lines between points, the first and last values held outside.
    /// Two points with the same time are a jump. A period above 0 repeats the curve.
    /// </summary>
    public sealed record TimeCurve(string Name, double Period, (double Time, double Factor)[] Points)
    {
        /// <summary>A sine wave between -1 and 1, drawn with 24 straight lines.</summary>
        public static TimeCurve Sine(string name, double period)
            => new TimeCurve(name, period, Enumerable.Range(0, 25).Select(i => (period * i / 24, Math.Round(Math.Sin(Math.PI * i / 12), 9))).ToArray());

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
