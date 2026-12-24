using System;

namespace FEMaster.Core
{
    /// <summary>Results at one moment; an elastic model has only one. For the arrays see the properties of <see cref="Model"/>.</summary>
    public sealed record TimeStep(double Time, bool IsLoaded, double[] Deformations, double[] Reactions, double[] CornerStrains, double[] CornerStresses, double[] Temperatures)
    {
        /// <summary>How to read the displacements where materials slide on each other; null if nothing slides.</summary>
        public Split Split { get; init; }

        /// <summary>Accumulated plastic strain at the element corners; null if nothing can yield.</summary>
        public double[] CornerPlastic { get; init; }

        public double LargestDisplacement
        {
            get
            {
                double largest = 0;
                for (int i = 0; i < Deformations.Length; i += 2)
                    largest = Math.Max(largest, Deformations[i] * Deformations[i] + Deformations[i + 1] * Deformations[i + 1]);
                return Math.Sqrt(largest);
            }
        }
    }
}
