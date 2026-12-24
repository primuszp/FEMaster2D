using System;
using System.Collections.Generic;
using System.Linq;

namespace FEMaster.Core
{
    /// <summary>
    /// The body that the outlines describe. They are painted from the largest to the smallest: an outline with its own
    /// material fills its inside; any other one makes a hole where there was material, and project material where there was none.
    /// </summary>
    internal sealed class Shape
    {
        private readonly struct Area
        {
            public readonly (double X, double Y)[] Points;
            public readonly int Index, Region; // Region: 0 = none, i = Regions[i - 1]
            private readonly double left, right, bottom, top;

            public Area((double X, double Y)[] points, int index, int region)
            {
                Index = index;
                Points = points;
                Region = region;
                left = points.Min(p => p.X); right = points.Max(p => p.X);
                bottom = points.Min(p => p.Y); top = points.Max(p => p.Y);
            }

            public bool Contains((double X, double Y) p) => p.X >= left && p.X <= right && p.Y >= bottom && p.Y <= top
                && MeshGenerator.IsInside(Points, p);
        }

        private readonly Area[] areas;
        private readonly (double X, double Y)[][] contours;
        private readonly Layer[] layers;

        /// <summary>The outlines with extra points where another outline touches them.</summary>
        public (double X, double Y)[][] Outlines { get; }

        public Shape((double X, double Y)[][] contours, Layer[] layers, Region[] regions)
        {
            this.contours = contours;
            this.layers = layers;
            Outlines = contours.Select(c => c.SelectMany((a, i) => Split(a, c[(i + 1) % c.Length])).ToArray()).ToArray();
            var region = new int[Outlines.Length];
            for (int i = 0; i < regions.Length; i++) region[regions[i].Contour] = i + 1;
            areas = Outlines.Select((o, i) => new Area(o, i, region[i])).OrderByDescending(a => Math.Round(Size(a.Points), 9)).ToArray();
        }

        // Relative to the first outline, so that rounding does not tell apart two outlines of the same shape.
        private double Size((double X, double Y)[] points) => Size2(points) / Size2(Outlines[0]);

        private static double Size2((double X, double Y)[] points)
            => Math.Abs(points.Select((p, i) => (P: p, Q: points[(i + 1) % points.Length]))
                .Sum(e => (e.P.X - points[0].X) * (e.Q.Y - points[0].Y) - (e.Q.X - points[0].X) * (e.P.Y - points[0].Y)));

        /// <summary>The material at a point as in <see cref="Model.Materials"/>, -1 outside the body.</summary>
        public int At((double X, double Y) p)
        {
            const int project = 0, none = -1;
            int found = none;
            foreach (var area in areas)
                if (area.Contains(p)) found = area.Region > 0 ? layers.Length + area.Region : found == none ? project : none;
            return found == project ? Model.LayerAt(layers, p.Y) : found;
        }

        public int OutlineAt((double X, double Y) p) => areas.Where(a => a.Contains(p)).Select(a => a.Index).DefaultIfEmpty(-1).Last();

        /// <summary>The materials left and right of an edge that no other outline divides.</summary>
        public (int Left, int Right) Beside((double X, double Y) a, (double X, double Y) b)
        {
            double x = (a.X + b.X) / 2, y = (a.Y + b.Y) / 2, dx = (b.X - a.X) * 1e-6, dy = (b.Y - a.Y) * 1e-6;
            return (At((x - dy, y + dx)), At((x + dy, y - dx)));
        }

        /// <summary>The parts of an outline edge with the body on one side only.</summary>
        public IEnumerable<((double X, double Y) A, (double X, double Y) B)> FreeParts((double X, double Y) a, (double X, double Y) b)
        {
            var points = Split(a, b).Append(b).ToList();
            return points.Zip(points.Skip(1)).Where(p =>
            {
                var (left, right) = Beside(p.First, p.Second);
                return left < 0 != right < 0;
            });
        }

        // The start of an edge and the points of outlines on it.
        private IEnumerable<(double X, double Y)> Split((double X, double Y) a, (double X, double Y) b)
            => contours.SelectMany(c => c).Where(p => IsOn(p, a, b)).Distinct()
                .OrderBy(p => Math.Abs(p.X - a.X) + Math.Abs(p.Y - a.Y)).Prepend(a);

        /// <summary>True if the point lies on the edge between its ends.</summary>
        public static bool IsOn((double X, double Y) p, (double X, double Y) a, (double X, double Y) b)
        {
            const double tolerance = 1e-9;
            double dx = b.X - a.X, dy = b.Y - a.Y, length2 = dx * dx + dy * dy;
            double along = (p.X - a.X) * dx + (p.Y - a.Y) * dy, across = (p.X - a.X) * dy - (p.Y - a.Y) * dx;
            return along > tolerance * length2 && along < (1 - tolerance) * length2 && Math.Abs(across) <= tolerance * length2;
        }

        /// <summary>The parts of the horizontal line at y where one layer borders on another, without those on an outline.</summary>
        public List<((double X, double Y) A, (double X, double Y) B)> LayerLines(double y)
        {
            var crossings = new SortedSet<double>();
            var onOutline = new HashSet<(double, double)>();
            foreach (var c in Outlines)
            {
                for (int i = 0; i < c.Length; i++)
                {
                    var a = c[i];
                    var b = c[(i + 1) % c.Length];
                    if (a.Y == y) crossings.Add(a.X);
                    if (a.Y == y && b.Y == y) onOutline.Add((Math.Min(a.X, b.X), Math.Max(a.X, b.X)));
                    if (Crosses(a, b, y)) crossings.Add(CrossingX(a, b, y));
                }
            }
            return crossings.Zip(crossings.Skip(1))
                .Where(p => !onOutline.Contains(p) && At(((p.First + p.Second) / 2, y)) is >= 0 and var m && m <= layers.Length)
                .Select(p => ((p.First, y), (p.Second, y))).ToList();
        }

        public static bool Crosses((double X, double Y) a, (double X, double Y) b, double y) => (a.Y - y) * (b.Y - y) < 0;

        public static double CrossingX((double X, double Y) a, (double X, double Y) b, double y)
        {
            if (a.Y > b.Y) (a, b) = (b, a); // an edge shared by two outlines gives the same point for both, to the last digit
            return a.X + (b.X - a.X) * (y - a.Y) / (b.Y - a.Y);
        }
    }
}
