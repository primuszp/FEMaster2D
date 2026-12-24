using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;
using FEMaster.Form.Controls;

namespace FEMaster.Form.Drawing
{
    /// <summary>Connects a viewport with the things drawn in it.</summary>
    public sealed class Scene
    {
        private readonly Viewport viewport;
        private readonly List<Drawable> drawables = new List<Drawable>();

        public Scene(Viewport viewport)
        {
            this.viewport = viewport;
            viewport.Paint += OnPaint;
            viewport.Resize += (s, e) => Invalidate();
            viewport.MouseUp += (s, e) => drawables.ForEach(d => d.OnMouseButtonUp(e));
            viewport.MouseMove += (s, e) => drawables.ForEach(d => d.OnMouseMove(e));
            viewport.MouseLeave += (s, e) => drawables.ForEach(d => d.OnMouseLeave());
            viewport.MouseDown += (s, e) => drawables.ForEach(d => d.OnMouseButtonDown(e));

            // The crosshair replaces the pointer. A blank cursor, unlike Cursor.Hide, leaves dialogs their pointer.
            using (var blank = new Bitmap(32, 32)) viewport.Cursor = new Cursor(blank.GetHicon());
        }

        public void Attach(Drawable drawable)
        {
            drawable.Scene = this;
            drawables.Add(drawable);
        }

        public void Invalidate() => viewport.Invalidate();

        public void Invalidate(Rectangle rectangle) => viewport.Invalidate(rectangle);

        private void OnPaint(object sender, PaintEventArgs e)
        {
            var canvas = new Canvas
            {
                WorldToScreen = viewport.WorldToScreen,
                ViewSize = viewport.ClientSize,
                UiScale = viewport.DeviceDpi / 96f,
                ViewKey = HashCode.Combine(viewport.Width, viewport.Height, viewport.Zoom, viewport.TranslateX, viewport.TranslateY)
            };
            foreach (var drawable in drawables) drawable.Draw(canvas);
            canvas.Present(e.Graphics);
        }
    }
}
