using System;

namespace FEMaster.Core
{
    /// <param name="MeshSize">Largest element size in the material, 0 = as in the project.</param>
    public record Material(double YoungModulus, double PoissonRatio, double MeshSize = 0)
    {
        /// <summary>How the stiffness falls with time; empty = elastic.</summary>
        public PronyTerm[] Relaxation { get; init; } = Array.Empty<PronyTerm>();

        public Thermal Thermal { get; init; }

        /// <summary>Mass per volume, for weight and rotation.</summary>
        public double Density { get; init; }

        /// <summary>
        /// Shear stress that moves the material by one unit of length on its neighbour: at the top of a layer, or all around an outline.
        /// 0 = slides freely, null = fully bonded. The two sides never open or overlap.
        /// </summary>
        public double? Bond { get; init; }
    }

    /// <summary>
    /// A horizontal layer with its own material, from Top down to the next layer.
    /// The material of the project fills what is above the first layer.
    /// </summary>
    public sealed record Layer(double Top, double YoungModulus, double PoissonRatio, double MeshSize = 0)
        : Material(YoungModulus, PoissonRatio, MeshSize)
    {
        public Layer(double top, Material m) : this(top, m.YoungModulus, m.PoissonRatio, m.MeshSize)
        {
            Relaxation = m.Relaxation;
            Thermal = m.Thermal;
            Bond = m.Bond;
            Density = m.Density;
        }
    }

    /// <summary>An outline that is filled with its own material, instead of the project material or a hole.</summary>
    /// <param name="Contour">Index of the outline.</param>
    public sealed record Region(int Contour, double YoungModulus, double PoissonRatio, double MeshSize = 0)
        : Material(YoungModulus, PoissonRatio, MeshSize)
    {
        public Region(int contour, Material m) : this(contour, m.YoungModulus, m.PoissonRatio, m.MeshSize)
        {
            Relaxation = m.Relaxation;
            Thermal = m.Thermal;
            Bond = m.Bond;
            Density = m.Density;
        }
    }

    /// <summary>
    /// One term of a viscoelastic material (generalized Maxwell model): this share of the instantaneous Young's modulus
    /// fades away as exp(-t / Time). Poisson's ratio stays the same.
    /// </summary>
    public readonly record struct PronyTerm(double Share, double Time);
}
