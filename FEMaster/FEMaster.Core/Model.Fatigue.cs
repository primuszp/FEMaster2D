using System;
using System.Linq;

namespace FEMaster.Core
{
    /// <summary>Allowed load repetitions N = K1 * strain^-K2, with the strain as a plain number (200 microstrain = 0.0002).</summary>
    public readonly record struct FatigueLaw(double K1, double K2)
    {
        public bool IsSet => K1 > 0 && K2 > 0;

        /// <summary>Infinite if the strain does no damage.</summary>
        public double Repetitions(double strain) => strain > 0 ? K1 * Math.Pow(strain, -K2) : double.PositiveInfinity;
    }

    // Life of a layered pavement: the project material and maybe some layers below it are the asphalt, the lowest layer the subgrade.
    public partial class Model
    {
        public FatigueLaw AsphaltFatigue { get; set; }

        public FatigueLaw SubgradeFatigue { get; set; }

        /// <summary>How many layers from the surface down are asphalt.</summary>
        public int AsphaltLayers { get; set; } = 1;

        /// <summary>Climate and traffic of a year; null if not given.</summary>
        public PavementYear Year { get; set; }

        /// <summary>Vehicles that pass on a pavement; null if not given.</summary>
        public VehicleTraffic Traffic { get; set; }

        /// <summary>Largest horizontal tension at the bottom of the asphalt layers; null without results or layers.</summary>
        public (double Strain, double X)? AsphaltStrain
            => LargestAt(Layers.Take(AsphaltLayers).Select(l => (double?)l.Top).ToArray(), (ResultType.EpsilonX, 1), (ResultType.EpsilonZ, 1));

        /// <summary>Largest vertical compression, as a positive number, at the top of the lowest layer; null without results or layers.</summary>
        public (double Strain, double X)? SubgradeStrain
            => LargestAt(Layers.Select((l, i) => i == Layers.Length - 1 ? l.Top : (double?)null).Prepend(null).ToArray(), (ResultType.EpsilonY, -1));

        /// <summary>Load repetitions that both the asphalt and the subgrade can take; null if neither can be computed.</summary>
        public double? AllowedRepetitions
        {
            get
            {
                double? asphalt = AsphaltFatigue.IsSet && AsphaltStrain is { } a ? AsphaltFatigue.Repetitions(a.Strain) : null;
                double? subgrade = SubgradeFatigue.IsSet && SubgradeStrain is { } s ? SubgradeFatigue.Repetitions(s.Strain) : null;
                return asphalt == null ? subgrade : subgrade == null ? asphalt : Math.Min(asphalt.Value, subgrade.Value);
            }
        }

        // Largest of the given strains, from the elements that touch the border of their own material; null = its border does not count.
        private (double Strain, double X)? LargestAt(double?[] borders, params (ResultType Type, int Sign)[] strains)
        {
            if (!HasResults || Layers.Length == 0) return null;
            (double Strain, double X)? largest = null;
            foreach (var (type, sign) in strains)
            {
                var values = GetCornerValues(type, out _, out _);
                for (int i = 0; i < values.Length; i++)
                {
                    int material = MaterialOf(i / 3);
                    if (material >= borders.Length || borders[material] is not { } y) continue;
                    var n = Nodes[CornerNode(i)];
                    if (Math.Abs(n.Y - y) > 1e-9 * (1 + Math.Abs(y))) continue;
                    if (largest == null || sign * values[i] > largest.Value.Strain) largest = (sign * values[i], n.X);
                }
            }
            return largest;
        }
    }
}
