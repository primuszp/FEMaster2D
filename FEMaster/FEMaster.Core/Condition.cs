namespace FEMaster.Core
{
    public enum ConditionKind
    {
        /// <summary>X and Y are 1 if that direction is fixed; it may be fixed in a moved position.</summary>
        Support,

        /// <summary>X and Y are the components of the total force.</summary>
        Force,

        /// <summary>X is the pressure, positive when it pushes on the material.</summary>
        Pressure,

        /// <summary>The ground goes on to infinity beyond the edge; X is 1.</summary>
        Infinite,

        /// <summary>X is the temperature of the edge; Y is 1, because 0 degrees is a value too.</summary>
        Temperature,

        /// <summary>Air or a liquid beside the edge: X is its temperature, to which a curve adds degrees, and Y the heat that passes per area, time and degree.</summary>
        HeatExchange
    }

    /// <summary>
    /// A support or load on an outline: on Count edges from edge First, or on point First if Count is 0.
    /// It belongs to the drawing, so it does not depend on the mesh.
    /// </summary>
    public sealed record Condition(ConditionKind Kind, int Contour, int First, int Count, double X, double Y)
    {
        /// <summary>0 = constant (forces and pressures as long as <see cref="Model.LoadDuration"/>), i = it follows Model.Curves[i - 1].</summary>
        public int Curve { get; init; }

        /// <summary>How far a support moves the body in its fixed directions; it follows the curve, or stays from the start on.</summary>
        public double MoveX { get; init; }

        public double MoveY { get; init; }

        /// <summary>It acts on the temperature, not on the forces.</summary>
        public bool IsHeat => Kind is ConditionKind.Temperature or ConditionKind.HeatExchange;

        public bool IsMoved => MoveX != 0 || MoveY != 0;

        public bool IsPoint => Count == 0;

        public bool IsEmpty => X == 0 && Y == 0;

        public bool Replaces(Condition other)
            => (Holds(Kind), Contour, First, Count) == (Holds(other.Kind), other.Contour, other.First, other.Count);

        // An edge is either supported or infinite, not both, and has a temperature of its own or takes it from the air.
        private static ConditionKind Holds(ConditionKind kind)
            => kind == ConditionKind.Infinite ? ConditionKind.Support : kind == ConditionKind.HeatExchange ? ConditionKind.Temperature : kind;
    }
}
