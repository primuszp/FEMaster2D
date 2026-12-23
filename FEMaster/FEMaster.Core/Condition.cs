namespace FEMaster.Core
{
    public enum ConditionKind
    {
        /// <summary>X and Y are 1 if that direction is fixed.</summary>
        Support,

        /// <summary>X and Y are the components of the total force.</summary>
        Force,

        /// <summary>X is the pressure, positive when it pushes on the material.</summary>
        Pressure
    }

    /// <summary>
    /// A support or load on an outline: on Count edges from edge First, or on point First if Count is 0.
    /// It belongs to the drawing, so it does not depend on the mesh.
    /// </summary>
    public sealed record Condition(ConditionKind Kind, int Contour, int First, int Count, double X, double Y)
    {
        public bool IsPoint => Count == 0;

        public bool IsEmpty => X == 0 && Y == 0;

        public bool Replaces(Condition other)
            => (Kind, Contour, First, Count) == (other.Kind, other.Contour, other.First, other.Count);
    }
}
