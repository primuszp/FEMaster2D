using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace FEMaster.Core
{
    /// <summary>
    /// Direct solver for systems that are the sum of small dense matrices of parts, such as elements (multifrontal L*U).
    /// Where the entries are is found once; the matrices can then change, and need not be symmetric.
    /// Unknowns that are eliminated together form a front, a small dense matrix, which is fast to work with.
    /// </summary>
    internal sealed class SparseSolver
    {
        private sealed class Front
        {
            public int First, Pivots; // the unknowns eliminated here
            public int[] Rows; // all unknowns in it: those, then the ones above in the tree
            public int Start; // of its values: Pivots rows of full length, then the pivot columns of the other rows
            public int[] InParent; // where the rows that are left are in the parent
            public readonly List<Front> Children = new List<Front>();
            public double Work; // with everything below it
        }

        private const double ParallelWork = 2e5; // less is not worth another thread

        private readonly int n, size;
        private readonly int[] unknowns; // in the order of elimination
        private readonly int[][] places; // of each entry of each part among the values, or -1
        private readonly List<Front> fronts = new List<Front>(); // children first
        private readonly List<Front> roots = new List<Front>();

        /// <param name="order">The unknowns in a good order of elimination.</param>
        /// <param name="parts">The unknown of each row of each part; those that are not in the order are left out.</param>
        public SparseSolver(int[] order, IReadOnlyList<int[]> parts)
        {
            n = order.Length;
            var position = new int[parts.SelectMany(p => p).Concat(order).DefaultIfEmpty(-1).Max() + 1];
            Array.Fill(position, -1);
            for (int i = 0; i < n; i++) position[order[i]] = i;
            var keys = Entries(parts, position);
            var parent = Tree(keys, out _, out _);

            // numbered so that every branch of the tree is in one piece
            unknowns = new int[n];
            var children = new List<int>[n];
            var stack = new Stack<(int Node, bool Done)>();
            for (int k = 0; k < n; k++) if (parent[k] >= 0) (children[parent[k]] ??= new List<int>()).Add(k);
            for (int k = 0, next = 0; k < n; k++)
            {
                if (parent[k] >= 0) continue;
                stack.Push((k, false));
                while (stack.TryPop(out var top))
                {
                    if (top.Done || children[top.Node] == null) { unknowns[next++] = order[top.Node]; continue; }
                    stack.Push((top.Node, true));
                    for (int i = children[top.Node].Count - 1; i >= 0; i--) stack.Push((children[top.Node][i], false));
                }
            }
            for (int i = 0; i < n; i++) position[unknowns[i]] = i;
            keys = Entries(parts, position);
            parent = Tree(keys, out int[] lp, out int[] li);

            FindFronts(parent, lp, li);
            var frontOf = new Front[n];
            foreach (var f in fronts)
            {
                f.Start = size;
                size = checked(size + f.Pivots * (2 * f.Rows.Length - f.Pivots));
                for (int i = 0; i < f.Pivots; i++) frontOf[f.First + i] = f;
            }
            foreach (var f in fronts)
            {
                double all = f.Rows.Length, left = all - f.Pivots;
                f.Work += (all * all * all - left * left * left) / 3;
                if (left == 0) { roots.Add(f); continue; }
                var above = frontOf[f.Rows[f.Pivots]];
                above.Children.Add(f);
                above.Work += f.Work;
                f.InParent = f.Rows.Skip(f.Pivots).Select(r => Array.BinarySearch(above.Rows, r)).ToArray();
            }

            places = new int[parts.Count][];
            Parallel.For(0, parts.Count, p =>
            {
                int[] own = parts[p].Select(i => position[i]).ToArray();
                var found = places[p] = new int[own.Length * own.Length];
                for (int r = 0; r < own.Length; r++)
                    for (int c = 0; c < own.Length; c++)
                    {
                        if (own[r] < 0 || own[c] < 0) { found[r * own.Length + c] = -1; continue; }
                        int row = own[r], col = own[c];
                        var f = frontOf[Math.Min(row, col)];
                        int i = Array.BinarySearch(f.Rows, row), j = Array.BinarySearch(f.Rows, col);
                        found[r * own.Length + c] = f.Start + (i < f.Pivots ? i * f.Rows.Length + j : f.Pivots * f.Rows.Length + (i - f.Pivots) * f.Pivots + j);
                    }
            });
        }

        // Entries above the diagonal, by column and then row, each once.
        private long[] Entries(IReadOnlyList<int[]> parts, int[] position)
        {
            var keys = new List<long>();
            foreach (int[] part in parts)
                foreach (int a in part)
                    foreach (int b in part)
                    {
                        int row = position[a], col = position[b];
                        if (row >= 0 && row < col) keys.Add((long)col * n + row);
                    }
            var sorted = keys.ToArray();
            Array.Sort(sorted);
            int count = 0;
            for (int i = 0; i < sorted.Length; i++) if (i == 0 || sorted[i] != sorted[i - 1]) sorted[count++] = sorted[i];
            Array.Resize(ref sorted, count);
            return sorted;
        }

        // The elimination tree, and the rows below the diagonal in each column of L.
        private int[] Tree(long[] keys, out int[] lp, out int[] li)
        {
            int[] parent = new int[n], ancestor = new int[n], mark = new int[n];
            lp = new int[n + 1];
            var rows = new List<(int Row, int Column)>();
            for (int k = 0, from = 0; k < n; k++)
            {
                parent[k] = ancestor[k] = -1;
                mark[k] = k;
                int to = from;
                for (; to < keys.Length && keys[to] / n == k; to++)
                    for (int i = (int)(keys[to] % n); i != -1 && i < k;)
                    {
                        int up = ancestor[i];
                        ancestor[i] = k;
                        if (up == -1) parent[i] = k;
                        i = up;
                    }
                for (; from < to; from++)
                    for (int i = (int)(keys[from] % n); mark[i] != k; i = parent[i])
                    {
                        mark[i] = k;
                        rows.Add((k, i));
                        lp[i + 1]++;
                    }
            }
            for (int k = 0; k < n; k++) lp[k + 1] = checked(lp[k + 1] + lp[k]);
            li = new int[lp[n]];
            var next = (int[])lp.Clone();
            foreach (var (row, column) in rows) li[next[column]++] = row;
            return parent;
        }

        // Columns with the same rows below them go together; also those with nearly the same, as larger fronts are faster.
        private void FindFronts(int[] parent, int[] lp, int[] li)
        {
            var found = new List<(int First, int End, double Zeros)>();
            int Below(int column) => lp[column + 1] - lp[column];
            for (int first = 0, end; first < n; first = end)
            {
                for (end = first + 1; end < n && parent[end - 1] == end && Below(end - 1) == Below(end) + 1; end++) { }
                var now = (First: first, End: end, Zeros: 0.0);
                while (found.Count > 0 && found[^1].End == now.First && parent[now.First - 1] >= now.First && parent[now.First - 1] < now.End)
                {
                    var child = found[^1];
                    double pivots = child.End - child.First, all = now.End - now.First + Below(now.End - 1), together = pivots + all;
                    double zeros = child.Zeros + now.Zeros + pivots * (all - Below(child.End - 1));
                    double entries = (now.End - child.First) * (together - (now.End - child.First) / 2.0);
                    if (now.End - child.First > 8 && zeros > 0.15 * entries) break;
                    now = (child.First, now.End, zeros);
                    found.RemoveAt(found.Count - 1);
                }
                found.Add(now);
            }
            foreach (var (first, end, _) in found)
                fronts.Add(new Front { First = first, Pivots = end - first, Rows = Enumerable.Range(first, end - first).Concat(li.AsSpan(lp[end - 1], Below(end - 1)).ToArray()).ToArray() });
        }

        /// <param name="matrices">One for each part.</param>
        /// <param name="scale">What each of them is multiplied by; null = 1.</param>
        /// <param name="symmetric">All matrices are symmetric, and their sum must be positive definite.</param>
        /// <returns>Solves A*x = b; x is 0 for the unknowns that are left out. Null if A is singular; rows are not exchanged, so check a solution that is not symmetric.</returns>
        public Func<double[], double[]> Factor(IReadOnlyList<double[]> matrices, double[] scale, bool symmetric)
        {
            var values = new double[size];
            for (int p = 0; p < places.Length; p++)
            {
                int[] own = places[p];
                double[] matrix = matrices[p];
                double by = scale?[p] ?? 1;
                for (int i = 0; i < own.Length; i++) if (own[i] >= 0) values[own[i]] += by * matrix[i];
            }
            bool failed = false;
            Each(roots, f => Eliminate(f));
            return failed ? null : b => Solve(values, b, symmetric);

            void Each(List<Front> some, Action<Front> run)
            {
                if (some.Count > 1 && some.Count(f => f.Work > ParallelWork) > 1) Parallel.ForEach(some, run);
                else foreach (var f in some) run(f);
            }

            // The matrix that is left for the rows above, and where it starts.
            double[] Eliminate(Front f)
            {
                var left = new double[f.Children.Count][];
                Each(f.Children, child => left[f.Children.IndexOf(child)] = Eliminate(child));
                if (Volatile.Read(ref failed)) return null;

                int all = f.Rows.Length, pivots = f.Pivots, rest = all - pivots;
                var a = new double[all * all];
                Array.Copy(values, f.Start, a, 0, pivots * all);
                for (int i = 0; i < rest && !symmetric; i++) Array.Copy(values, f.Start + pivots * all + i * pivots, a, (pivots + i) * all, pivots);
                for (int c = 0; c < left.Length; c++)
                {
                    int[] to = f.Children[c].InParent;
                    double[] from = left[c];
                    int skip = f.Children[c].Pivots, wide = to.Length + skip;
                    for (int i = 0; i < to.Length; i++)
                    {
                        int row = to[i] * all, own = (skip + i) * wide + skip;
                        for (int j = symmetric ? i : 0; j < to.Length; j++) a[row + to[j]] += from[own + j];
                    }
                }

                for (int i = 0; i < pivots; i++)
                {
                    double diagonal = values[f.Start + i * all + i];
                    Reduce(a, all, i, i, symmetric);
                    double d = a[i * all + i];
                    // a vanishing pivot means a rigid-body motion or mechanism; also rejects NaN
                    if (!((symmetric ? d : Math.Abs(d)) > 1e-12 * Math.Abs(diagonal)))
                    {
                        Volatile.Write(ref failed, true);
                        return null;
                    }
                }
                if ((double)rest * rest * pivots > ParallelWork) Parallel.For(pivots, all, i => Reduce(a, all, i, pivots, symmetric));
                else for (int i = pivots; i < all; i++) Reduce(a, all, i, pivots, symmetric);

                Array.Copy(a, 0, values, f.Start, pivots * all);
                for (int i = 0; i < rest && !symmetric; i++) Array.Copy(a, (pivots + i) * all, values, f.Start + pivots * all + i * pivots, pivots);
                return a;
            }
        }

        // Takes the first rows off row i, two at a time, and leaves the factors in it. If it is symmetric, only what is right of the diagonal is used.
        private static void Reduce(double[] a, int all, int i, int rows, bool symmetric)
        {
            var row = a.AsSpan(i * all, all);
            for (int k = 0; k < rows; k += 2)
            {
                var one = a.AsSpan(k * all, all);
                double l = (symmetric ? one[i] : row[k]) / one[k];
                if (!symmetric) row[k] = l;
                if (k + 1 == rows)
                {
                    int from = symmetric ? i : k + 1;
                    Subtract(row.Slice(from), one.Slice(from), l, one.Slice(from), 0);
                    return;
                }
                var two = a.AsSpan((k + 1) * all, all);
                double m = (symmetric ? two[i] : row[k + 1] - l * one[k + 1]) / two[k + 1];
                if (!symmetric) row[k + 1] = m;
                int start = symmetric ? i : k + 2;
                Subtract(row.Slice(start), one.Slice(start), l, two.Slice(start), m);
            }
        }

        private static void Subtract(Span<double> row, ReadOnlySpan<double> one, double l, ReadOnlySpan<double> two, double m)
        {
            var r = MemoryMarshal.Cast<double, Vector<double>>(row);
            var x = MemoryMarshal.Cast<double, Vector<double>>(one);
            var y = MemoryMarshal.Cast<double, Vector<double>>(two);
            var vl = new Vector<double>(l);
            var vm = new Vector<double>(m);
            for (int i = 0; i < r.Length && i < x.Length && i < y.Length; i++) r[i] -= vl * x[i] + vm * y[i];
            for (int i = r.Length * Vector<double>.Count; i < row.Length; i++) row[i] -= l * one[i] + m * two[i];
        }

        private static double Dot(ReadOnlySpan<double> a, ReadOnlySpan<double> b)
        {
            var x = MemoryMarshal.Cast<double, Vector<double>>(a);
            var y = MemoryMarshal.Cast<double, Vector<double>>(b);
            var sum = Vector<double>.Zero;
            for (int i = 0; i < x.Length && i < y.Length; i++) sum += x[i] * y[i];
            double all = Vector.Sum(sum);
            for (int i = x.Length * Vector<double>.Count; i < a.Length; i++) all += a[i] * b[i];
            return all;
        }

        private double[] Solve(double[] values, double[] right, bool symmetric)
        {
            var b = new double[n];
            for (int i = 0; i < n; i++) b[i] = right[unknowns[i]];
            var own = new double[fronts.Count == 0 ? 0 : fronts.Max(f => f.Rows.Length)];
            foreach (var f in fronts)
            {
                int all = f.Rows.Length, pivots = f.Pivots;
                var known = b.AsSpan(f.First, pivots);
                if (symmetric)
                {
                    // L is U turned over, divided by the pivots
                    Array.Clear(own, 0, all);
                    for (int i = 0; i < pivots; i++)
                    {
                        known[i] += own[i];
                        var row = values.AsSpan(f.Start + i * all + i, all - i);
                        Subtract(own.AsSpan(i, all - i), row, known[i] / row[0], row, 0);
                    }
                    for (int i = pivots; i < all; i++) b[f.Rows[i]] += own[i];
                    continue;
                }
                for (int i = 1; i < pivots; i++) known[i] -= Dot(values.AsSpan(f.Start + i * all, i), known.Slice(0, i));
                for (int i = pivots, at = f.Start + pivots * all; i < all; i++, at += pivots) b[f.Rows[i]] -= Dot(values.AsSpan(at, pivots), known);
            }
            for (int k = fronts.Count - 1; k >= 0; k--)
            {
                var f = fronts[k];
                int all = f.Rows.Length;
                for (int i = 0; i < all; i++) own[i] = b[f.Rows[i]];
                for (int i = f.Pivots - 1; i >= 0; i--)
                {
                    var row = values.AsSpan(f.Start + i * all, all);
                    own[i] = b[f.First + i] = (own[i] - Dot(row.Slice(i + 1), own.AsSpan(i + 1, all - i - 1))) / row[i];
                }
            }
            var x = new double[right.Length];
            for (int i = 0; i < n; i++) x[unknowns[i]] = b[i];
            return x;
        }
    }
}
