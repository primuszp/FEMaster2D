using System;
using System.Collections.Generic;
using System.Linq;

namespace FEMaster.Core
{
    /// <summary>Heat that goes straight down through level layers, over long times. Times are in seconds.</summary>
    internal sealed class HeatDown
    {
        private const int Hour = 3600, Day = 24;

        private readonly double[] flow, capacity;

        /// <summary>From the surface down, through as much ground as the longest wave reaches; no heat passes through the last one.</summary>
        public readonly double[] Depths;

        /// <param name="hours">Of the longest wave.</param>
        public HeatDown(Model model, double hours)
        {
            var materials = model.Materials;
            if (!materials.All(m => m.Thermal.Conductivity > 0 && m.Thermal.Capacity > 0))
                throw new InvalidOperationException("This needs the heat conductivity and the heat capacity of every layer.");
            var tops = model.Layers.Select(l => -l.Top).Prepend(0).ToArray();
            double Reach(Thermal t, double hours) => Math.Sqrt(2 * t.Conductivity / t.Capacity * hours * Hour / (2 * Math.PI)); // a wave falls to 37 % over this depth
            double finest = materials.Min(m => Reach(m.Thermal, Day)) / 20;
            var depths = new List<double> { 0 };
            var of = new List<Thermal>(); // of the piece below each depth
            for (int l = 0; l < tops.Length; l++)
            {
                double end = l + 1 < tops.Length ? tops[l + 1] : tops[l] + 5 * Reach(materials[l].Thermal, hours), length = end - tops[l], size = finest + 0.1 * tops[l];
                var pieces = new List<double>();
                for (double z = 0; z < length; z += size + 0.1 * z) pieces.Add(size + 0.1 * z);
                double scale = length / pieces.Sum();
                foreach (double piece in pieces)
                {
                    depths.Add(depths[^1] + piece * scale);
                    of.Add(materials[l].Thermal);
                }
            }
            Depths = depths.ToArray();
            flow = of.Select((t, i) => t.Conductivity / (depths[i + 1] - depths[i])).ToArray();
            capacity = new double[depths.Count];
            for (int i = 0; i < of.Count; i++)
            {
                double half = of[i].Capacity * (depths[i + 1] - depths[i]) / 2;
                capacity[i] += half;
                capacity[i + 1] += half;
            }
        }

        /// <summary>The temperatures some seconds later; of second order (Crank-Nicolson).</summary>
        /// <param name="outside">Temperature of the surface, or of the air beside it.</param>
        /// <param name="exchange">With the air; infinite = the surface has that temperature.</param>
        public double[] Step(double[] now, double seconds, double before, double outside, double exchange)
        {
            int n = now.Length;
            double halfStep = seconds / 2;
            var upper = new double[n];
            var next = new double[n];
            if (double.IsInfinity(exchange)) next[0] = outside;
            else
            {
                double air = halfStep * exchange, below = halfStep * flow[0], pivot = capacity[0] + air + below;
                upper[0] = below / pivot;
                next[0] = (capacity[0] * now[0] + air * (before - now[0] + outside) + below * (now[1] - now[0])) / pivot;
            }
            for (int i = 1; i < n; i++)
            {
                double above = halfStep * flow[i - 1], below = i < n - 1 ? halfStep * flow[i] : 0;
                double right = capacity[i] * now[i] + above * (now[i - 1] - now[i]) + (i < n - 1 ? below * (now[i + 1] - now[i]) : 0);
                double pivot = capacity[i] + above + below - above * upper[i - 1];
                upper[i] = below / pivot;
                next[i] = (right + above * next[i - 1]) / pivot;
            }
            for (int i = n - 2; i >= (double.IsInfinity(exchange) ? 1 : 0); i--) next[i] += upper[i] * next[i + 1];
            return next;
        }

        /// <summary>The mean of each hour of a day that is like the day before.</summary>
        /// <param name="outside">Repeats after a day.</param>
        public double[][] OneDay(TimeCurve outside, double exchange)
        {
            const int steps = 12, days = 30; // steps in an hour
            const double seconds = (double)Hour / steps;
            double At(int step) => outside.At(step % (Day * steps) * seconds, true);
            // without a flow at the bottom, every depth has the mean of the air in the end
            var now = new double[Depths.Length];
            Array.Fill(now, Enumerable.Range(0, Day * steps).Average(At));
            var result = Enumerable.Range(0, Day).Select(_ => new double[now.Length]).ToArray();
            for (int s = 0; s < days * Day * steps; s++)
            {
                var next = Step(now, seconds, At(s), At(s + 1), exchange);
                if (s >= (days - 1) * Day * steps)
                    for (int i = 0; i < now.Length; i++) result[s / steps % Day][i] += (now[i] + next[i]) / (2 * steps);
                now = next;
            }
            return result;
        }
    }
}
