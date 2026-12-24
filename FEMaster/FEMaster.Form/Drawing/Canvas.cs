using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;

namespace FEMaster.Form.Drawing
{
    /// <summary>Collects what is to be drawn, and draws it from the lowest level to the highest.</summary>
    public sealed class Canvas
    {
        private readonly List<(int Level, Action<Graphics> Draw)> layers = new List<(int, Action<Graphics>)>();

        public Func<(double X, double Y), PointF> WorldToScreen { get; init; }

        /// <summary>Changes with the size and the position of the view.</summary>
        public int ViewKey { get; init; }

        public Size ViewSize { get; init; }

        /// <summary>Size of symbols and text: 1 at 100% display scaling, 2 at 200%.</summary>
        public float UiScale { get; init; } = 1;

        public void Add(int level, Action<Graphics> draw) => layers.Add((level, draw));

        public void Present(Graphics graphics)
        {
            foreach (var layer in layers.OrderBy(l => l.Level)) layer.Draw(graphics);
        }
    }
}
