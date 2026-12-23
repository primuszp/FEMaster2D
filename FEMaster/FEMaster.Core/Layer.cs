using System;

namespace FEMaster.Core
{
    /// <summary>
    /// A horizontal layer with its own material, from Top down to the next layer.
    /// The material of the project fills what is above the first layer.
    /// </summary>
    /// <param name="MeshSize">Largest element size in the layer, 0 = as in the project.</param>
    public sealed record Layer(double Top, double YoungModulus, double PoissonRatio, double MeshSize = 0)
    {
        /// <summary>How the stiffness falls with time; empty = elastic.</summary>
        public PronyTerm[] Relaxation { get; init; } = Array.Empty<PronyTerm>();

        public Thermal Thermal { get; init; }
    }

    /// <summary>
    /// One term of a viscoelastic material (generalized Maxwell model): this share of the instantaneous Young's modulus
    /// fades away as exp(-t / Time). Poisson's ratio stays the same.
    /// </summary>
    public readonly record struct PronyTerm(double Share, double Time);
}
