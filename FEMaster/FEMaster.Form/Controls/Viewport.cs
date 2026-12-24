using System;
using System.Drawing;
using System.Windows.Forms;

namespace FEMaster.Form.Controls
{
    /// <summary>The drawing area: zooms with the wheel, moves with the right button.</summary>
    public sealed partial class Viewport : UserControl
    {
        private Point mouse;
        private double fitted = 1;

        /// <summary>Pixels for each unit of the model.</summary>
        public double Zoom { get; set; } = 1;

        /// <summary>Pixels from the origin of the model to the center of the view, which stays when the size changes.</summary>
        public double TranslateX { get; set; }
        public double TranslateY { get; set; }

        public Viewport()
        {
            InitializeComponent();
            BackColor = Theme.Canvas;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            mouse = e.Location;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (e.Button == MouseButtons.Right)
            {
                TranslateX += mouse.X - e.X;
                TranslateY += mouse.Y - e.Y;
                Invalidate();
            }
            mouse = e.Location;
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if (e.Delta != 0) ZoomAt(e.Location, e.Delta > 0 ? 1.1 : 0.9);
        }

        /// <summary>Puts a point of the model in the center. The wheel zooms from here, whatever the size of the model.</summary>
        public void Show(double x, double y, double zoom)
        {
            Zoom = fitted = zoom;
            TranslateX = x * zoom;
            TranslateY = -y * zoom;
            Invalidate();
        }

        /// <summary>Zooms while the point of the model under the mouse stays in its place.</summary>
        public void ZoomAt(Point location, double factor)
        {
            double zoom = Zoom * factor;
            if (zoom < fitted * 1e-5 || zoom > fitted * 1e5) return;

            var (x, y) = ScreenToWorld(location);
            Zoom = zoom;
            TranslateX = x * zoom + Width / 2.0 - location.X;
            TranslateY = Height / 2.0 - y * zoom - location.Y;
            Invalidate();
        }

        public PointF WorldToScreen((double X, double Y) point)
            => new PointF((float)(Width / 2.0 + point.X * Zoom - TranslateX), (float)(Height / 2.0 - point.Y * Zoom - TranslateY));

        public (double X, double Y) ScreenToWorld(PointF point)
            => ((point.X - Width / 2.0 + TranslateX) / Zoom, (Height / 2.0 - point.Y - TranslateY) / Zoom);
    }
}
