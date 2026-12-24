using System;
using System.Collections.Generic;

namespace FEMaster.Core
{
    // A second, equal wheel beside the one on the axis.
    public partial class Model
    {
        /// <summary>
        /// Distance between the centers of two equal wheels, 0 = one wheel. Axisymmetric problems only.
        /// The results are then those in the vertical plane through both centers, with x measured from the first wheel.
        /// </summary>
        public double WheelSpacing { get; set; }

        public bool HasTwoWheels => ProblemType == ProblemTypes.Axisymmetric && WheelSpacing > 0;

        // The problem is linear and the layers are level, so the second wheel makes the same field around its own center.
        // In the plane of both centers the radial and hoop directions of the two wheels coincide, so the components just add up.
        private TimeStep AddSecondWheel(TimeStep single, ElementFinder find)
        {
            var parts = new double[8][]; // stress and strain components of one wheel at the element corners
            for (int c = 0; c < 8; c++)
            {
                double[] from = c < 4 ? single.CornerStresses : single.CornerStrains;
                int component = c % 4;
                parts[c] = AverageAtNodes(k => from[k * 4 + component]);
            }

            var u = (double[])single.Deformations.Clone();
            // where layers slide, each copy of a node moves with the elements of its own layer
            var materialOf = new int?[u.Length / 2];
            for (int i = 0; single.Split != null && i < ElementsNo * 3; i++) materialOf[single.Split.Corners[i]] = MaterialOf(i / 3);
            for (int i = 0; i < materialOf.Length; i++)
            {
                var node = Nodes[single.Split?.OriginOf(i) ?? i];
                double offset = node.X - WheelSpacing;
                var (element, weights) = find.At(Math.Abs(offset), node.Y, materialOf[i]);
                for (int k = 0; k < 3; k++)
                {
                    int n = single.Split?.Corners[element * 3 + k] ?? CornerNode(element * 3 + k);
                    u[i * 2] += Math.Sign(offset) * weights[k] * single.Deformations[n * 2];
                    u[i * 2 + 1] += weights[k] * single.Deformations[n * 2 + 1];
                }
            }

            var strains = (double[])single.CornerStrains.Clone();
            var stresses = (double[])single.CornerStresses.Clone();
            for (int i = 0; i < strains.Length / 4; i++)
            {
                var e = Elements[i / 3];
                Node p = Nodes[CornerNode(i)], a = Nodes[e.Node1 - 1], b = Nodes[e.Node2 - 1], c = Nodes[e.Node3 - 1];
                // Constant strain belongs to the middle of the element, a linear one to the corner.
                double own = QuadraticElements ? 1 : 0;
                double offset = own * p.X + (1 - own) * (a.X + b.X + c.X) / 3 - WheelSpacing;
                double y = own * p.Y + (1 - own) * (a.Y + b.Y + c.Y) / 3;
                var (element, weights) = find.At(Math.Abs(offset), y, MaterialOf(i / 3));
                for (int j = 0; j < 4; j++)
                {
                    double sign = j == 2 ? Math.Sign(offset) : 1; // shear turns with the radial direction
                    for (int k = 0; k < 3; k++)
                    {
                        stresses[i * 4 + j] += sign * weights[k] * parts[j][element * 3 + k];
                        strains[i * 4 + j] += sign * weights[k] * parts[j + 4][element * 3 + k];
                    }
                }
            }

            // the reactions of a ring have no meaning in this plane
            return new TimeStep(single.Time, single.IsLoaded, u, new double[NodesNo * 2], strains, stresses, single.Temperatures) { Split = single.Split };
        }

        /// <summary>Finds the element at a point, with the help of a grid of cells.</summary>
        private sealed class ElementFinder
        {
            private readonly Model model;
            private readonly int cells;
            private readonly double x0, y0, width, height;
            private readonly List<int>[] grid;

            public ElementFinder(Model model)
            {
                this.model = model;
                double x1 = double.MinValue, y1 = double.MinValue;
                x0 = y0 = double.MaxValue;
                foreach (var n in model.Nodes)
                {
                    x0 = Math.Min(x0, n.X); x1 = Math.Max(x1, n.X);
                    y0 = Math.Min(y0, n.Y); y1 = Math.Max(y1, n.Y);
                }
                cells = (int)Math.Sqrt(model.ElementsNo) + 1;
                width = (x1 - x0) / cells;
                height = (y1 - y0) / cells;
                grid = new List<int>[cells * cells];
                for (int i = 0; i < model.ElementsNo; i++)
                {
                    var e = model.Elements[i];
                    Node a = model.Nodes[e.Node1 - 1], b = model.Nodes[e.Node2 - 1], c = model.Nodes[e.Node3 - 1];
                    int right = Column(Math.Max(a.X, Math.Max(b.X, c.X))), top = Row(Math.Max(a.Y, Math.Max(b.Y, c.Y)));
                    for (int x = Column(Math.Min(a.X, Math.Min(b.X, c.X))); x <= right; x++)
                        for (int y = Row(Math.Min(a.Y, Math.Min(b.Y, c.Y))); y <= top; y++)
                            (grid[y * cells + x] ??= new List<int>()).Add(i);
                }
            }

            private int Column(double x) => Math.Clamp((int)((x - x0) / width), 0, cells - 1);

            private int Row(double y) => Math.Clamp((int)((y - y0) / height), 0, cells - 1);

            /// <summary>The element at a point and the area coordinates of the point; only in the given layer, if any.</summary>
            public (int Element, double[] Weights) At(double x, double y, int? layer)
            {
                int found = -1;
                double best = -1e-6;
                var weights = new double[3];
                var p = new Node(0, x, y);
                foreach (int i in grid[Row(y) * cells + Column(x)] ?? new List<int>())
                {
                    var e = model.Elements[i];
                    if (layer != null && model.MaterialOf(i) != layer) continue;
                    Node a = model.Nodes[e.Node1 - 1], b = model.Nodes[e.Node2 - 1], c = model.Nodes[e.Node3 - 1];
                    double det = CsTriangle.SignedDoubleArea(a, b, c);
                    double wa = CsTriangle.SignedDoubleArea(p, b, c) / det, wb = CsTriangle.SignedDoubleArea(a, p, c) / det, wc = 1 - wa - wb;
                    double inside = Math.Min(wa, Math.Min(wb, wc));
                    if (inside < best) continue;
                    best = inside;
                    found = i;
                    (weights[0], weights[1], weights[2]) = (wa, wb, wc);
                }
                return found >= 0 ? (found, weights) : throw new InvalidOperationException(
                    "A second wheel needs level layers without holes, from the axis to beyond the second wheel.");
            }
        }
    }
}
