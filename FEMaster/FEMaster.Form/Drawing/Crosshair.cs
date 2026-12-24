using System.Drawing;
using System.Windows.Forms;

namespace FEMaster.Form.Drawing
{
    /// <summary>The mouse pointer in the drawing.</summary>
    public sealed class Crosshair : Drawable
    {
        private Point position;
        private Rectangle bounds;
        private float scale = 1;

        public override void Draw(Canvas canvas)
        {
            canvas.Add(3, g =>
            {
                scale = canvas.UiScale;
                int arm = (int)(40 * scale), box = (int)(4 * scale);
                var (x, y) = (position.X, position.Y);
                g.DrawLine(Pens.White, x, y - arm, x, y + arm);
                g.DrawLine(Pens.White, x - arm, y, x + arm, y);
                g.DrawRectangle(Pens.White, x - box, y - box, 2 * box, 2 * box);
            });
        }

        public override void OnMouseMove(MouseEventArgs args)
        {
            var previous = bounds;
            position = args.Location;
            int reach = (int)(48 * scale);
            bounds = new Rectangle(position.X - reach, position.Y - reach, 2 * reach, 2 * reach);
            Invalidate(previous.IsEmpty ? bounds : Rectangle.Union(previous, bounds));
        }
    }
}
