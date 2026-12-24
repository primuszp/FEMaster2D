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
        private static readonly ResultType[] Types = Enum.GetValues<ResultType>().Where(t => t != ResultType.None).ToArray();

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
            for (int i = 0; i < m.ElementsNo * 3; i++)
            {
                var e = m.Elements[i / 3];
                corners.TryAdd(((i % 3 == 0 ? e.Node1 : i % 3 == 1 ? e.Node2 : e.Node3) - 1, m.MaterialOf(i / 3)), i);
            }
            Row(writer, culture, new object[] { "Node", x, y, "Material" }.Concat(Headers(m)));
            foreach (var ((node, material), corner) in corners)
                Row(writer, culture, new object[] { node + 1, m.Nodes[node].X, m.Nodes[node].Y, Names.Material(material, m) }.Concat(values.Select(v => (object)v[corner])));
        }

        /// <summary>All time steps at one node.</summary>
        public static void History(TextWriter writer, Model m, int node, CultureInfo culture)
        {
            var columns = Types.Select(t => m.History(t, node)).ToArray();
            Row(writer, culture, new object[] { "Time" }.Concat(Headers(m)));
            for (int s = 0; s < columns[0].Length; s++)
                Row(writer, culture, columns.Select(c => (object)c[s].Value).Prepend(columns[0][s].Time));
        }

        private static IEnumerable<object> Headers(Model m) => Types.Select(t => Names.Of(t, m));

        private static double[][] Values(Model m) => Types.Select(t => m.GetCornerValues(t, out _, out _)).ToArray();

        private static void Row(TextWriter writer, CultureInfo culture, IEnumerable<object> cells)
        {
            string separator = culture.TextInfo.ListSeparator;
            if (separator == culture.NumberFormat.NumberDecimalSeparator) separator = ";";
            writer.WriteLine(string.Join(separator, cells.Select(c => Convert.ToString(c, culture))));
        }
    }
}
