using System;

namespace FEMaster.Core
{
    /// <summary>
    /// Orders the nodes so that the factor of the stiffness matrix stays sparse: the mesh is cut in two
    /// at the median coordinate, and the nodes along the cut are eliminated last.
    /// </summary>
    internal static class NestedDissection
    {
        public static int[] Order(Node[] nodes, int[] connectivity, int perElement)
        {
            int n = nodes.Length;

            // elements around each node
            var start = new int[n + 1];
            foreach (int node in connectivity) start[node + 1]++;
            for (int i = 0; i < n; i++) start[i + 1] += start[i];
            var around = new int[start[n]];
            var fill = (int[])start.Clone();
            for (int i = 0; i < connectivity.Length; i++) around[fill[connectivity[i]]++] = i / perElement;

            var order = new int[n];
            for (int i = 0; i < n; i++) order[i] = i;
            var keys = new double[n];
            var side = new int[n];
            var separator = new int[n];
            int stamp = 0;

            Split(0, n);
            return order;

            void Split(int lo, int hi)
            {
                if (hi - lo <= 8) return;

                double xMin = double.MaxValue, xMax = double.MinValue, yMin = double.MaxValue, yMax = double.MinValue;
                for (int i = lo; i < hi; i++)
                {
                    var p = nodes[order[i]];
                    xMin = Math.Min(xMin, p.X); xMax = Math.Max(xMax, p.X);
                    yMin = Math.Min(yMin, p.Y); yMax = Math.Max(yMax, p.Y);
                }
                bool alongX = xMax - xMin >= yMax - yMin;
                for (int i = lo; i < hi; i++) keys[i] = alongX ? nodes[order[i]].X : nodes[order[i]].Y;
                Array.Sort(keys, order, lo, hi - lo);

                int mid = (lo + hi) / 2;
                stamp++;
                for (int i = mid; i < hi; i++) side[order[i]] = stamp;

                int left = lo, cut = 0;
                for (int i = lo; i < mid; i++)
                {
                    if (TouchesOtherSide(order[i])) separator[cut++] = order[i];
                    else order[left++] = order[i];
                }
                Array.Copy(order, mid, order, left, hi - mid);
                Array.Copy(separator, 0, order, hi - cut, cut);

                Split(lo, left);
                Split(left, hi - cut);
            }

            bool TouchesOtherSide(int node)
            {
                for (int k = start[node]; k < start[node + 1]; k++)
                {
                    int first = around[k] * perElement;
                    for (int i = first; i < first + perElement; i++)
                        if (side[connectivity[i]] == stamp) return true;
                }
                return false;
            }
        }
    }
}
