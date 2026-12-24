using System;

namespace FEMaster.Core
{
    /// <summary>
    /// Constant Strain Triangle (CST) in closed form, for plane and axisymmetric problems.
    /// Strain and stress order: x (radial), y (axial), xy, z (hoop, or out of plane).
    /// </summary>
    public readonly struct CsTriangle
    {
        // strain_x = sum(bi*ui), strain_y = sum(ci*vi), gamma = sum(ci*ui + bi*vi), hoop strain = sum(h*ui)
        private readonly double b1, b2, b3, c1, c2, c3, h;

        public double Volume { get; }

        /// <summary>
        /// The axisymmetric element is integrated at its centroid, which is exact for uniform stress.
        /// </summary>
        public CsTriangle(Node n1, Node n2, Node n3, double thickness, bool axisymmetric = false)
        {
            double det = SignedDoubleArea(n1, n2, n3);
            b1 = (n2.Y - n3.Y) / det; b2 = (n3.Y - n1.Y) / det; b3 = (n1.Y - n2.Y) / det;
            c1 = (n3.X - n2.X) / det; c2 = (n1.X - n3.X) / det; c3 = (n2.X - n1.X) / det;

            double radius = (n1.X + n2.X + n3.X) / 3;
            h = axisymmetric ? 1 / (3 * radius) : 0;
            Volume = Math.Abs(det) * 0.5 * (axisymmetric ? 2 * Math.PI * radius : thickness);
        }

        public static double SignedDoubleArea(Node n1, Node n2, Node n3)
        {
            return (n2.X - n1.X) * (n3.Y - n1.Y) - (n3.X - n1.X) * (n2.Y - n1.Y);
        }

        /// <summary>
        /// Fills the 6x6 stiffness matrix (row-major, dof order u1 v1 u2 v2 u3 v3).
        /// </summary>
        public void Stiffness(in Elasticity d, Span<double> ke)
        {
            Span<double> b = stackalloc double[] { b1, b2, b3 };
            Span<double> c = stackalloc double[] { c1, c2, c3 };

            for (int i = 0; i < 3; i++)
            {
                for (int j = 0; j < 3; j++)
                {
                    ke[12 * i + 2 * j]     = Volume * ((b[i] * b[j] + h * h) * d.D11 + (b[i] + b[j]) * h * d.D12 + c[i] * c[j] * d.D33);
                    ke[12 * i + 2 * j + 1] = Volume * ((b[i] + h) * c[j] * d.D12 + c[i] * b[j] * d.D33);
                    ke[12 * i + 2 * j + 6] = Volume * (c[i] * (b[j] + h) * d.D12 + b[i] * c[j] * d.D33);
                    ke[12 * i + 2 * j + 7] = Volume * (c[i] * c[j] * d.D11 + b[i] * b[j] * d.D33);
                }
            }
        }

        /// <summary>Fills the strain for each displacement: 4 rows of 6.</summary>
        public void Strains(Span<double> rows)
        {
            Span<double> b = stackalloc double[] { b1, b2, b3 };
            Span<double> c = stackalloc double[] { c1, c2, c3 };
            rows.Clear();
            for (int i = 0; i < 3; i++)
            {
                rows[2 * i] = rows[12 + 2 * i + 1] = b[i];
                rows[6 + 2 * i + 1] = rows[12 + 2 * i] = c[i];
                rows[18 + 2 * i] = h;
            }
        }

        /// <summary>Fills the 3x3 matrix of heat conduction.</summary>
        public void Conductivity(double conductivity, Span<double> matrix)
        {
            Span<double> b = stackalloc double[] { b1, b2, b3 };
            Span<double> c = stackalloc double[] { c1, c2, c3 };
            for (int i = 0; i < 3; i++)
                for (int j = 0; j < 3; j++) matrix[3 * i + j] = conductivity * Volume * (b[i] * b[j] + c[i] * c[j]);
        }

        /// <summary>Fills the 6x3 matrix that turns free (thermal) strains at the corners into nodal forces.</summary>
        public void Expansion(in Elasticity d, Span<double> matrix)
        {
            Span<double> b = stackalloc double[] { b1, b2, b3 };
            Span<double> c = stackalloc double[] { c1, c2, c3 };
            for (int i = 0; i < 3; i++)
            {
                matrix.Slice(6 * i, 3).Fill(Volume * d.Hindered * (b[i] + h) / 3);
                matrix.Slice(6 * i + 3, 3).Fill(Volume * d.Hindered * c[i] / 3);
            }
        }

        public void Strain(ReadOnlySpan<double> u, Span<double> strain)
        {
            strain[0] = b1 * u[0] + b2 * u[2] + b3 * u[4];
            strain[1] = c1 * u[1] + c2 * u[3] + c3 * u[5];
            strain[2] = c1 * u[0] + b1 * u[1] + c2 * u[2] + b2 * u[3] + c3 * u[4] + b3 * u[5];
            strain[3] = h * (u[0] + u[2] + u[4]);
        }
    }

    /// <summary>Terms of the isotropic [D] matrix.</summary>
    public readonly struct Elasticity
    {
        public readonly double D11, D12, D33;
        private readonly double outOfPlane; // plane stress: strain_z = outOfPlane * (strain_x + strain_y)
        private readonly bool planeStress;

        /// <summary>Stress for a unit strain in every direction in which the body cannot move freely.</summary>
        public double Hindered => planeStress ? D11 + D12 : D11 + 2 * D12;

        public Elasticity(double modulus, double poisson, ProblemTypes type)
        {
            outOfPlane = 0;
            planeStress = type == ProblemTypes.PlaneStress;
            if (planeStress)
            {
                double cf = modulus / (1.0 - poisson * poisson);
                D11 = cf;
                D12 = poisson * cf;
                outOfPlane = -poisson / (1.0 - poisson);
            }
            else
            {
                double cf = modulus / ((1.0 + poisson) * (1.0 - 2.0 * poisson));
                D11 = (1.0 - poisson) * cf;
                D12 = poisson * cf;
            }
            D33 = modulus / (2.0 * (1.0 + poisson));
        }

        /// <summary>Computes the stress; in plane stress it also fills in the out-of-plane strain.</summary>
        public void Stress(Span<double> strain, Span<double> stress)
        {
            stress[2] = D33 * strain[2];
            if (planeStress)
            {
                stress[0] = D11 * strain[0] + D12 * strain[1];
                stress[1] = D12 * strain[0] + D11 * strain[1];
                strain[3] = outOfPlane * (strain[0] + strain[1]);
                stress[3] = 0;
                return;
            }
            stress[0] = D11 * strain[0] + D12 * (strain[1] + strain[3]);
            stress[1] = D11 * strain[1] + D12 * (strain[0] + strain[3]);
            stress[3] = D11 * strain[3] + D12 * (strain[0] + strain[1]);
        }
    }
}
