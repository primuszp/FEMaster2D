using System;

namespace FEMaster.Core
{
    /// <summary>
    /// When a material yields and keeps a permanent strain; all 0 = it stays elastic. Metals are given by a yield stress (von Mises),
    /// soils and concrete by cohesion and friction angle (Drucker-Prager, with the same strength as Mohr-Coulomb in plane strain,
    /// otherwise in compression).
    /// </summary>
    /// <param name="YieldStress">Stress at which a tension test starts to yield.</param>
    /// <param name="Hardening">How much the yield stress grows for each unit of plastic strain.</param>
    /// <param name="Friction">Friction angle in degrees.</param>
    /// <param name="Dilation">Dilation angle in degrees: how much the material swells when it is sheared; 0 = keeps its volume.</param>
    /// <param name="Viscosity">Von Mises stress above the limit for a plastic strain rate of 1 (Perzyna's model with a linear law); 0 = flows at once.</param>
    /// <param name="Softening">How fast yield stress, hardening and cohesion fall with the temperature: they are multiplied by exp(-Softening (T - <see cref="Thermal.Reference"/>)).</param>
    public readonly record struct Plasticity(double YieldStress, double Hardening = 0, double Cohesion = 0, double Friction = 0, double Dilation = 0, double Viscosity = 0, double Softening = 0)
    {
        public bool IsSet => YieldStress != 0 || Cohesion != 0 || Friction != 0;

        internal void Validate(Material material, ProblemTypes type)
        {
            if (this == default) return;
            if (!(YieldStress >= 0 && Hardening >= 0 && Cohesion >= 0 && Friction >= 0 && Dilation >= 0 && Viscosity >= 0 && Softening >= 0) || !double.IsFinite(YieldStress + Hardening + Cohesion + Viscosity + Softening))
                throw new InvalidOperationException("Yield stress, hardening, cohesion, friction angle, dilation angle, viscosity and softening cannot be negative.");
            if (!(Friction < 90)) throw new InvalidOperationException("The friction angle must be below 90 degrees.");
            if (!(Dilation <= Friction)) throw new InvalidOperationException("The dilation angle cannot be larger than the friction angle.");
            if (YieldStress > 0 && (Cohesion > 0 || Friction > 0))
                throw new InvalidOperationException("Give either a yield stress (metals), or cohesion and friction angle (soils, concrete), not both.");
            if (Hardening > 0 && !(YieldStress > 0)) throw new InvalidOperationException("Hardening needs a yield stress.");
            if (Viscosity > 0 && !IsSet) throw new InvalidOperationException("Viscosity of the plastic flow needs a yield stress, cohesion or friction angle.");
            if (material.PoissonRatio == 0.5) throw new InvalidOperationException("A material that yields needs a Poisson's ratio below 0.5.");
            if (type == ProblemTypes.PlaneStress && IsSet && YieldStress == 0 && Cohesion == 0)
                throw new InvalidOperationException("Without cohesion a plate in plane stress has no strength.");
        }
    }

    /// <summary>
    /// Finds the stress of a material that may yield (implicit return to the yield surface sqrt(J2) + eta p = k), and how it changes with the strain.
    /// Strain and stress order as in <see cref="CsTriangle"/>.
    /// </summary>
    internal readonly struct YieldLaw
    {
        private readonly double g, bulk, eta, swell, strength, growth;
        private readonly bool planeStress;

        /// <summary>Share of the elastic stiffness that is left; the stresses are given as if it were all there, so divided by this.</summary>
        public double Left { get; init; }

        /// <summary>Share of the strength that is left at the temperature.</summary>
        public double Weaker { get; init; }

        /// <summary>By how much the limit may be passed for a unit of plastic flow in this step; infinite if there is no time to flow.</summary>
        public double Resistance { get; init; }

        /// <summary>The elastic 4x4 matrix; in plane stress the last row and column are 0.</summary>
        public readonly double[] Elastic;

        public YieldLaw(Material m, ProblemTypes type)
        {
            Left = Weaker = 1;
            planeStress = type == ProblemTypes.PlaneStress;
            g = m.YoungModulus / (2 * (1 + m.PoissonRatio));
            bulk = m.YoungModulus / (3 * (1 - 2 * m.PoissonRatio));
            var p = m.Plasticity;
            (eta, swell, strength, growth) = (0, 0, p.YieldStress / Math.Sqrt(3), p.Hardening / Math.Sqrt(3));
            if (p.YieldStress == 0)
            {
                double friction = p.Friction * Math.PI / 180, dilation = p.Dilation * Math.PI / 180, slope;
                if (type == ProblemTypes.PlaneStrain)
                {
                    swell = 3 * Math.Tan(dilation) / Math.Sqrt(9 + 12 * Math.Pow(Math.Tan(dilation), 2));
                    slope = 1 / (Math.Sqrt(1 - swell * swell / 3) + swell * Math.Sin(friction) / 3);
                }
                else
                {
                    swell = 6 * Math.Sin(dilation) / (Math.Sqrt(3) * (3 - Math.Sin(dilation)));
                    slope = 6 / (Math.Sqrt(3) * (3 - Math.Sin(friction)));
                }
                eta = slope * Math.Sin(friction);
                strength = slope * p.Cohesion * Math.Cos(friction);
            }
            Elastic = new double[16];
            var d = new Elasticity(m.YoungModulus, m.PoissonRatio, type);
            for (int i = 0; i < 4; i++)
                for (int j = 0; j < 4; j++)
                    if (i == 2 || j == 2) Elastic[i * 4 + j] = i == j ? d.D33 : 0;
                    else if (!planeStress || (i < 2 && j < 2)) Elastic[i * 4 + j] = i == j ? d.D11 : d.D12;
        }

        /// <summary>
        /// Stress for a strain without its free (thermal) part. In plane stress the strain out of the plane is filled in.
        /// </summary>
        /// <param name="plastic">Plastic strain and its accumulated length, before; afterwards the new ones.</param>
        /// <param name="tangent">4x4 change of the stress with the strain.</param>
        /// <param name="symmetric">A symmetric matrix close to it, never negative.</param>
        /// <returns>True if the material yields now.</returns>
        public bool Stress(Span<double> strain, Span<double> plastic, Span<double> stress, Span<double> tangent, Span<double> symmetric)
        {
            if (!planeStress) return Solid(strain, plastic, stress, tangent, symmetric);

            // the strain out of the plane is the one that leaves no stress there
            Span<double> before = stackalloc double[5];
            plastic.CopyTo(before);
            double sum = strain[0] - plastic[0] + strain[1] - plastic[1], ratio = (3 * bulk - 2 * g) / (3 * bulk + 4 * g);
            strain[3] = plastic[3] - ratio * sum;
            double low = double.NegativeInfinity, high = double.PositiveInfinity;
            for (int i = 0; ; i++)
            {
                before.CopyTo(plastic);
                bool yields = Solid(strain, plastic, stress, tangent, symmetric);
                double scale = Math.Abs(stress[0]) + Math.Abs(stress[1]) + Math.Abs(stress[2]);
                if (Math.Abs(stress[3]) <= 1e-12 * scale + 1e-300 || i == 60 || high - low <= 1e-15 * Math.Abs(strain[3]))
                {
                    Condense(tangent);
                    Condense(symmetric);
                    stress[3] = 0;
                    return yields;
                }
                if (stress[3] > 0) high = strain[3]; else low = strain[3];
                double next = strain[3] - stress[3] / tangent[15];
                if (!(next > low && next < high)) next = double.IsInfinity(low) || double.IsInfinity(high) ? strain[3] - 2 * stress[3] / Elastic[0] : (low + high) / 2;
                strain[3] = next;
            }
        }

        /// <summary>True if the material cannot bear this stress after so much plastic strain.</summary>
        public bool IsBeyond(ReadOnlySpan<double> s, double length)
        {
            double p = (s[0] + s[1] + s[3]) / 3, x = s[0] - p, y = s[1] - p, z = s[3] - p;
            return Math.Sqrt((x * x + y * y + z * z) / 2 + s[2] * s[2]) + eta * p > (strength + growth * length) * Weaker;
        }

        private static void Condense(Span<double> d)
        {
            for (int i = 0; i < 3; i++)
                for (int j = 0; j < 3; j++) d[i * 4 + j] -= d[i * 4 + 3] * d[12 + j] / d[15];
            for (int i = 0; i < 4; i++) d[i * 4 + 3] = d[12 + i] = 0;
        }

        private bool Solid(ReadOnlySpan<double> strain, Span<double> plastic, Span<double> stress, Span<double> tangent, Span<double> symmetric)
        {
            Span<double> s = stackalloc double[4]; // the part that changes the shape, first as if nothing yielded
            for (int i = 0; i < 4; i++) s[i] = strain[i] - plastic[i];
            double volume = s[0] + s[1] + s[3], p = bulk * volume;
            for (int i = 0; i < 4; i++) s[i] = i == 2 ? g * s[i] : 2 * g * (s[i] - volume / 3);
            double size = Math.Sqrt((s[0] * s[0] + s[1] * s[1] + s[3] * s[3]) / 2 + s[2] * s[2]);
            double limit = (strength + growth * plastic[4]) * Weaker / Left, over = size + eta * p - limit;

            if (!(over > 1e-13 * (size + limit)) || double.IsInfinity(Resistance))
            {
                for (int i = 0; i < 4; i++) stress[i] = s[i] + (i == 2 ? 0 : p);
                Isotropic(tangent, 1, 1);
                tangent.CopyTo(symmetric);
                return false;
            }

            double stiffness = g + bulk * eta * swell + growth * Weaker / Left / Math.Sqrt(3) + Resistance, flow = over / stiffness;
            double left = 1 - g * flow / size, pressure = p - bulk * swell * flow;
            if (left < 0) // beyond the tip of the cone: pulled apart
            {
                left = 0;
                flow = size / g;
                double both = Resistance + eta * eta * bulk;
                flow += (eta * (p - bulk * swell * flow) - limit - Resistance * flow) / both;
                pressure = (limit + Resistance * flow) / eta;
                Isotropic(tangent, 1e-4, Math.Max(1e-4, Resistance / both)); // not 0: a body that hangs on nothing else could not be solved
                tangent.CopyTo(symmetric);
                double drop = size > 0 ? bulk * Resistance * (eta - swell) / both / size : 0;
                for (int i = 0; i < 4; i++)
                    for (int j = 0; j < 4; j++) if (i != 2) tangent[i * 4 + j] += drop * s[j];
            }
            else
            {
                for (int i = 0; i < 4; i++) stress[i] = s[i] / size;
                Isotropic(tangent, left, 1);
                tangent.CopyTo(symmetric);
                double mean = Math.Sqrt(eta * swell);
                for (int i = 0; i < 4; i++)
                {
                    for (int j = 0; j < 4; j++)
                    {
                        double mi = i == 2 ? 0 : bulk, mj = j == 2 ? 0 : bulk, turn = g * g * flow / size * stress[i] * stress[j];
                        tangent[i * 4 + j] += turn - (g * stress[i] + swell * mi) * (g * stress[j] + eta * mj) / stiffness;
                        symmetric[i * 4 + j] += turn - (g * stress[i] + mean * mi) * (g * stress[j] + mean * mj) / stiffness;
                    }
                }
            }

            double length = 0, swollen = (p - pressure) / (3 * bulk);
            for (int i = 0; i < 4; i++)
            {
                double shape = (1 - left) * s[i] / (i == 2 ? g : 2 * g), more = shape + (i == 2 ? 0 : swollen);
                plastic[i] += more;
                length += i == 2 ? more * more / 2 : more * more;
                stress[i] = left * s[i] + (i == 2 ? 0 : pressure);
            }
            plastic[4] += Math.Sqrt(2 * length / 3);
            return true;
        }

        private void Isotropic(Span<double> d, double shape, double volume)
        {
            d.Clear();
            for (int i = 0; i < 4; i++)
                for (int j = 0; j < 4; j++)
                    if (i != 2 && j != 2) d[i * 4 + j] = volume * bulk + 2 * shape * g * ((i == j ? 1 : 0) - 1 / 3.0);
            d[10] = shape * g;
        }
    }
}
