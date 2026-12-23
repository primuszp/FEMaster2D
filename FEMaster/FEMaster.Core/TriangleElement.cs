namespace FEMaster.Core
{
    public class TriangleElement
    {
        public int ElementNo { get; }

        public int Node1 { get; }

        public int Node2 { get; }

        public int Node3 { get; }

        public TriangleElement(int n, int node1, int node2, int node3)
        {
            ElementNo = n;
            Node1 = node1;
            Node2 = node2;
            Node3 = node3;
        }
    }
}
