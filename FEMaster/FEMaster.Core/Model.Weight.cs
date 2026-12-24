using System;

namespace FEMaster.Core
{
    // Forces on the whole body: weight and rotation.
    public partial class Model
    {
        /// <summary>Mass per volume of the project material.</summary>
        public double Density { get; set; }

        /// <summary>Acceleration of gravity, downwards (-y); 0 = no weight.</summary>
        public double Gravity { get; set; }

        /// <summary>
        /// Constant angular velocity in radians per time: around the axis in axisymmetric problems, otherwise around the point (0, 0).
        /// </summary>
        public double Rotation { get; set; }

        private bool HasBodyForce(Material m) => m.Density > 0 && (Gravity != 0 || Rotation != 0);

        // The integration is exact for weight and rotation, with both kinds of elements.
        private void ApplyBodyForces(SolverMesh mesh, double[] loads)
        {
            var materials = Materials;
            bool axisymmetric = ProblemType == ProblemTypes.Axisymmetric;
            Span<double> shape = stackalloc double[6];
            for (int i = 0; i < ElementsNo; i++)
            {
                var material = materials[MaterialOf(i)];
                if (!HasBodyForce(material)) continue;
                var nodes = mesh.Connectivity.AsSpan(i * mesh.PerElement, mesh.PerElement);
                Node a = mesh.Nodes[nodes[0]], b = mesh.Nodes[nodes[1]], c = mesh.Nodes[nodes[2]];
                double area = Math.Abs(CsTriangle.SignedDoubleArea(a, b, c)) / 2, outward = Rotation * Rotation;
                foreach (var (at, weight) in QuadraticTriangle.Gauss)
                {
                    for (int k = 0; k < 3; k++)
                    {
                        double p = k == 0 ? 1 - 2 * at : at, q = k == 1 ? 1 - 2 * at : at, r = k == 2 ? 1 - 2 * at : at;
                        double x = p * a.X + q * b.X + r * c.X, y = p * a.Y + q * b.Y + r * c.Y;
                        double mass = material.Density * weight * area * (axisymmetric ? 2 * Math.PI * x : Thickness);
                        double fx = mass * outward * x, fy = mass * ((axisymmetric ? 0 : outward * y) - Gravity);
                        if (nodes.Length == 3) (shape[0], shape[1], shape[2]) = (p, q, r);
                        else
                        {
                            (shape[0], shape[1], shape[2]) = (p * (2 * p - 1), q * (2 * q - 1), r * (2 * r - 1));
                            (shape[3], shape[4], shape[5]) = (4 * p * q, 4 * q * r, 4 * r * p);
                        }
                        for (int n = 0; n < nodes.Length; n++)
                        {
                            loads[nodes[n] * 2] += shape[n] * fx;
                            loads[nodes[n] * 2 + 1] += shape[n] * fy;
                        }
                    }
                }
            }
        }
    }
}
