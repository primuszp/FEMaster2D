using System;
using System.Collections.Generic;
using System.Linq;

namespace FEMaster.Core
{
    // Loads and temperatures that change with time, and the steps in which the solver follows them.
    // The changes are slow enough to leave out the inertia of the body.
    public partial class Model
    {
        /// <summary>Curves that conditions can follow; see <see cref="Condition.Curve"/>.</summary>
        public TimeCurve[] Curves { get; set; } = Array.Empty<TimeCurve>();

        /// <summary>Replaces the curves; each new one tells the index of the old one it comes from, or -1.</summary>
        public void SetCurves(IReadOnlyList<(int From, TimeCurve Curve)> curves)
        {
            Conditions = Conditions.Select(c => c.Curve == 0 ? c
                : c with { Curve = Enumerable.Range(0, curves.Count).FirstOrDefault(i => curves[i].From == c.Curve - 1, -1) + 1 }).ToArray();
            Curves = curves.Select(c => c.Curve).ToArray();
        }

        private bool HasMovingTemperature => Conditions.Any(c => c.IsHeat && c.Curve > 0);

        private static readonly TimeCurve Always = new TimeCurve("", 0, new[] { (0.0, 1.0) });

        // Weight, rotation and moved supports without a curve are not taken off with the loads.
        private const int Lasting = -1;

        // A load without a curve of its own is there from the start until it is taken off.
        private TimeCurve LoadCurve(int curve) => curve > 0 ? Curves[curve - 1] : curve == 0 && LoadDuration > 0
            ? new TimeCurve("", 0, new[] { (0.0, 1.0), (LoadDuration, 1.0), (LoadDuration, 0.0) }) : Always;

        // Factor 0 is the temperature at the start and 1 the given one, so the zero of the scale does not matter.
        internal double TemperatureFor(Condition c, double factor)
            => c.Kind == ConditionKind.HeatExchange ? c.X + (c.Curve > 0 ? factor : 0) : InitialTemperature + (c.X - InitialTemperature) * factor;

        private double TemperatureAt(Condition c, double time, bool after) => TemperatureFor(c, HeatCurve(c).At(time, after));

        private TimeCurve HeatCurve(Condition c) => c.Curve > 0 ? Curves[c.Curve - 1] : Always;

        // The end of a step. A step of length 0 is a sudden change.
        private readonly record struct Moment(double Time, double Step, bool IsCorner)
        {
            public double Factor(TimeCurve curve) => curve.At(Time, Step == 0);
        }

        // A quarter of the usual steps, for many short runs of which only the largest strains and the end count (within about 2 %).
        internal bool HasFewSteps { get; set; }

        /// <summary>Ends an analysis before its next time step.</summary>
        internal System.Threading.CancellationToken Cancel { get; set; }

        // Steps end at every corner of the curves. They are short after a sudden change, and then longer and longer.
        private List<Moment> Moments(PronyTerm[][] relaxation, Thermal[] thermal, IEnumerable<int> loadCurves)
        {
            var moments = new List<Moment> { new Moment(0, 0, true) };
            if (!IsTimeDependent) return moments;

            var heated = Conditions.Where(c => c.IsHeat).ToList();
            var curves = loadCurves.Select(LoadCurve).Concat(heated.Where(c => c.Curve > 0).Select(c => Curves[c.Curve - 1])).Distinct().ToList();
            var corners = new List<double> { 0 };
            foreach (double t in curves.SelectMany(c => c.Corners(AnalysisTime)).Append(AnalysisTime).OrderBy(t => t))
                if (t - corners[^1] > 1e-11 * t) corners.Add(t);

            // nothing gets warmer than the start and the edges
            double warmest = heated.SelectMany(c => HeatCurve(c).Points.Select(p => TemperatureFor(c, p.Factor))).Append(InitialTemperature).Concat(GivenTemperatures ?? Array.Empty<double>()).Max();
            double fastest = relaxation.SelectMany((terms, m) => terms.Select(t => t.Time * thermal[m].Shift(warmest)))
                .Concat(Materials.Where(m => m.Plasticity.Viscosity > 0).Select(m => m.Plasticity.Viscosity / m.YoungModulus * m.Thermal.Shift(warmest)))
                .DefaultIfEmpty(IsHeatingUp ? 0 : double.PositiveInfinity).Min();

            int equal = HasFewSteps ? 1 : 5; // steps before the length doubles
            double divisions = HasFewSteps ? 1 : Math.Clamp(100.0 / corners.Count, 5, 20), before = double.PositiveInfinity;
            for (int i = 1; i < corners.Count; i++)
            {
                double start = corners[i - 1], length = corners[i] - start, longest = length / divisions;
                bool jumps = i == 1 || curves.Any(c => c.At(start, false) != c.At(start, true));
                if (jumps && i > 1) moments.Add(new Moment(start, 0, true));

                double shortest = Math.Min(length / 1e4, before);
                double step = Math.Clamp(jumps ? fastest / 10 : Math.Max(fastest / 10, before), shortest, longest), at = 0;
                before = longest;
                for (; length - at > 2 * equal * step * (1 + 1e-9); step *= 2)
                    for (int k = 0; k < equal; k++) moments.Add(new Moment(start + (at += step), step, false));
                int count = (int)Math.Ceiling((length - at) / step - 1e-9);
                double rest = (length - at) / count;
                for (int k = 1; k <= count; k++)
                    moments.Add(k < count ? new Moment(start + at + k * rest, rest, false) : new Moment(corners[i], rest, true));
            }
            return moments;
        }

        /// <summary>Memory in bytes that the results of all moments may take.</summary>
        public double ResultMemory { get; set; } = 1e9;

        // Which moments to keep the results of: all, or only the corners of the curves if all would take too much memory.
        private Func<Moment, bool> Kept(List<Moment> moments)
        {
            double most = Math.Max(ResultMemory / (ElementsNo * 27.0 + NodesNo * 5.0) / sizeof(double), 50);
            if (moments.Count <= most) return _ => true;
            if (moments.Count(m => m.IsCorner) > most)
                throw new InvalidOperationException($"The time curves need the results of {moments.Count(m => m.IsCorner)} moments; this mesh has room for {(int)most}. Shorten the analysis time.");
            return m => m.IsCorner;
        }

        /// <summary>A result at one node over time; on the border of two materials, the value in the first of them.</summary>
        public (double Time, double Value)[] History(ResultType type, int node)
        {
            var corners = Enumerable.Range(0, ElementsNo * 3).Where(i => CornerNode(i) == node).ToList();
            if (corners.Count == 0 || type == ResultType.None) return Array.Empty<(double, double)>();
            int material = corners.Min(i => MaterialOf(i / 3));
            corners.RemoveAll(i => MaterialOf(i / 3) != material);
            return TimeSteps.Select(s =>
            {
                double x = s.Deformations[node * 2], y = s.Deformations[node * 2 + 1];
                return (s.Time, type switch
                {
                    ResultType.Temperature => s.Temperatures[node],
                    ResultType.Ux => x,
                    ResultType.Uy => y,
                    >= ResultType.Ux => Math.Sqrt(x * x + y * y),
                    ResultType.PlasticStrain => corners.Average(i => s.CornerPlastic?[i] ?? 0),
                    _ => corners.Average(i => Pick(type, s.CornerStresses.AsSpan(i * 4, 4), s.CornerStrains.AsSpan(i * 4, 4)))
                });
            }).ToArray();
        }
    }
}
