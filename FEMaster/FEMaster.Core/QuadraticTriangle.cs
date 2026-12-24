using System;
using System.Linq;

namespace FEMaster.Core
{
    /// <summary>
    /// Six-node triangle with straight sides, so its strain varies linearly.
    /// Node order: the corners 1 2 3, then the middles of the sides 12, 23, 31. Strain order as in <see cref="CsTriangle"/>.
    /// </summary>
    internal readonly ref struct QuadraticTriangle
    {
        /// <summary>Area coordinates and weights of the integration points; exact for polynomials of degree 4.</summary>
        public static readonly (double P, double Q, double R, double Weight)[] Gauss =
            new[] { (A: 0.445948490915965, Weight: 0.223381589678011), (A: 0.091576213509771, Weight: 0.109951743655322) }
                .SelectMany(g => new[] { (1 - 2 * g.A, g.A, g.A, g.Weight), (g.A, 1 - 2 * g.A, g.A, g.Weight), (g.A, g.A, 1 - 2 * g.A, g.Weight) }).ToArray();

        /// <summary>Area coordinates of the three points where the strain is most accurate.</summary>
        public static readonly (double P, double Q, double R)[] Inner = { (2 / 3.0, 1 / 6.0, 1 / 6.0), (1 / 6.0, 2 / 3.0, 1 / 6.0), (1 / 6.0, 1 / 6.0, 2 / 3.0) };

        private readonly double b1, b2, b3, c1, c2, c3, x1, x2, x3, area, thickness;
        private readonly bool axisymmetric;

        public QuadraticTriangle(Node n1, Node n2, Node n3, double thickness, bool axisymmetric)
        {
            double det = CsTriangle.SignedDoubleArea(n1, n2, n3);
            b1 = (n2.Y - n3.Y) / det; b2 = (n3.Y - n1.Y) / det; b3 = (n1.Y - n2.Y) / det;
            c1 = (n3.X - n2.X) / det; c2 = (n1.X - n3.X) / det; c3 = (n2.X - n1.X) / det;
            x1 = n1.X; x2 = n2.X; x3 = n3.X;
            area = Math.Abs(det) / 2;
            this.thickness = thickness;
            this.axisymmetric = axisymmetric;
        }

        // Derivatives of the shape functions and N / r (hoop) at a point given by its area coordinates; returns the radius.
        private double Shape(double p, double q, double r, Span<double> dx, Span<double> dy, Span<double> h)
        {
            double radius = p * x1 + q * x2 + r * x3;
            dx[0] = (4 * p - 1) * b1; dx[1] = (4 * q - 1) * b2; dx[2] = (4 * r - 1) * b3;
            dy[0] = (4 * p - 1) * c1; dy[1] = (4 * q - 1) * c2; dy[2] = (4 * r - 1) * c3;
            dx[3] = 4 * (p * b2 + q * b1); dx[4] = 4 * (q * b3 + r * b2); dx[5] = 4 * (r * b1 + p * b3);
            dy[3] = 4 * (p * c2 + q * c1); dy[4] = 4 * (q * c3 + r * c2); dy[5] = 4 * (r * c1 + p * c3);
            h.Clear();
            if (axisymmetric)
            {
                h[0] = p * (2 * p - 1) / radius; h[1] = q * (2 * q - 1) / radius; h[2] = r * (2 * r - 1) / radius;
                h[3] = 4 * p * q / radius; h[4] = 4 * q * r / radius; h[5] = 4 * r * p / radius;
            }
            return radius;
        }

        /// <summary>Fills the 12x12 stiffness matrix (row-major, dof order u1 v1 u2 v2 ...).</summary>
        public void Stiffness(in Elasticity d, Span<double> ke)
        {
            Span<double> dx = stackalloc double[6], dy = stackalloc double[6], h = stackalloc double[6];
            ke.Clear();
            foreach (var (p, q, r, weight) in Gauss)
            {
                double radius = Shape(p, q, r, dx, dy, h);
                double volume = weight * area * (axisymmetric ? 2 * Math.PI * radius : thickness);
                for (int i = 0; i < 6; i++)
                {
                    for (int j = 0; j < 6; j++)
                    {
                        int at = 24 * i + 2 * j;
                        ke[at]      += volume * ((dx[i] * dx[j] + h[i] * h[j]) * d.D11 + (dx[i] * h[j] + h[i] * dx[j]) * d.D12 + dy[i] * dy[j] * d.D33);
                        ke[at + 1]  += volume * ((dx[i] + h[i]) * dy[j] * d.D12 + dy[i] * dx[j] * d.D33);
                        ke[at + 12] += volume * (dy[i] * (dx[j] + h[j]) * d.D12 + dx[i] * dy[j] * d.D33);
                        ke[at + 13] += volume * (dy[i] * dy[j] * d.D11 + dx[i] * dx[j] * d.D33);
                    }
                }
            }
        }

        /// <summary>Fills the strain for each displacement at one of the <see cref="Inner"/> points: 4 rows of 12. Returns the share of the volume.</summary>
        public double Strains((double P, double Q, double R) at, Span<double> rows)
        {
            Span<double> dx = stackalloc double[6], dy = stackalloc double[6], h = stackalloc double[6];
            double radius = Shape(at.P, at.Q, at.R, dx, dy, h);
            rows.Clear();
            for (int i = 0; i < 6; i++)
            {
                rows[2 * i] = rows[24 + 2 * i + 1] = dx[i];
                rows[12 + 2 * i + 1] = rows[24 + 2 * i] = dy[i];
                rows[36 + 2 * i] = h[i];
            }
            return area / 3 * (axisymmetric ? 2 * Math.PI * radius : thickness);
        }

        /// <summary>Fills the 12x3 matrix that turns free (thermal) strains at the corners into nodal forces.</summary>
        public void Expansion(in Elasticity d, Span<double> matrix)
        {
            Span<double> dx = stackalloc double[6], dy = stackalloc double[6], h = stackalloc double[6];
            matrix.Clear();
            foreach (var (p, q, r, weight) in Gauss)
            {
                double radius = Shape(p, q, r, dx, dy, h);
                double force = weight * area * (axisymmetric ? 2 * Math.PI * radius : thickness) * d.Hindered;
                for (int i = 0; i < 6; i++)
                {
                    for (int corner = 0; corner < 3; corner++)
                    {
                        double share = force * (corner == 0 ? p : corner == 1 ? q : r);
                        matrix[6 * i + corner] += share * (dx[i] + h[i]);
                        matrix[6 * i + 3 + corner] += share * dy[i];
                    }
                }
            }
        }

        /// <summary>
        /// Strain at the three corners. It is taken at inner points, where it is most accurate and where the radius
        /// is never zero, and extended to the corners.
        /// </summary>
        public void CornerStrains(ReadOnlySpan<double> u, Span<double> corners)
        {
            Span<double> dx = stackalloc double[6], dy = stackalloc double[6], h = stackalloc double[6];
            Span<double> strain = stackalloc double[4];
            corners.Clear();
            for (int k = 0; k < 3; k++)
            {
                Shape(Inner[k].P, Inner[k].Q, Inner[k].R, dx, dy, h);
                strain.Clear();
                for (int i = 0; i < 6; i++)
                {
                    strain[0] += dx[i] * u[2 * i];
                    strain[1] += dy[i] * u[2 * i + 1];
                    strain[2] += dy[i] * u[2 * i] + dx[i] * u[2 * i + 1];
                    strain[3] += h[i] * u[2 * i];
                }
                for (int corner = 0; corner < 3; corner++)
                    for (int i = 0; i < 4; i++) corners[corner * 4 + i] += strain[i] * ((corner == k ? 2 : 0) - 1 / 3.0);
            }
        }
    }
}
