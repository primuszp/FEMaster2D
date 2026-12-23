namespace FEMaster.Core
{
    public class Support
    {
        public int SupportNo { get; }
        public int NodeNo { get; }
        public int RestraintX { get; } // 1 or 0
        public int RestraintY { get; }

        public Support(int sp, int nn, int restraintX, int restraintY)
        {
            SupportNo = sp;
            NodeNo = nn;
            RestraintX = restraintX;
            RestraintY = restraintY;
        }
    }
}