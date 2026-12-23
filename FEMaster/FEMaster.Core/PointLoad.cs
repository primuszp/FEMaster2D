namespace FEMaster.Core
{
    public class PointLoad
    {
        public int LoadNo { get; }
        public int NodeNo { get; }

        public double Fx { get; }
        public double Fy { get; }

        public PointLoad(int ln, int nn, double fx, double fy)
        {
            LoadNo = ln;
            NodeNo = nn;
            Fx = fx; Fy = fy;
        }
    }
}