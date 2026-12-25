using System;
using System.Linq;
using FEMaster.Core;

namespace FEMaster.Form
{
    /// <summary>Display names that depend on the problem type.</summary>
    internal static class Names
    {
        private static readonly string[] Plane =
            { "No result", "σx", "σy", "τxy", "σz (out of plane)", "von Mises stress", "εx", "εy", "γxy", "εz (out of plane)", "Plastic strain", "ux", "uy", "Displacement", "Temperature" };
        private static readonly string[] Axisymmetric =
            { "No result", "σr (radial)", "σz (axial)", "τrz", "σθ (hoop)", "von Mises stress", "εr (radial)", "εz (axial)", "γrz", "εθ (hoop)", "Plastic strain", "ur", "uz", "Displacement", "Temperature" };

        // In the plane through the centers of two wheels
        private static readonly string[] TwoWheels =
            { "No result", "σx (along axle)", "σz (vertical)", "τxz", "σy (across)", "von Mises stress", "εx (along axle)", "εz (vertical)", "γxz", "εy (across)", "Plastic strain", "ux", "uz", "Displacement", "Temperature" };

        /// <summary>Names in the order of <see cref="ResultType"/>.</summary>
        public static string[] Results(Model m)
            => m.HasTwoWheels ? TwoWheels : m.ProblemType == ProblemTypes.Axisymmetric ? Axisymmetric : Plane;

        public static string Of(ResultType result, Model m) => Results(m)[(int)result];

        public static (string X, string Y) Axes(Model m)
            => m.HasTwoWheels ? ("x", "z") : m.ProblemType == ProblemTypes.Axisymmetric ? ("r", "z") : ("x", "y");

        /// <summary>Name of a material by its index in <see cref="Model.Materials"/>.</summary>
        public static string Material(int index, Model m)
            => index == 0 ? "project" : index <= m.Layers.Length ? $"layer {index}" : $"outline {m.Regions[index - m.Layers.Length - 1].Contour + 1}";

        /// <summary>Air beside an edge; the curve of a day holds whole temperatures, so the 0 it is added to says nothing.</summary>
        public static string AirOf(Condition c, Model m)
        {
            string curve = c.Curve > 0 ? m.Curves[c.Curve - 1].Name : "";
            return $"Air {(curve == "" ? $"{c.X:G5}" : c.X == 0 ? curve : $"{c.X:G5} + {curve}")}, h = {c.Y:G4}";
        }

        /// <summary>A moment of the analysis, with the time of day if a curve repeats after whole days of 86400 seconds.</summary>
        public static string Time(double t, Model m)
        {
            if (!m.Curves.Any(c => c.Period > 0 && c.Period % 86400 == 0)) return $"{t:G4}";
            var clock = TimeSpan.FromSeconds(Math.Round(t));
            return $"{(t >= 86400 ? $"day {clock.Days + 1}, " : "")}{clock:hh\\:mm}";
        }

        public static string Of(ProblemTypes type) => type switch
        {
            ProblemTypes.PlaneStress => "Plane stress",
            ProblemTypes.PlaneStrain => "Plane strain",
            _ => "Axisymmetric"
        };

        public static string Of(Condition c, Model m)
        {
            var (x, y) = Axes(m);
            string value = c.Kind switch
            {
                ConditionKind.Pressure => $"Pressure {c.X:G5}",
                ConditionKind.Infinite => "Infinite",
                ConditionKind.Temperature => $"Temperature {c.X:G5}",
                ConditionKind.HeatExchange => AirOf(c, m),
                ConditionKind.Force => "Force " + string.Join(", ",
                    new[] { (Name: x, Value: c.X), (Name: y, Value: c.Y) }.Where(f => f.Value != 0).Select(f => $"{f.Name}: {f.Value:G5}")),
                _ when c.IsMoved => "Moved " + string.Join(", ",
                    new[] { (Name: x, Held: c.X, Value: c.MoveX), (Name: y, Held: c.Y, Value: c.MoveY) }.Where(d => d.Held != 0).Select(d => $"{d.Name}: {d.Value:G5}")),
                _ => c.X != 0 && c.Y != 0 ? "Fixed" : "Fixed in " + (c.X != 0 ? x : y)
            };
            if (c.Curve > 0 && c.Kind != ConditionKind.HeatExchange) value += $" × {m.Curves[c.Curve - 1].Name}";
            string place = c.IsPoint ? $"point {c.First + 1}" : c.Count == 1 ? $"edge {c.First + 1}" : $"{c.Count} edges";
            return $"{value}   ·   outline {c.Contour + 1}, {place}";
        }
    }
}
