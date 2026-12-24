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

        /// <summary>Temperature per node.</summary>
        public double[] Temperatures { get; private set; }

        private bool HasTemperatureEdges => Conditions.Any(c => c.Kind == ConditionKind.Temperature);

        private bool IsHeatingUp => HasTemperatureEdges && (Thermal.Capacity > 0 || Layers.Any(l => l.Thermal.Capacity > 0));

        /// <summary>Temperatures at the end of each step; the same array for all of them if they are steady.</summary>
        private double[][] FollowHeat(List<Moment> steps)
        {
            var temperature = new double[NodesNo];
            Array.Fill(temperature, InitialTemperature);
            var results = new double[steps.Count][];
            Array.Fill(results, temperature);
            if (!HasTemperatureEdges) return results;

            var thermal = Layers.Select(l => l.Thermal).Prepend(Thermal).ToArray();
            if (Elements.Any(e => !(thermal[LayerOf(e)].Conductivity > 0)))
                throw new InvalidOperationException("Temperatures on edges need the heat conductivity of every material.");

            bool axisymmetric = ProblemType == ProblemTypes.Axisymmetric;
            var connectivity = new int[ElementsNo * 3];
            var conductivity = new double[ElementsNo * 9];
            var capacity = new double[NodesNo]; // lumped, so a sudden change makes no waves
            for (int i = 0; i < ElementsNo; i++)
            {
                var data = thermal[LayerOf(Elements[i])];
                var nodes = connectivity.AsSpan(i * 3, 3);
                for (int k = 0; k < 3; k++) nodes[k] = CornerNode(i * 3 + k);
                Node a = Nodes[nodes[0]], b = Nodes[nodes[1]], c = Nodes[nodes[2]];
                var triangle = new CsTriangle(a, b, c, Thickness, axisymmetric);
                triangle.Conductivity(data.Conductivity, conductivity.AsSpan(i * 9, 9));
                foreach (int n in nodes)
                    capacity[n] += data.Capacity * triangle.Volume * (axisymmetric ? (1 + Nodes[n].X / (a.X + b.X + c.X)) / 4 : 1 / 3.0);
            }

            var map = new int[NodesNo];
            Array.Fill(map, -1);
            int free = 0;
            var order = NestedDissection.Order(Nodes, connectivity, 3);
            foreach (int n in connectivity) map[n] = 0;
            var boundary = BoundaryEdges();
            var given = new Dictionary<int, Condition>();
            foreach (var c in Conditions.Where(c => c.Kind == ConditionKind.Temperature))
            {
                foreach (int n in NodesOn(Contours[c.Contour], c.First, c.Count, boundary))
                {
                    map[n] = -1;
                    given[n] = c;
                }
            }
            foreach (int n in order)
                if (map[n] == 0) map[n] = free++;

            if (!(IsHeatingUp && AnalysisTime > 0))
            {
                // steady: a single step from anywhere leads to the end
                var steady = Factor(0, 1);
                for (int s = 0; s < steps.Count; s++)
                {
                    if (s > 0 && !HasMovingTemperature) { results[s] = results[0]; continue; }
                    var start = WithEdges(temperature, steps[s].Time, steps[s].Step == 0);
                    var change = Rate(start, steady);
                    results[s] = start.Select((t, n) => t + change[n]).ToArray();
                }
                return results;
            }

            // Two stages with one matrix (SDIRK2): second order, and stable for steps of any length.
            double gamma = 1 - Math.Sqrt(0.5);
            var solvers = new Dictionary<float, SparseCholesky>(); // equal steps differ by rounding
            var cold = new double[NodesNo];
            Array.Fill(cold, InitialTemperature);
            for (int s = 0; s < steps.Count; s++)
            {
                double step = steps[s].Step, end = steps[s].Time;
                if (step == 0)
                {
                    results[s] = s == 0 ? cold : results[s - 1]; // the edges change right after this moment
                    continue;
                }
                if (!solvers.TryGetValue((float)step, out var solver))
                {
                    if (solvers.Count >= 64) solvers.Clear();
                    solvers[(float)step] = solver = Factor(1, gamma * step);
                }
                var first = Rate(WithEdges(temperature, end - (1 - gamma) * step, false), solver);
                var second = Rate(WithEdges(temperature.Select((t, n) => t + (1 - gamma) * step * first[n]), end, false), solver);
                temperature = WithEdges(temperature.Select((t, n) => t + step * ((1 - gamma) * first[n] + gamma * second[n])), end, false);
                results[s] = temperature;
            }
            return results;

            double[] WithEdges(IEnumerable<double> at, double time, bool after)
            {
                var all = at.ToArray();
                foreach (var (n, c) in given) all[n] = TemperatureAt(c, time, after);
                return all;
            }

            SparseCholesky Factor(double ofCapacity, double ofConductivity)
            {
                int[] rows = new int[ElementsNo * 6 + free], cols = new int[rows.Length];
                var values = new double[rows.Length];
                int count = 0;
                for (int i = 0; i < conductivity.Length; i++)
                {
                    int at = i / 9 * 3, row = map[connectivity[at + i % 9 / 3]], col = map[connectivity[at + i % 3]];
                    if (row >= 0 && col >= row) (rows[count], cols[count], values[count++]) = (row, col, ofConductivity * conductivity[i]);
                }
                for (int n = 0; n < map.Length; n++)
                    if (map[n] >= 0) (rows[count], cols[count], values[count++]) = (map[n], map[n], ofCapacity * capacity[n]);
                return SparseCholesky.Factor(free, rows, cols, values, count)
                    ?? throw new InvalidOperationException("Every separate part of the mesh needs an edge with a given temperature.");
            }

            // Solves for the change of the free nodes under the heat that flows in at this temperature.
            double[] Rate(double[] at, SparseCholesky solver)
            {
                var heat = new double[free];
                for (int i = 0; i < conductivity.Length; i++)
                {
                    int element = i / 9 * 3, row = map[connectivity[element + i % 9 / 3]];
                    if (row >= 0) heat[row] -= conductivity[i] * at[connectivity[element + i % 3]];
                }
                double[] solution = solver.Solve(heat);
                return map.Select(m => m >= 0 ? solution[m] : 0).ToArray();
            }
        }
    }
}
