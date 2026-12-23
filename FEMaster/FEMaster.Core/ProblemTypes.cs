namespace FEMaster.Core
{
    /// <summary>The numbers are stored in model files.</summary>
    public enum ProblemTypes
    {
        PlaneStress = 0,
        PlaneStrain = 1,

        /// <summary>Solid of revolution: X is the radius, Y is the axis. Loads are totals for the full ring.</summary>
        Axisymmetric = 2
    }
}
