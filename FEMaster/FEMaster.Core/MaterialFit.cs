using System;
using System.Collections.Generic;
using System.Linq;

namespace FEMaster.Core
{
    /// <summary>One point of a stiffness test under a load that swings.</summary>
    /// <param name="Frequency">Swings per unit of time.</param>
    /// <param name="Modulus">Size of the complex modulus: stress amplitude divided by strain amplitude.</param>
    /// <param name="Phase">Delay of the strain in degrees; NaN = not measured.</param>
    public readonly record struct StiffnessTest(double Temperature, double Frequency, double Modulus, double Phase = double.NaN);

    /// <summary>One compression test of a cylinder.</summary>
    /// <param name="Confinement">Pressure on the side.</param>
    /// <param name="Stress">Largest stress along the axis, with the confinement in it.</param>
    /// <param name="Rate">Strain rate of a strength test, or the permanent strain that each cycle of a repeated load adds.</param>
    public readonly record struct StrengthTest(double Confinement, double Stress, double Rate);

    /// <param name="Computed">What the fitted material gives for each test: modulus, stress, or permanent strain in a cycle.</param>
    /// <param name="Error">Mean deviation from the tests, as a share of the measured values.</param>
    public sealed record MaterialFit(Material Material, double[] Computed, double Error)
    {
        /// <summary>
        /// Finds Young's modulus, the relaxation terms (about one for each power of ten in time) and, if there are several temperatures, the WLF constants.
        /// Everything else of the material stays.
        /// </summary>
        /// <param name="reference">Temperature at which the relaxation times will be given.</param>
        public static MaterialFit Stiffness(Material material, IReadOnlyList<StiffnessTest> tests, double reference)
        {
            if (tests.Count < 3 || !tests.All(t => t.Frequency > 0 && t.Modulus > 0 && double.IsFinite(t.Frequency + t.Modulus + t.Temperature)) || !double.IsFinite(reference))
                throw new InvalidOperationException("The fit needs at least 3 rows with a frequency and a modulus above 0.");
            if (tests.Any(t => !double.IsNaN(t.Phase) && !(t.Phase >= 0 && t.Phase < 90))) throw new InvalidOperationException("Phase angles must be from 0 to below 90 degrees.");
            bool hasPhases = tests.All(t => !double.IsNaN(t.Phase));
            if (!hasPhases && tests.Any(t => !double.IsNaN(t.Phase))) throw new InvalidOperationException("Give the phase angle in every row, or in none.");
            if (tests.Select(t => (t.Temperature, t.Frequency)).Distinct().Count() < 3 || tests.GroupBy(t => t.Temperature).All(g => g.Select(t => t.Frequency).Distinct().Count() < 2))
                throw new InvalidOperationException("The fit needs several frequencies at the same temperature.");

            var phases = tests.Select(t => (hasPhases ? t.Phase : FromSlope(t)) * Math.PI / 180).ToArray();
            double coldest = tests.Min(t => t.Temperature);
            var thermal = material.Thermal with { C1 = 0, C2 = 0, Reference = reference };
            if (tests.Any(t => t.Temperature != coldest))
            {
                // C2 must reach below the coldest test; for each C2 the best C1
                double least = Math.Max(reference - coldest, 0) + 50;
                Thermal Law(double c2) => thermal with { C2 = c2, C1 = Lowest(c1 => Spectrum(thermal with { C1 = c1, C2 = c2 }).Error, 0.5, 80) };
                double width = Lowest(c2 => Spectrum(Law(c2)).Error, least, least + 600);
                thermal = Law(width);
                thermal = thermal with { C1 = Math.Round(thermal.C1, 3), C2 = Math.Round(thermal.C2, 2) };
            }
            else if (reference != coldest) throw new InvalidOperationException("Tests at one temperature need that temperature as the reference.");

            var best = Spectrum(thermal);
            for (int i = 0; !hasPhases && i < 20; i++) // the phases follow from the moduli
            {
                phases = tests.Select((t, k) => best.At(k).Phase).ToArray();
                best = Spectrum(thermal);
            }
            double whole = best.Shares.Sum();
            var terms = best.Times.Select((time, i) => new PronyTerm(Short(best.Shares[i + 1] / whole), Short(time))).Where(t => t.Share > 1e-5).ToArray();
            // the strength and the viscosity are meant at the reference temperature too
            var law = material.Plasticity;
            if (law.Softening > 0)
            {
                double left = material.StrengthLeft(reference);
                law = law with { YieldStress = Short(law.YieldStress * left), Hardening = Short(law.Hardening * left), Cohesion = Short(law.Cohesion * left) };
            }
            if (law.Viscosity > 0) law = law with { Viscosity = Short(law.Viscosity * material.Thermal.Shift(reference)) };
            var fitted = material with { YoungModulus = Short(whole), Relaxation = terms, Thermal = thermal, Plasticity = law };
            var computed = tests.Select(t => Modulus(fitted, t.Temperature, t.Frequency).Size).ToArray();
            return new MaterialFit(fitted, computed, tests.Select((t, i) => Math.Abs(computed[i] / t.Modulus - 1)).Average());

            // on a logarithmic scale the slope of the modulus is about the phase as a share of 90 degrees
            double FromSlope(StiffnessTest t)
            {
                var near = tests.Where(o => o.Temperature == t.Temperature && o.Frequency != t.Frequency).OrderBy(o => Math.Abs(Math.Log(o.Frequency / t.Frequency))).ToArray();
                return near.Length == 0 ? 20 : Math.Clamp(90 * Math.Log(near[0].Modulus / t.Modulus) / Math.Log(near[0].Frequency / t.Frequency), 0, 80);
            }

            // The shares that come nearest to the tests for given shifts; share 0 is the stiffness that never fades.
            (double[] Times, double[] Shares, double Error, Func<int, (double Size, double Phase)> At) Spectrum(Thermal law)
            {
                var speeds = tests.Select(t => 2 * Math.PI * t.Frequency * law.Shift(t.Temperature)).ToArray();
                double first = 1 / speeds.Max(), last = 1 / speeds.Min();
                if (!(last / first < 1e30)) return (null, null, double.PositiveInfinity, null); // no material is that sensitive
                int steps = Math.Max((int)Math.Ceiling(Math.Log10(last / first)), 1);
                var times = Enumerable.Range(0, steps + 1).Select(i => first * Math.Pow(last / first, i / (double)steps)).ToArray();
                var a = new double[2 * tests.Count, times.Length + 1];
                var b = new double[2 * tests.Count];
                for (int k = 0; k < tests.Count; k++)
                {
                    double size = tests[k].Modulus;
                    (b[2 * k], b[2 * k + 1]) = (Math.Cos(phases[k]), Math.Sin(phases[k]));
                    a[2 * k, 0] = 1 / size;
                    for (int i = 0; i < times.Length; i++)
                    {
                        double x = speeds[k] * times[i];
                        a[2 * k, i + 1] = x * x / (1 + x * x) / size;
                        a[2 * k + 1, i + 1] = x / (1 + x * x) / size;
                    }
                }
                var shares = NotNegative(a, b);
                if (shares[0] == 0) shares[0] = 1e-6 * tests.Min(t => t.Modulus); // the solver needs something that stays
                double Row(int row) => Enumerable.Range(0, shares.Length).Sum(i => a[row, i] * shares[i]);
                double error = Math.Sqrt(Enumerable.Range(0, b.Length).Average(r => Math.Pow(Row(r) - b[r], 2)));
                return (times, shares, error, k => (Math.Sqrt(Row(2 * k) * Row(2 * k) + Row(2 * k + 1) * Row(2 * k + 1)) * tests[k].Modulus, Math.Atan2(Row(2 * k + 1), Row(2 * k))));
            }
        }

        /// <summary>Size and phase angle (degrees) of the complex modulus of a material.</summary>
        public static (double Size, double Phase) Modulus(Material material, double temperature, double frequency)
        {
            double speed = 2 * Math.PI * frequency * material.Thermal.Shift(temperature), stored = 1 - material.Relaxation.Sum(t => t.Share), lost = 0;
            foreach (var t in material.Relaxation)
            {
                double x = speed * t.Time;
                stored += t.Share * x * x / (1 + x * x);
                lost += t.Share * x / (1 + x * x);
            }
            return (material.YoungModulus * Math.Sqrt(stored * stored + lost * lost), Math.Atan2(lost, stored) * 180 / Math.PI);
        }

        /// <summary>
        /// Finds the strength and the viscosity from compression tests at a constant strain rate. Metals (a material with a yield stress) get the yield stress,
        /// others cohesion and friction angle. What the tests cannot tell stays: the friction angle if all have the same confinement, the viscosity if all have the same rate.
        /// </summary>
        public static MaterialFit Strength(Material material, IReadOnlyList<StrengthTest> tests, double temperature)
        {
            Check(tests, 1);
            if (tests.Any(t => !(t.Rate >= 0))) throw new InvalidOperationException("Strain rates cannot be negative.");
            var law = material.Plasticity;
            bool isMetal = law.YieldStress > 0, findsSlope = !isMetal && tests.Any(t => t.Confinement != tests[0].Confinement), findsRate = tests.Any(t => t.Rate != tests[0].Rate);
            double shift = material.Thermal.Shift(temperature);

            // stress - confinement = strength + viscosity * rate + slope * confinement
            double slope = isMetal ? 0 : Slope(law.Friction), viscosity = law.Viscosity * shift * Uniaxial(slope);
            var columns = new List<Func<StrengthTest, double>> { _ => 1 };
            if (findsSlope) columns.Add(t => t.Confinement);
            if (findsRate) columns.Add(t => t.Rate);
            if (tests.Distinct().Count() < columns.Count) throw new InvalidOperationException($"These tests need at least {columns.Count} different rows.");
            var a = new double[tests.Count, columns.Count];
            var b = new double[tests.Count];
            for (int k = 0; k < tests.Count; k++)
            {
                var t = tests[k];
                double q = t.Stress - t.Confinement;
                for (int i = 0; i < columns.Count; i++) a[k, i] = columns[i](t) / q;
                b[k] = (q - (findsSlope ? 0 : slope * t.Confinement) - (findsRate ? 0 : viscosity * t.Rate)) / q;
            }
            var x = NotNegative(a, b);
            double strength = x[0], left = material.StrengthLeft(temperature);
            if (findsSlope) slope = x[1];
            if (findsRate) viscosity = x[^1];
            var fitted = With(material, strength / left, slope, viscosity / shift, isMetal);
            var computed = tests.Select(t => t.Confinement + strength + viscosity * t.Rate + slope * t.Confinement).ToArray();
            return new MaterialFit(fitted, computed, tests.Select((t, i) => Math.Abs(computed[i] / t.Stress - 1)).Average());
        }

        /// <summary>
        /// Finds the strength and the viscosity from repeated pulses: from the permanent strain that each cycle adds while the curve over the cycles is straight.
        /// The friction angle stays unless there are tests at several confinements. With only one kind of test the cohesion stays too.
        /// </summary>
        /// <param name="duration">Of one pulse, without the rest after it.</param>
        public static MaterialFit RepeatedLoad(Material material, IReadOnlyList<StrengthTest> tests, double temperature, PulseShape shape, double duration)
        {
            Check(tests, 1);
            if (tests.Any(t => !(t.Rate > 0))) throw new InvalidOperationException("The permanent strain of each cycle must be above 0.");
            if (!(duration > 0) || double.IsInfinity(duration)) throw new InvalidOperationException("A pulse must last longer than 0.");
            var law = material.Plasticity;
            bool isMetal = law.YieldStress > 0;
            int kinds = tests.Select(t => (t.Confinement, t.Stress)).Distinct().Count();
            bool findsSlope = !isMetal && kinds > 2 && tests.Any(t => t.Confinement != tests[0].Confinement);
            double given = isMetal ? 0 : Slope(law.Friction), shift = material.Thermal.Shift(temperature), left = material.StrengthLeft(temperature);
            if (kinds == 1 && !law.IsSet) throw new InvalidOperationException("Give the cohesion or yield stress first, or tests at two stresses.");

            // the pulse as the solver sees it
            var pulse = TimeCurve.Pulses("", shape, 1, new[] { 0.0 }, new[] { 1.0 }, 0);
            var parts = Enumerable.Range(0, 480).Select(i => pulse.At((i + 0.5) / 480, true)).ToArray();
            double Over(StrengthTest t, double strength, double slope)
            {
                double limit = strength + slope * t.Confinement, q = t.Stress - t.Confinement;
                return duration * parts.Average(p => Math.Max(q * p - limit, 0));
            }
            double Highest(double slope) => tests.Min(t => t.Stress - t.Confinement - slope * t.Confinement);
            double Viscosity(double strength, double slope) => Math.Exp(tests.Average(t => Math.Log(Over(t, strength, slope) / t.Rate)));
            double Error(double strength, double slope)
            {
                double viscosity = Viscosity(strength, slope);
                return tests.Average(t => Math.Pow(Math.Log(Over(t, strength, slope) / viscosity / t.Rate), 2));
            }
            double Best(double slope)
            {
                double highest = Highest(slope);
                return kinds == 1 ? left * (isMetal ? law.YieldStress : Strength(law)) : Lowest(s => Error(s, slope), highest * 1e-4, highest * 0.999);
            }

            double steepest = tests.Where(t => t.Confinement > 0).Select(t => (t.Stress - t.Confinement) / t.Confinement).DefaultIfEmpty(1).Min();
            double found = findsSlope ? Lowest(m => Error(Best(m), m), steepest * 1e-3, steepest * 0.99) : given;
            if (!(Highest(found) > 0)) throw new InvalidOperationException("With this friction angle the material could bear these stresses without yielding. Lower it, or add tests at other confinements.");
            double strengthFound = Best(found);
            if (!(strengthFound < Highest(found))) throw new InvalidOperationException("With this strength the material could bear these stresses without yielding. Lower it, or add tests at another stress.");
            double flow = Viscosity(strengthFound, found);
            var computed = tests.Select(t => Over(t, strengthFound, found) / flow).ToArray();
            return new MaterialFit(With(material, strengthFound / left, found, flow / shift, isMetal), computed, tests.Select((t, i) => Math.Abs(computed[i] / t.Rate - 1)).Average());
        }

        private static void Check(IReadOnlyList<StrengthTest> tests, int least)
        {
            if (tests.Count < least || !tests.All(t => t.Confinement >= 0 && t.Stress > t.Confinement && double.IsFinite(t.Stress + t.Rate)))
                throw new InvalidOperationException("Each test needs a stress above its confinement, both as positive numbers.");
        }

        // In compression the solver's limit is  q - m (q / 3 + confinement) = k + viscosity * rate  with m = 6 sin / (3 - sin), k = 6 c cos / (3 - sin).
        // Solved for q: q = Uniaxial * (k + viscosity * rate) + slope * confinement  with Uniaxial = 1 / (1 - m / 3) and slope = m * Uniaxial = 2 sin / (1 - sin).
        private static double Slope(double friction)
        {
            double sin = Math.Sin(friction * Math.PI / 180);
            return 2 * sin / (1 - sin);
        }

        private static double Uniaxial(double slope) => 1 + slope / 3;

        // Uniaxial * k
        private static double Strength(Plasticity law)
        {
            double angle = law.Friction * Math.PI / 180;
            return 2 * law.Cohesion * Math.Cos(angle) / (1 - Math.Sin(angle));
        }

        // The tests see no swelling, so the dilation angle becomes 0.
        private static Material With(Material material, double strength, double slope, double viscosity, bool isMetal)
        {
            double angle = Math.Asin(slope / (2 + slope));
            var law = isMetal ? new Plasticity(Short(strength), Viscosity: Short(viscosity))
                : new Plasticity(0, 0, Short(strength * (1 - Math.Sin(angle)) / (2 * Math.Cos(angle))), Short(angle * 180 / Math.PI), 0, Short(viscosity / Uniaxial(slope)));
            return material with { Plasticity = law with { Softening = material.Plasticity.Softening } };
        }

        private static double Short(double value) => double.Parse(value.ToString("G6", System.Globalization.CultureInfo.InvariantCulture), System.Globalization.CultureInfo.InvariantCulture);

        /// <summary>Where a function is lowest between two positive numbers: first a coarse look, then closer around the best place.</summary>
        private static double Lowest(Func<double, double> f, double from, double to)
        {
            const int parts = 24;
            double low = Math.Log(from), high = Math.Log(to), width = (high - low) / parts;
            int best = Enumerable.Range(0, parts + 1).MinBy(i => f(Math.Exp(low + i * width)));
            double a = Math.Max(low + (best - 1) * width, low), b = Math.Min(low + (best + 1) * width, high), golden = (Math.Sqrt(5) - 1) / 2;
            double x = b - golden * (b - a), y = a + golden * (b - a), fx = f(Math.Exp(x)), fy = f(Math.Exp(y));
            while (b - a > 1e-5)
                if (fx < fy) {
                    (b, y, fy) = (y, x, fx);
                    fx = f(Math.Exp(x = b - golden * (b - a)));
                }
                else {
                    (a, x, fx) = (x, y, fy);
                    fy = f(Math.Exp(y = a + golden * (b - a)));
                }
            return Math.Exp((a + b) / 2);
        }

        /// <summary>Least squares without negative unknowns (Lawson and Hanson).</summary>
        internal static double[] NotNegative(double[,] a, double[] b)
        {
            int rows = a.GetLength(0), n = a.GetLength(1);
            var x = new double[n];
            var used = new bool[n];
            for (int round = 0; round < 10 * n; round++)
            {
                var rest = Enumerable.Range(0, rows).Select(r => b[r] - Enumerable.Range(0, n).Sum(i => a[r, i] * x[i])).ToArray();
                double Pull(int i)
                {
                    double pull = 0, size = 0;
                    for (int r = 0; r < rows; r++) (pull, size) = (pull + a[r, i] * rest[r], size + a[r, i] * a[r, i]);
                    return size > 0 ? pull / Math.Sqrt(size) : 0;
                }
                var next = Enumerable.Range(0, n).Where(i => !used[i]).Select(i => (Index: i, Pull: Pull(i))).DefaultIfEmpty((-1, 0)).MaxBy(p => p.Pull);
                if (!(next.Pull > 1e-10)) break;
                used[next.Index] = true;
                while (true)
                {
                    var trial = LeastSquares(a, b, Enumerable.Range(0, n).Where(i => used[i]).ToArray());
                    double step = 1;
                    for (int i = 0; i < n; i++) if (used[i] && trial[i] <= 0) step = Math.Min(step, x[i] / (x[i] - trial[i]));
                    for (int i = 0; i < n; i++) if (used[i]) x[i] += step * (trial[i] - x[i]);
                    if (step == 1) break;
                    for (int i = 0; i < n; i++) if (used[i] && x[i] <= 1e-14 * x.Max()) (used[i], x[i]) = (false, 0);
                }
            }
            return x;
        }

        // Orthogonal steps (modified Gram-Schmidt), which stand columns that are nearly alike better than the normal equations.
        private static double[] LeastSquares(double[,] a, double[] b, int[] columns)
        {
            int rows = b.Length, n = columns.Length;
            var q = columns.Select(c => Enumerable.Range(0, rows).Select(r => a[r, c]).ToArray()).ToArray();
            var rest = (double[])b.Clone();
            var upper = new double[n, n];
            var right = new double[n];
            for (int i = 0; i < n; i++)
            {
                double size = Math.Sqrt(q[i].Sum(v => v * v));
                upper[i, i] = size;
                for (int r = 0; r < rows; r++) q[i][r] /= size;
                for (int j = i + 1; j < n; j++)
                {
                    double dot = 0;
                    for (int r = 0; r < rows; r++) dot += q[i][r] * q[j][r];
                    upper[i, j] = dot;
                    for (int r = 0; r < rows; r++) q[j][r] -= dot * q[i][r];
                }
                for (int r = 0; r < rows; r++) right[i] += q[i][r] * rest[r];
                for (int r = 0; r < rows; r++) rest[r] -= right[i] * q[i][r];
            }
            var x = new double[a.GetLength(1)];
            for (int i = n - 1; i >= 0; i--)
            {
                double sum = right[i];
                for (int j = i + 1; j < n; j++) sum -= upper[i, j] * x[columns[j]];
                x[columns[i]] = sum / upper[i, i];
            }
            return x;
        }
    }
}
