using System;
using System.Collections.Generic;
using System.Linq;

namespace FEMaster.Core
{
    /// <param name="Thickness">Not used in the lowest layer, which goes on to infinity.</param>
    /// <param name="Material">With the bond to the layer above; its element size is chosen for the pavement.</param>
    public sealed record PavementLayer(double Thickness, Material Material);

    /// <summary>
    /// Any number of level layers on an infinite ground, under a pressure on a circle, on two of them, or on a long strip.
    /// Makes a model with its mesh, and reads one back. A strip is half of the body, with its middle at x = 0.
    /// </summary>
    /// <param name="Layers">From the surface down. One layer is a half-space.</param>
    /// <param name="WheelSpacing">Distance between the centers of two equal wheels, 0 = one wheel.</param>
    /// <param name="Radius">Of the loaded circle, or half the width of the strip.</param>
    /// <param name="Type">Axisymmetric = circle; plane strain = strip without end; plane stress = plate that is loaded on its edge.</param>
    public sealed record Pavement(PavementLayer[] Layers, double Pressure, double Radius, double WheelSpacing = 0, ProblemTypes Type = ProblemTypes.Axisymmetric)
    {
        private const int LoadedEdge = 3; // of the outline

        private static readonly Condition Middle = new Condition(ConditionKind.Support, 0, 4, 1, 1, 0);

        /// <summary>Makes the model this pavement. If it was one already, what else is in it stays: curves, temperatures, fatigue.</summary>
        public void ApplyTo(Model m)
        {
            if (Layers.Length == 0) throw new InvalidOperationException("A pavement needs at least one layer.");
            if (!Layers.SkipLast(1).All(l => l.Thickness > 0 && double.IsFinite(l.Thickness))) throw new InvalidOperationException("The thickness of a layer must be positive.");
            if (!(Radius > 0) || double.IsInfinity(Radius)) throw new InvalidOperationException("The radius of the load must be positive.");
            if (!double.IsFinite(Pressure)) throw new InvalidOperationException("The pressure must be a finite number.");

            if (WheelSpacing > 0 && Type != ProblemTypes.Axisymmetric) throw new InvalidOperationException("A second wheel needs loads on circles, so an axisymmetric model.");

            var before = Of(m);
            m.ProblemType = Type;
            m.WheelSpacing = WheelSpacing;
            m.QuadraticElements = true;
            m.MeshSize = Radius / 8;
            m.MeshGrowth = 0.1;

            m.ProjectMaterial = Layers[0].Material;
            var layers = new List<Layer>();
            double depth = 0;
            for (int i = 1; i < Layers.Length; i++)
            {
                depth += Layers[i - 1].Thickness;
                double thickness = i < Layers.Length - 1 ? Layers[i].Thickness : double.PositiveInfinity;
                layers.Add(new Layer(-depth, Layers[i].Material with { MeshSize = thickness < m.MeshSize ? thickness : 0 }));
            }
            m.Layers = layers.ToArray();
            m.Regions = Array.Empty<Region>();
            if (Layers.Length > 1) m.MeshSize = Math.Min(m.MeshSize, Layers[0].Thickness);
            m.ValidateMaterial();

            m.PointLoads = Array.Empty<PointLoad>();
            m.Supports = Array.Empty<Support>();
            if (before == null)
            {
                m.Conditions = new[]
                {
                    new Condition(ConditionKind.Infinite, 0, 0, 1, 1, 0), new Condition(ConditionKind.Infinite, 0, 1, 1, 1, 0),
                    new Condition(ConditionKind.Pressure, 0, LoadedEdge, 1, Pressure, 0)
                };
            }
            else m.Conditions = m.Conditions.Where(c => c != Middle).Select(c => c.Kind == ConditionKind.Pressure ? c with { X = Pressure } : c).ToArray();
            if (Type != ProblemTypes.Axisymmetric) m.Conditions = m.Conditions.Append(Middle).ToArray();
            MeshGenerator.Generate(m, new[] { Outline(Size(), Radius) });
        }

        /// <summary>The pavement that a model is; null if it is something else.</summary>
        public static Pavement Of(Model m)
        {
            if (m.Contours.Length != 1 || m.Contours[0].Length != 5 || m.Regions.Length > 0 || m.LoadsNo + m.SupportsNo > 0) return null;
            var (size, radius) = (m.Contours[0][1].X, m.Contours[0][LoadedEdge].X);
            if (!m.Contours[0].SequenceEqual(Outline(size, radius)) || !(radius > 0 && radius < size) || m.Layers.Any(l => l.Top >= 0 || l.Top <= -size)) return null;
            var mechanical = m.Conditions.Where(c => c.Kind != ConditionKind.Temperature && c != Middle).ToArray(); // the middle may be missing after a change of the problem type
            var pressure = mechanical.FirstOrDefault(c => c.Kind == ConditionKind.Pressure);
            if (mechanical.Length != 3 || pressure is not { Contour: 0, First: LoadedEdge, Count: 1 } || !new[] { 0, 1 }.All(i => mechanical.Any(c => c.Kind == ConditionKind.Infinite && c.First == i && c.Count == 1))) return null;

            var tops = m.Layers.Select(l => l.Top).Prepend(0).ToArray();
            return new Pavement(m.Materials.Select((material, i) => new PavementLayer(i + 1 < tops.Length ? Math.Round(tops[i] - tops[i + 1], 9) : 0, material)).ToArray(),
                pressure.X, radius, m.HasTwoWheels ? m.WheelSpacing : 0, m.ProblemType);
        }

        private static (double X, double Y)[] Outline(double size, double radius) => new[] { (0, -size), (size, -size), (size, 0), (radius, 0), (0.0, 0.0) };

        // How far the mesh goes; the infinite edges take the rest. Stiff layers spread the load as thicker ones of the ground would.
        private double Size()
        {
            double ground = Layers[^1].Material.YoungModulus;
            double depth = Layers.SkipLast(1).Sum(l => l.Thickness), equivalent = Layers.SkipLast(1).Sum(l => l.Thickness * Math.Cbrt(l.Material.YoungModulus / ground));
            double size = Math.Max(20 * Radius + WheelSpacing, 4 * Math.Max(depth, equivalent));
            if (Type != ProblemTypes.Axisymmetric) size *= 4; // the stress of a strip falls more slowly than that of a circle
            double unit = Math.Pow(10, Math.Floor(Math.Log10(size)) - 1);
            return Math.Ceiling(size / unit) * unit;
        }

    }
}
