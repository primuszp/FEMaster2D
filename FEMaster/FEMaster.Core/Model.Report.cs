using System;
using System.Linq;
using System.Text;

namespace FEMaster.Core
{
    // The results as a text, with numbers as the computer is set to show them.
    public partial class Model
    {
        public string Report()
        {
            var sb = new StringBuilder();

            sb.AppendLine("Model Statistics:");
            sb.AppendLine("Problem type: " + ProblemType + (ProblemType == ProblemTypes.Axisymmetric ? " (x = r, y = z, z = hoop; forces for the full ring)" : ""));
            sb.AppendLine($"Material: E = {YoungModulus}, nu = {PoissonRatio}");
            foreach (var l in Layers) sb.AppendLine($"Material below y = {l.Top}: E = {l.YoungModulus}, nu = {l.PoissonRatio}");
            foreach (var r in Regions) sb.AppendLine($"Material in outline {r.Contour + 1}: E = {r.YoungModulus}, nu = {r.PoissonRatio}");
            foreach (var l in Layers.Where(l => l.Bond != null)) sb.AppendLine($"Bond at y = {l.Top}: {l.Bond}");
            foreach (var r in Regions.Where(r => r.Bond != null)) sb.AppendLine($"Bond around outline {r.Contour + 1}: {r.Bond}");
            foreach (var l in Layers.Where(l => l.Friction != null)) sb.AppendLine($"Friction at y = {l.Top}: {l.Friction}{Gap(l)}");
            foreach (var r in Regions.Where(r => r.Friction != null)) sb.AppendLine($"Friction around outline {r.Contour + 1}: {r.Friction}{Gap(r)}");
            if (Materials.Any(HasBodyForce)) sb.AppendLine($"Gravity: {Gravity} downwards; rotation: {Rotation}; densities: {string.Join(", ", Materials.Select(m => m.Density))}");
            var materials = Materials;
            for (int i = 0; i < materials.Length; i++)
            {
                if (materials[i].Plasticity is not { IsSet: true } law) continue;
                string name = i == 0 ? "Material" : i <= Layers.Length ? $"Material below y = {Layers[i - 1].Top}" : $"Material in outline {Regions[i - 1 - Layers.Length].Contour + 1}";
                sb.AppendLine(name + (law.YieldStress > 0 ? $" yields at {law.YieldStress}, hardening {law.Hardening}" : $" yields: cohesion {law.Cohesion}, friction angle {law.Friction}, dilation angle {law.Dilation}") + (law.Viscosity > 0 ? $", viscosity {law.Viscosity}" : "") + (law.Softening > 0 ? $", falls by exp(-{law.Softening} x degrees above {materials[i].Thermal.Reference})" : ""));
            }
            if (Failure != null) sb.AppendLine(Failure);
            if (Split != null) sb.AppendLine($"Largest movement between the sides of a border: {Split.Origins.Distinct().Max(SlipAt)}");
            if (QuadraticElements) sb.AppendLine("Six-node elements; stresses and strains are those in the middle of the element");
            if (HasTwoWheels) sb.AppendLine($"Two wheels, {WheelSpacing} apart; x = distance from the first, towards the second; z = across");
            sb.AppendLine("Number of Nodes: " + NodesNo);
            sb.AppendLine("Number of Elements: " + ElementsNo);
            sb.AppendLine("Number of Variables: " + NodesNo * 2);
            sb.AppendLine("");

            if (TimeSteps.Length > 1)
            {
                sb.AppendLine("Time\t\tLoaded\t\tLargest displacement");
                foreach (var step in TimeSteps)
                    sb.AppendLine($"{step.Time}\t\t{(step.IsLoaded ? "yes" : "no")}\t\t{step.LargestDisplacement}");
                sb.AppendLine($"All results below are those at time {TimeSteps[CurrentStep].Time}");
                sb.AppendLine("");
            }

            if (Temperatures.Any(t => t != Temperatures[0]))
            {
                sb.AppendLine("Temperatures:");
                for (int i = 0; i < NodesNo; i++) sb.AppendLine($"{i + 1}\t\t{Temperatures[i]}");
                sb.AppendLine("");
            }

            if (AsphaltStrain is { } asphalt)
                sb.AppendLine($"Largest horizontal tension at the bottom of the asphalt: {asphalt.Strain} at x = {asphalt.X}" + Life(AsphaltFatigue, asphalt.Strain));
            if (SubgradeStrain is { } subgrade)
                sb.AppendLine($"Largest vertical compression at the top of the subgrade: {subgrade.Strain} at x = {subgrade.X}" + Life(SubgradeFatigue, subgrade.Strain));
            if (AllowedRepetitions is { } allowed) sb.AppendLine($"Allowed load repetitions: {allowed:G4}");
            if (AsphaltStrain != null) sb.AppendLine("");

            static string Gap(Material m) => m.Gap > 0 ? $", gap {m.Gap}" : m.Gap < 0 ? $", overlap {-m.Gap}" : "";

            static string Life(FatigueLaw law, double strain)
                => law.IsSet ? $"; N = {law.K1} * strain^-{law.K2} = {law.Repetitions(strain):G4}" : "";

            sb.AppendLine("Deformations:");
            sb.AppendLine("Node\t\tUx\t\tUy");
            for (int i = 0; i < NodesNo; i++) sb.AppendLine($"{i + 1}\t\t{Deformations[i * 2]}\t\t{Deformations[i * 2 + 1]}");
            sb.AppendLine("");

            foreach (var c in Conditions.Where(c => c.IsMoved))
            {
                var nodes = c.IsPoint ? NodesOn(Contours[c.Contour], c.First, 0, BoundaryEdges())
                    : EdgesOn(Contours[c.Contour], c.First, c.Count, BoundaryEdges()).SelectMany(e => new[] { e.A, e.B }).ToHashSet();
                sb.AppendLine($"Force of the support that moves by ({c.MoveX}, {c.MoveY}), outline {c.Contour + 1}, {(c.IsPoint ? "point" : "edge")} {c.First + 1}:");
                sb.AppendLine("time\t\tshare of the way\tFx\t\tFy");
                foreach (var s in TimeSteps)
                    sb.AppendLine($"{s.Time}\t\t{(c.Curve > 0 ? Curves[c.Curve - 1] : Always).At(s.Time, true):G6}\t\t{nodes.Sum(n => s.Reactions[n * 2]):G6}\t\t{nodes.Sum(n => s.Reactions[n * 2 + 1]):G6}");
                sb.AppendLine();
            }

            sb.AppendLine("Reactions:");
            sb.AppendLine("Node\t\tRx\t\tRy");
            for (int i = 0; i < NodesNo; i++)
                if (Reactions[i * 2] != 0 || Reactions[i * 2 + 1] != 0) sb.AppendLine($"{i + 1}\t\t{Reactions[i * 2]}\t\t{Reactions[i * 2 + 1]}");
            sb.AppendLine("");

            // Element stresses and strains

            sb.AppendLine("Stresses and Strains:");
            sb.AppendLine(string.Join("\t\t", "Element", "sx", "sy", "txy", "sz", "ex", "ey", "gamma_xy", "ez") + (CornerPlastic != null ? "\t\tplastic" : ""));

            ResultType[] columns =
            {
                ResultType.SigmaX, ResultType.SigmaY, ResultType.TauXY, ResultType.SigmaZ,
                ResultType.EpsilonX, ResultType.EpsilonY, ResultType.GammaXY, ResultType.EpsilonZ
            };
            if (CornerPlastic != null) columns = columns.Append(ResultType.PlasticStrain).ToArray();
            for (int i = 0; i < ElementsNo; i++)
                sb.AppendLine($"{i + 1}\t\t" + string.Join("\t\t", columns.Select(type => GetElementValue(type, i))));
            sb.AppendLine("");

            var x = Enumerable.Range(0, EntriesNo).Select(GetDeformationX).ToList();
            var y = Enumerable.Range(0, EntriesNo).Select(GetDeformationY).ToList();
            sb.AppendLine($"Maximum Displacement in X direction = {x.Max()}");
            sb.AppendLine($"Minimum Displacement in X direction = {x.Min()}");
            sb.AppendLine($"Maximum Displacement in Y direction = {y.Max()}");
            sb.AppendLine($"Minimum Displacement in Y direction = {y.Min()}");
            sb.AppendLine("");
            sb.AppendLine("Output generated by FEMaster 2D at " + DateTime.Now.ToLongDateString());

            return sb.ToString();
        }
    }
}
