using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using FEMaster.Core;

namespace FEMaster.Form
{
    /// <summary>
    /// Tables of results for a spreadsheet, with every kind of result. Separators are those of the given culture,
    /// so that Excel with the same settings opens the file directly.
    /// </summary>
    public static class CsvExport
    {
        private static IEnumerable<ResultType> Types(Model m) => Enum.GetValues<ResultType>().Where(t => t != ResultType.None && (t != ResultType.PlasticStrain || m.CornerPlastic != null));

        /// <summary>The shown time step along a line; an empty row stands for a gap in the body.</summary>
        public static void Section(TextWriter writer, Model m, List<SectionPoint[]> runs, CultureInfo culture)
        {
            var (x, y) = Names.Axes(m);
            var values = Values(m);
            Row(writer, culture, new object[] { "Distance", x, y, "Material" }.Concat(Headers(m)));
            for (int i = 0; i < runs.Count; i++)
            {
                if (i > 0) writer.WriteLine();
                foreach (var p in runs[i])
                    Row(writer, culture, new object[] { p.Distance, p.X, p.Y, Names.Material(p.Material, m) }.Concat(values.Select(v => (object)p.Of(v))));
            }
        }

        /// <summary>The shown time step at every node; nodes between two materials have a row for each.</summary>
        public static void Nodes(TextWriter writer, Model m, CultureInfo culture)
        {
            var (x, y) = Names.Axes(m);
            var values = Values(m);
            var corners = new SortedDictionary<(int Node, int Material), int>();
            for (int i = 0; i < m.ElementsNo * 3; i++) corners.TryAdd((m.CornerNode(i), m.MaterialOf(i / 3)), i);

            Row(writer, culture, new object[] { "Node", x, y, "Material" }.Concat(Headers(m)));
            foreach (var ((node, material), corner) in corners)
                Row(writer, culture, new object[] { node + 1, m.Nodes[node].X, m.Nodes[node].Y, Names.Material(material, m) }.Concat(values.Select(v => (object)v[corner])));
        }

        /// <summary>All time steps at one node.</summary>
        public static void History(TextWriter writer, Model m, int node, CultureInfo culture)
        {
            var columns = Types(m).Select(t => m.History(t, node)).ToArray();
            Row(writer, culture, new object[] { "Time" }.Concat(Headers(m)));
            for (int s = 0; s < columns[0].Length; s++)
                Row(writer, culture, columns.Select(c => (object)c[s].Value).Prepend(columns[0][s].Time));
        }

        /// <summary>What the wheels do in each part of the day of each month.</summary>
        public static void Year(TextWriter writer, PavementYear year, PavementYearResult result, CultureInfo culture)
        {
            Row(writer, culture, new object[] { "Month", "From hour", "To hour", "Surface temperature", "Asphalt temperature", "Wheels", "Asphalt strain", "Subgrade strain", "Asphalt damage", "Subgrade damage", "Settlement by the first wheel" });
            int hours = 24 / year.Traffic.Length;
            foreach (var s in result.States)
                Row(writer, culture, new object[] { s.Month + 1, s.Part * hours, (s.Part + 1) * hours, s.Surface, s.Asphalt, s.Wheels, s.AsphaltStrain, s.SubgradeStrain, s.AsphaltDamage, s.SubgradeDamage, s.Settlement });
        }

        /// <summary>What one pass of each vehicle does, in one state of the road or in the 24 hours of a day.</summary>
        public static void Vehicles(TextWriter writer, VehicleState[] states, CultureInfo culture)
        {
            Row(writer, culture, new object[] { "Hour", "Surface temperature", "Vehicle", "Passes", "Speed", "Asphalt strain across", "Asphalt strain along", "Ground strain", "Asphalt damage", "Ground damage", "Equal wheels for the asphalt", "Equal wheels for the ground", "Settlement by the first pass", "Equal wheels for the rut" });
            foreach (var (state, hour) in states.Select((s, i) => (s, i)))
                foreach (var p in state.Passes)
                    Row(writer, culture, new object[] { states.Length > 1 ? hour : "", state.Road.Temperatures[0], p.Vehicle.Name.Replace(';', ' ').Replace(',', ' '), p.Vehicle.PerDay * state.Road.Days, p.Vehicle.Speed, p.Across.Max(), p.Along.Max(), p.Ground.Max(), p.AsphaltDamage, p.GroundDamage, p.AsphaltWheels, p.GroundWheels, p.Settlement, p.RutWheels });
        }

        private static IEnumerable<object> Headers(Model m) => Types(m).Select(t => Names.Of(t, m));

        private static double[][] Values(Model m) => Types(m).Select(t => m.GetCornerValues(t, out _, out _)).ToArray();

        private static void Row(TextWriter writer, CultureInfo culture, IEnumerable<object> cells)
        {
            string separator = culture.TextInfo.ListSeparator;
            if (separator == culture.NumberFormat.NumberDecimalSeparator) separator = ";";
            writer.WriteLine(string.Join(separator, cells.Select(c => Convert.ToString(c, culture))));
        }
    }
}
