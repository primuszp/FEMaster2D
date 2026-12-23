using System;

namespace FEMaster.Core
{
    /// <summary>
    /// Direct solver for sparse symmetric positive definite systems (up-looking Cholesky, A = L*L^T).
    /// </summary>
    internal sealed class SparseCholesky
    {
        private readonly int[] lp, li;
        private readonly double[] lx;

        private SparseCholesky(int[] lp, int[] li, double[] lx)
        {
            this.lp = lp;
            this.li = li;
            this.lx = lx;
        }

        /// <summary>
        /// Factors A, given as (row, col, value) triplets of its upper triangle (row &lt;= col);
        /// repeated entries are summed. Returns null if A is singular.
        /// </summary>
        public static SparseCholesky Factor(int n, int[] rows, int[] cols, double[] values, int count)
        {
            // Compress the triplets by column.
            var ap = new int[n + 1];
            for (int p = 0; p < count; p++) ap[cols[p] + 1]++;
            for (int k = 0; k < n; k++) ap[k + 1] += ap[k];
            var ai = new int[count];
            var ax = new double[count];
            var next = new int[n];
            Array.Copy(ap, next, n);
            for (int p = 0; p < count; p++)
            {
                int q = next[cols[p]]++;
                ai[q] = rows[p];
                ax[q] = values[p];
            }

            int[] parent = EliminationTree(n, ap, ai);

            // Symbolic pass: count the entries of each column of L.
            var mark = new int[n];
            var stack = new int[n];
            var lp = new int[n + 1];
            Array.Fill(mark, -1);
            for (int k = 0; k < n; k++)
            {
                lp[k + 1]++;
                for (int top = RowPattern(k, n, ap, ai, parent, mark, stack); top < n; top++)
                    lp[stack[top] + 1]++;
            }
            for (int k = 0; k < n; k++) lp[k + 1] = checked(lp[k + 1] + lp[k]);

            // Numeric pass, one row of L at a time.
            var li = new int[lp[n]];
            var lx = new double[lp[n]];
            var x = new double[n];
            Array.Copy(lp, next, n);
            Array.Fill(mark, -1);
            for (int k = 0; k < n; k++)
            {
                int top = RowPattern(k, n, ap, ai, parent, mark, stack);
                for (int p = ap[k]; p < ap[k + 1]; p++) x[ai[p]] += ax[p];

                double diagonal = x[k], d = diagonal;
                x[k] = 0;
                for (; top < n; top++)
                {
                    int j = stack[top];
                    double lkj = x[j] / lx[lp[j]];
                    x[j] = 0;

                    int end = next[j];
                    for (int p = lp[j] + 1; p < end; p++) x[li[p]] -= lx[p] * lkj;

                    d -= lkj * lkj;
                    li[end] = k;
                    lx[end] = lkj;
                    next[j] = end + 1;
                }

                // A vanishing pivot means a rigid-body motion or mechanism; also rejects NaN.
                if (!(d > 1e-12 * diagonal)) return null;

                li[next[k]] = k;
                lx[next[k]++] = Math.Sqrt(d);
            }

            return new SparseCholesky(lp, li, lx);
        }

        /// <summary>Solves A*x = b.</summary>
        public double[] Solve(double[] b)
        {
            // L*y = b, then L^T*x = y
            int n = b.Length;
            var y = (double[])b.Clone();
            for (int j = 0; j < n; j++)
            {
                double yj = y[j] /= lx[lp[j]];
                for (int p = lp[j] + 1; p < lp[j + 1]; p++) y[li[p]] -= lx[p] * yj;
            }
            for (int j = n - 1; j >= 0; j--)
            {
                double s = y[j];
                for (int p = lp[j] + 1; p < lp[j + 1]; p++) s -= lx[p] * y[li[p]];
                y[j] = s / lx[lp[j]];
            }
            return y;
        }

        private static int[] EliminationTree(int n, int[] ap, int[] ai)
        {
            var parent = new int[n];
            var ancestor = new int[n];
            for (int k = 0; k < n; k++)
            {
                parent[k] = ancestor[k] = -1;
                for (int p = ap[k]; p < ap[k + 1]; p++)
                {
                    for (int i = ai[p]; i != -1 && i < k;)
                    {
                        int up = ancestor[i];
                        ancestor[i] = k;
                        if (up == -1) parent[i] = k;
                        i = up;
                    }
                }
            }
            return parent;
        }

        // Leaves the column indices of row k of L in stack[top..n-1], in topological order.
        private static int RowPattern(int k, int n, int[] ap, int[] ai, int[] parent, int[] mark, int[] stack)
        {
            int top = n;
            mark[k] = k;
            for (int p = ap[k]; p < ap[k + 1]; p++)
            {
                int length = 0;
                for (int i = ai[p]; mark[i] != k; i = parent[i])
                {
                    stack[length++] = i;
                    mark[i] = k;
                }
                while (length > 0) stack[--top] = stack[--length];
            }
            return top;
        }
    }
}
