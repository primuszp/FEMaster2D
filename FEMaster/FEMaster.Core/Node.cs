using System;

namespace FEMaster.Core
{
    public class Node
    {
        public int NodeNo { get; }

        public double X { get; }

        public double Y { get; }

        public Node(int nn, double nx, double ny)
        {
            NodeNo = nn;

            X = nx;
            Y = ny;
        }

        /// <summary>True if the node lies on the segment from a to b.</summary>
        internal bool IsBetween(Node a, Node b)
        {
            double dx = b.X - a.X, dy = b.Y - a.Y, length2 = dx * dx + dy * dy;
            double along = (X - a.X) * dx + (Y - a.Y) * dy;
            double across = (X - a.X) * dy - (Y - a.Y) * dx;
            return along >= -1e-6 * length2 && along <= (1 + 1e-6) * length2 && Math.Abs(across) <= 1e-6 * length2;
        }
    }
}
