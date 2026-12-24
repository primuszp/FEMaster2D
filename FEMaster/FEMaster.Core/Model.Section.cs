using System;
using System.Collections.Generic;
using System.Linq;

namespace FEMaster.Core
{
    /// <summary>A place on a straight line through the mesh, where the line enters or leaves an element.</summary>
    /// <param name="Distance">From the start of the line.</param>
    /// <param name="Material">As in <see cref="Model.Materials"/>.</param>
    public sealed record SectionPoint(double Distance, double X, double Y, int Material, int Element, double A, double B, double C)
    {
        /// <summary>The value here, from those at the element corners; see <see cref="Model.GetCornerValues"/>.</summary>
        public double Of(double[] corners) => A * corners[Element * 3] + B * corners[Element * 3 + 1] + C * corners[Element * 3 + 2];
    }

    // Results along a line.
    public partial class Model
    {
        /// <summary>
        /// The points where a line crosses the sides of the elements; results are linear between them. A new list begins
        /// after each gap in the body. On the border of two materials there are two points, because stresses jump there.
        /// A line that runs along such a border is in the first of the two.
        /// </summary>
        public List<SectionPoint[]> Section((double X, double Y) from, (double X, double Y) to)
        {
            const double tiny = 1e-9; // share of the line, and of an element
            double dx = to.X - from.X, dy = to.Y - from.Y, length = Math.Sqrt(dx * dx + dy * dy);
            var runs = new List<SectionPoint[]>();
            if (!(length > 0)) return runs;

            var pieces = new List<(double Start, double End, int Element)>();
            Span<double> at = stackalloc double[3], change = stackalloc double[3];
            for (int i = 0; i < ElementsNo; i++)
            {
                Weights(i, from.X, from.Y, at);
                Weights(i, to.X, to.Y, change);
                double start = 0, end = 1;
                for (int k = 0; k < 3; k++)
                {
                    double slope = change[k] - at[k], inside = at[k] + tiny;
                    if (slope > 0) start = Math.Max(start, -inside / slope);
                    else if (slope < 0) end = Math.Min(end, -inside / slope);
                    else if (inside < 0) end = -1;
                }
                if (end - start > 4 * tiny) pieces.Add((start, end, i));
            }
            pieces.Sort();

            var run = new List<SectionPoint>();
            double reached = double.NegativeInfinity;
            for (int next = 0; next < pieces.Count;)
            {
                if (pieces[next].End <= reached + 4 * tiny) { next++; continue; }
                // where the line runs along a side, both elements are here
                double limit = Math.Max(reached, pieces[next].Start) + 4 * tiny;
                var piece = pieces.Skip(next).TakeWhile(p => p.Start <= limit).Where(p => p.End > limit)
                    .OrderBy(p => MaterialOf(p.Element)).ThenByDescending(p => p.End).FirstOrDefault(pieces[next]);
                if (piece.Start > reached + 4 * tiny) Close();
                if (run.Count == 0 || run[^1].Material != MaterialOf(piece.Element)) run.Add(PointAt(Math.Max(piece.Start, reached), piece.Element));
                run.Add(PointAt(piece.End, piece.Element));
                reached = piece.End;
            }
            Close();
            return runs;

            void Close()
            {
                if (run.Count > 0) runs.Add(run.ToArray());
                run.Clear();
            }

            SectionPoint PointAt(double t, int element)
            {
                double x = from.X + t * dx, y = from.Y + t * dy;
                Span<double> w = stackalloc double[3];
                Weights(element, x, y, w);
                return new SectionPoint(t * length, x, y, MaterialOf(element), element, w[0], w[1], w[2]);
            }
        }

        // Area coordinates of a point, which may be outside the element.
        private void Weights(int element, double x, double y, Span<double> weights)
        {
            var e = Elements[element];
            Node a = Nodes[e.Node1 - 1], b = Nodes[e.Node2 - 1], c = Nodes[e.Node3 - 1];
            double det = CsTriangle.SignedDoubleArea(a, b, c);
            weights[0] = ((b.X - x) * (c.Y - y) - (c.X - x) * (b.Y - y)) / det;
            weights[1] = ((c.X - x) * (a.Y - y) - (a.X - x) * (c.Y - y)) / det;
            weights[2] = 1 - weights[0] - weights[1];
        }
    }
}
