using System.Drawing;
using System.Windows.Forms;

namespace FEMaster.Form.Drawing
{
    /// <summary>A part of the <see cref="Scene"/>: it draws itself and may follow the mouse.</summary>
    public abstract class Drawable
    {
        internal Scene Scene { get; set; }

        public abstract void Draw(Canvas canvas);

        public virtual void OnMouseMove(MouseEventArgs args) { }

        public virtual void OnMouseLeave() { }

        public virtual void OnMouseButtonDown(MouseEventArgs args) { }

        public virtual void OnMouseButtonUp(MouseEventArgs args) { }

        protected void Invalidate() => Scene?.Invalidate();

        protected void Invalidate(Rectangle rectangle) => Scene?.Invalidate(rectangle);
    }
}
