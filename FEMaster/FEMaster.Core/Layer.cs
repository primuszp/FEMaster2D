namespace FEMaster.Core
{
    /// <summary>
    /// A horizontal layer with its own material, from Top down to the next layer.
    /// The material of the project fills what is above the first layer.
    /// </summary>
    /// <param name="MeshSize">Largest element size in the layer, 0 = as in the project.</param>
    public sealed record Layer(double Top, double YoungModulus, double PoissonRatio, double MeshSize = 0);
}
