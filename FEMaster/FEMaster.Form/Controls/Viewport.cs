using System;
using System.Drawing;
using System.Windows.Forms;

namespace FEMaster.Form.Controls
{
    /// <summary>The drawing area: zooms with the wheel, moves with the right button.</summary>
    public sealed partial class Viewport : UserControl
    {
        private Point mouse;

        /// <summary>Pixels for each unit of the model.</summary>
        public double Zoom { get; set; } = 1;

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
            double zoom = Zoom * (e.Delta > 0 ? 1.1 : 0.9);
            if (e.Delta == 0 || zoom < 0.0005 || zoom > 2000) return;

            // Keep the world point under the mouse stable while zooming.
            var (x, y) = ScreenToWorld(e.Location);
            Zoom = zoom;
            TranslateX = x * zoom - e.X;
            TranslateY = (Height - y) * zoom - e.Y;
            Invalidate();
        }

        public PointF WorldToScreen((double X, double Y) point)
            => new PointF((float)(point.X * Zoom - TranslateX), (float)((Height - point.Y) * Zoom - TranslateY));

        public (double X, double Y) ScreenToWorld(PointF point)
            => ((point.X + TranslateX) / Zoom, (Height * Zoom - point.Y - TranslateY) / Zoom);
    }
}
