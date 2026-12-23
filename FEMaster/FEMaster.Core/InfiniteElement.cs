using System;

namespace FEMaster.Core
{
    /// <summary>
    /// The ground beyond one boundary edge, out to infinity. It covers the rays that start at the pole and pass
    /// through the edge, and the displacement on a ray falls as 1 / distance, as far from a load on a half-space.
    /// It needs no nodes of its own.
    /// </summary>
    internal static class InfiniteElement
    {
        private static readonly (double S, double Weight)[] Gauss =
            { (0.5 - Math.Sqrt(0.15), 5 / 18.0), (0.5, 8 / 18.0), (0.5 + Math.Sqrt(0.15), 5 / 18.0) };

        /// <summary>
        /// Fills the 4x4 stiffness matrix (dof order ua va ub vb). In an axisymmetric model the pole lies on the axis.
        /// </summary>
        public static void Stiffness(Node a, Node b, Node pole, in Elasticity elasticity, double thickness, bool axisymmetric, Span<double> ke)
        {
            // Point = pole + t d(s), with t = 1 on the edge and s = 0..1 along it. With u = N(s) / t every strain is B(s) / t^2,
            // so the integral over t is done by hand: 1/2 for a plate, 1 for a ring.
            double ex = b.X - a.X, ey = b.Y - a.Y;
            double det = CsTriangle.SignedDoubleArea(pole, a, b);
            Span<double> strains = stackalloc double[16], stress = stackalloc double[4];
            ke.Clear();
            foreach (var (s, weight) in Gauss)
            {
                double dx = a.X + s * ex - pole.X, dy = a.Y + s * ey - pole.Y;
                strains.Clear();
                for (int i = 0; i < 2; i++)
                {
                    double n = i == 0 ? 1 - s : s, slope = i == 0 ? -1 : 1;
                    double nx = -(n * ey + slope * dy) / det, ny = (n * ex + slope * dx) / det;
                    var u = strains.Slice(i * 8, 4);
                    var v = strains.Slice(i * 8 + 4, 4);
                    u[0] = nx; u[2] = ny; u[3] = axisymmetric ? n / dx : 0;
                    v[1] = ny; v[2] = nx;
                }

                double volume = weight * Math.Abs(det) * (axisymmetric ? 2 * Math.PI * dx : thickness / 2);
                for (int j = 0; j < 4; j++)
                {
                    var strain = strains.Slice(j * 4, 4);
                    double hoop = strain[3];
                    elasticity.Stress(strain, stress);
                    strain[3] = hoop; // plane stress fills in a value that does no work
                    for (int i = 0; i < 4; i++)
                        for (int k = 0; k < 4; k++) ke[i * 4 + j] += volume * strains[i * 4 + k] * stress[k];
                }
            }
        }
    }
}
