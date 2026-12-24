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

        /// <summary>Largest horizontal tension at the bottom of the asphalt layers; null without results or layers.</summary>
        public (double Strain, double X)? AsphaltStrain => !HasResults || Layers.Length == 0 ? null
            : Enumerable.Range(0, Math.Min(AsphaltLayers, Layers.Length)).Select(i => LargestAt(Layers[i].Top, i, (ResultType.EpsilonX, 1), (ResultType.EpsilonZ, 1))).MaxBy(s => s?.Strain);

        /// <summary>Largest vertical compression, as a positive number, at the top of the lowest layer; null without results or layers.</summary>
        public (double Strain, double X)? SubgradeStrain => Layers.Length == 0 ? null
            : LargestAt(Layers[Layers.Length - 1].Top, Layers.Length, (ResultType.EpsilonY, -1));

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

        // Largest of the given strains along a layer border, taken from the elements of one layer only.
        private (double Strain, double X)? LargestAt(double y, int layer, params (ResultType Type, int Sign)[] strains)
        {
            if (!HasResults) return null;
            (double Strain, double X)? largest = null;
            foreach (var (type, sign) in strains)
            {
                var values = GetCornerValues(type, out _, out _);
                for (int i = 0; i < values.Length; i++)
                {
                    var n = Nodes[CornerNode(i)];
                    if (Math.Abs(n.Y - y) > 1e-9 * (1 + Math.Abs(y)) || MaterialOf(i / 3) != layer) continue;
                    if (largest == null || sign * values[i] > largest.Value.Strain) largest = (sign * values[i], n.X);
                }
            }
            return largest;
        }
    }
}
