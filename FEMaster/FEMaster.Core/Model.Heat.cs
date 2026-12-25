using System;
using System.Collections.Generic;
using System.Linq;

namespace FEMaster.Core
{
    // Heat conduction. The temperature acts on the stresses, but not the other way round, so it is solved first.
    public partial class Model
    {
        /// <summary>Thermal data of the project material.</summary>
        public Thermal Thermal { get; set; }

        /// <summary>Temperature of the whole body at the start, when it has no thermal stress.</summary>
        public double InitialTemperature { get; set; }

        /// <summary>The curves of the temperatures have repeated for a long time before the start, until every round is like the last.</summary>
        public bool IsWarmedUp { get; set; }

        /// <summary>Temperature per node.</summary>
        public double[] Temperatures { get; private set; }

        // Temperature per node that stays as it is during the analysis, instead of the one from the edges.
        internal double[] GivenTemperatures { get; set; }

        private bool HasHeatEdges => Conditions.Any(c => c.IsHeat);

        private bool IsHeatingUp => HasHeatEdges && Materials.Any(m => m.Thermal.Capacity > 0);

        /// <summary>Temperatures at the end of each step; the same array for all of them if they are steady.</summary>
        private double[][] FollowHeat(List<Moment> steps)
        {
            var temperature = new double[NodesNo];
            Array.Fill(temperature, InitialTemperature);
            var results = new double[steps.Count][];
            Array.Fill(results, temperature);
            if (GivenTemperatures != null) Array.Fill(results, GivenTemperatures);
            if (GivenTemperatures != null || !HasHeatEdges) return results;

            var thermal = Materials.Select(m => m.Thermal).ToArray();
            if (Enumerable.Range(0, ElementsNo).Any(i => !(thermal[MaterialOf(i)].Conductivity > 0)))
                throw new InvalidOperationException("Temperatures on edges and heat exchange need the heat conductivity of every material.");

            bool axisymmetric = ProblemType == ProblemTypes.Axisymmetric;
            var connectivity = new int[ElementsNo * 3];
            var conductivity = new double[ElementsNo * 9];
            var capacity = new double[NodesNo]; // lumped, so a sudden change makes no waves
            for (int i = 0; i < ElementsNo; i++)
            {
                var data = thermal[MaterialOf(i)];
                var nodes = connectivity.AsSpan(i * 3, 3);
                for (int k = 0; k < 3; k++) nodes[k] = CornerNode(i * 3 + k);
                Node a = Nodes[nodes[0]], b = Nodes[nodes[1]], c = Nodes[nodes[2]];
                var triangle = new CsTriangle(a, b, c, Thickness, axisymmetric);
                triangle.Conductivity(data.Conductivity, conductivity.AsSpan(i * 9, 9));
                foreach (int n in nodes)
                    capacity[n] += data.Capacity * triangle.Volume * (axisymmetric ? (1 + Nodes[n].X / (a.X + b.X + c.X)) / 4 : 1 / 3.0);
            }

            var boundary = BoundaryEdges();
            var given = new Dictionary<int, Condition>();
            foreach (var c in Conditions.Where(c => c.Kind == ConditionKind.Temperature))
            {
                foreach (int n in NodesOn(Contours[c.Contour], c.First, c.Count, boundary)) given[n] = c;
            }
            // what the air gives to each node per degree, lumped like the capacity
            var exchange = new double[NodesNo];
            var sides = new List<(Condition Air, int Node, double Rate)>();
            foreach (var c in Conditions.Where(c => c.Kind == ConditionKind.HeatExchange))
            {
                if (!(c.Y > 0)) throw new InvalidOperationException("Heat exchange needs a coefficient above 0.");
                foreach (var (a, b, _) in EdgesOn(Contours[c.Contour], c.First, c.Count, boundary))
                {
                    var (shareA, shareB) = EdgeShares(a, b);
                    sides.Add((c, a, c.Y * shareA));
                    sides.Add((c, b, c.Y * shareB));
                }
            }
            foreach (var (_, n, rate) in sides) exchange[n] += rate;
            var free = connectivity.Distinct().Where(n => !given.ContainsKey(n)).ToHashSet();
            var single = Enumerable.Range(0, NodesNo).Select(n => new[] { n }).ToArray();
            var parts = connectivity.Chunk(3).Concat(single).Concat(single).ToList();
            var matrices = conductivity.Chunk(9).Concat(exchange.Concat(capacity).Select(c => new[] { c })).ToList();
            var system = new SparseSolver(NestedDissection.Order(Nodes, connectivity, 3).Where(free.Contains).ToArray(), parts);

            if (!(IsHeatingUp && AnalysisTime > 0))
            {
                // steady: a single step from anywhere leads to the end
                var steady = Factor(0, 1);
                for (int s = 0; s < steps.Count; s++)
                {
                    if (s > 0 && !HasMovingTemperature) { results[s] = results[0]; continue; }
                    var start = WithEdges(temperature, steps[s].Time, steps[s].Step == 0);
                    var change = Rate(start, steady, c => TemperatureAt(c, steps[s].Time, steps[s].Step == 0));
                    results[s] = start.Select((t, n) => t + change[n]).ToArray();
                }
                return results;
            }

            // Two stages with one matrix (SDIRK2): second order, and stable for steps of any length.
            double gamma = 1 - Math.Sqrt(0.5);
            var solvers = new Dictionary<float, Func<double[], double[]>>(); // equal steps differ by rounding
            if (IsWarmedUp) temperature = WarmUp();
            for (int s = 0; s < steps.Count; s++)
            {
                double step = steps[s].Step, end = steps[s].Time;
                if (step == 0)
                {
                    results[s] = temperature; // the edges change right after this moment
                    continue;
                }
                if (!solvers.TryGetValue((float)step, out var solver))
                {
                    if (solvers.Count >= 64) solvers.Clear();
                    solvers[(float)step] = solver = Factor(1, gamma * step);
                }
                results[s] = temperature = Follow(temperature, end, step, solver);
            }
            return results;

            double[] Follow(double[] from, double end, double step, Func<double[], double[]> solver)
            {
                double middle = end - (1 - gamma) * step;
                var first = Rate(WithEdges(from, middle, false), solver, c => TemperatureAt(c, middle, false));
                var second = Rate(WithEdges(from.Select((t, n) => t + (1 - gamma) * step * first[n]), end, false), solver, c => TemperatureAt(c, end, false));
                return WithEdges(from.Select((t, n) => t + step * ((1 - gamma) * first[n] + gamma * second[n])), end, false);
            }

            // Deep ground would take years to follow, but its mean temperature is that of steady heat. The rest settles in days.
            double[] WarmUp()
            {
                var heated = Conditions.Where(c => c.IsHeat).ToList();
                double round = heated.Max(c => HeatCurve(c).Period);
                if (heated.Any(c => c.Curve > 0 && HeatCurve(c).Period is var p && (p == 0 || Math.Abs(round / p - Math.Round(round / p)) > 1e-9)))
                    throw new InvalidOperationException("To start warmed up, every curve of a temperature must repeat, and the longest one must hold the others a whole number of times.");
                const int parts = 48;
                double step = round > 0 ? round / parts : 0;
                var mean = heated.Distinct().ToDictionary(c => c, c => Enumerable.Range(0, parts).Average(i => (TemperatureAt(c, i * step, true) + TemperatureAt(c, (i + 1) * step, false)) / 2));
                var now = temperature.ToArray();
                foreach (var (n, c) in given) now[n] = mean[c];
                var toMean = Rate(now, Factor(0, 1), c => mean[c]);
                for (int n = 0; n < NodesNo; n++) now[n] += toMean[n];
                if (round == 0) return now;

                var solver = Factor(1, gamma * step);
                double range = heated.Max(c => HeatCurve(c).Points.Max(p => TemperatureFor(c, p.Factor))) - heated.Min(c => HeatCurve(c).Points.Min(p => TemperatureFor(c, p.Factor)));
                for (int day = 0; day < 200; day++)
                {
                    var before = now;
                    for (int i = 1; i <= parts; i++) now = Follow(now, i * step, step, solver);
                    if (now.Zip(before).Max(t => Math.Abs(t.First - t.Second)) <= 1e-4 * range) break;
                }
                return now;
            }

            double[] WithEdges(IEnumerable<double> at, double time, bool after)
            {
                var all = at.ToArray();
                foreach (var (n, c) in given) all[n] = TemperatureAt(c, time, after);
                return all;
            }

            Func<double[], double[]> Factor(double ofCapacity, double ofConductivity)
            {
                var scale = parts.Select((_, i) => i < ElementsNo + NodesNo ? ofConductivity : ofCapacity).ToArray();
                return system.Factor(matrices, scale, true)
                    ?? throw new InvalidOperationException("Every separate part of the mesh needs an edge with a given temperature or heat exchange.");
            }

            // Solves for the change of the free nodes under the heat that flows in at this temperature.
            double[] Rate(double[] at, Func<double[], double[]> solve, Func<Condition, double> outside)
            {
                var heat = new double[NodesNo];
                for (int i = 0; i < conductivity.Length; i++)
                {
                    int element = i / 9 * 3;
                    heat[connectivity[element + i % 9 / 3]] -= conductivity[i] * at[connectivity[element + i % 3]];
                }
                foreach (var (air, n, rate) in sides) heat[n] += rate * (outside(air) - at[n]);
                return solve(heat);
            }
        }
    }
}
