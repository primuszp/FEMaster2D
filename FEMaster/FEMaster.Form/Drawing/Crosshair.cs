using System.Drawing;
using System.Windows.Forms;
using FEMaster.Form.Contracts;

namespace FEMaster.Form.Drawing
{
    public class Crosshair : Drawable, IMouseListener
    {
        #region Members

        private Rectangle bounds;
        private float scale = 1;

        #endregion

        #region Properties

        public int X { get; private set; }

        public int Y { get; private set; }

        #endregion

        public override void Draw(Canvas canvas)
        {
            canvas.GraphicsPipeline(TargetSpace.ScreenSpaceOverlay, 0, context =>
            {
                scale = canvas.UiScale;
                int arm = (int)(40 * scale), box = (int)(4 * scale);
                context.DrawLine(Pens.White, new Point(X, Y - arm), new Point(X, Y + arm)); // vertical line
                context.DrawLine(Pens.White, new Point(X - arm, Y), new Point(X + arm, Y)); // horizontal line
                context.DrawRectangle(Pens.White, X - box, Y - box, 2 * box, 2 * box);
            });
        }

        #region Interface IMouseListener

        public void OnMouseMove(MouseEventArgs args)
        {
            var previous = bounds;
            X = args.X;
            Y = args.Y;
            int reach = (int)(48 * scale);
            bounds = new Rectangle(X - reach, Y - reach, 2 * reach, 2 * reach);
            if (previous.Width > 0 && previous.Height > 0)
                Invalidate(Rectangle.Union(previous, bounds));
            else
                Invalidate(bounds);
        }

        public void OnMouseWheel(MouseEventArgs args)
        { }

        public void OnMouseButtonUp(MouseEventArgs args)
        { }

        public void OnMouseButtonDown(MouseEventArgs args)
        { }

        #endregion
    }
}
