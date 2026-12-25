using System;

namespace FEMaster.Core
{
    /// <param name="MeshSize">Largest element size in the material, 0 = as in the project.</param>
    public record Material(double YoungModulus, double PoissonRatio, double MeshSize = 0)
    {
        /// <summary>How the stiffness falls with time; empty = elastic.</summary>
        public PronyTerm[] Relaxation { get; init; } = Array.Empty<PronyTerm>();

        public Thermal Thermal { get; init; }

        public Plasticity Plasticity { get; init; }

        /// <summary>By how much yield stress and cohesion are multiplied at a temperature.</summary>
        internal double StrengthLeft(double temperature) => Math.Exp(-Plasticity.Softening * (temperature - Thermal.Reference));

        /// <summary>Mass per volume, for weight and rotation.</summary>
        public double Density { get; init; }

        /// <summary>
        /// Shear stress that moves the material by one unit of length on its neighbour: at the top of a layer, or all around an outline.
        /// 0 = slides freely, null = fully bonded. The two sides never open or overlap.
        /// </summary>
        public double? Bond { get; init; }

        /// <summary>
        /// Friction coefficient of the same border instead of a bond: the sides can open, and hold each other only while they are pressed together.
        /// 0 = smooth, null = no such contact.
        /// </summary>
        public double? Friction { get; init; }

        /// <summary>
        /// How much smaller the layer or outline is than drawn, across the same border: a gap that must close before the sides touch.
        /// Below 0 it is larger, so the sides press on each other from the start. Only with <see cref="Friction"/>; an outline has it all around.
        /// </summary>
        public double Gap { get; init; }
    }

    /// <summary>
    /// A horizontal layer with its own material, from Top down to the next layer.
    /// The material of the project fills what is above the first layer.
    /// </summary>
    public sealed record Layer : Material
    {
        public double Top { get; init; }

        public Layer(double top, double youngModulus, double poissonRatio, double meshSize = 0) : base(youngModulus, poissonRatio, meshSize) => Top = top;

        public Layer(double top, Material material) : base(material) => Top = top;
    }

    /// <summary>An outline that is filled with its own material, instead of the project material or a hole.</summary>
    public sealed record Region : Material
    {
        /// <summary>Index of the outline.</summary>
        public int Contour { get; init; }

        public Region(int contour, double youngModulus, double poissonRatio, double meshSize = 0) : base(youngModulus, poissonRatio, meshSize) => Contour = contour;

        public Region(int contour, Material material) : base(material) => Contour = contour;
    }

    /// <summary>
    /// One term of a viscoelastic material (generalized Maxwell model): this share of the instantaneous Young's modulus
    /// fades away as exp(-t / Time). Poisson's ratio stays the same.
    /// </summary>
    public readonly record struct PronyTerm(double Share, double Time);
}
