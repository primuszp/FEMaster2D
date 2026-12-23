using System;
using System.Drawing;

namespace FEMaster.Form.Drawing
{
    /// <summary>
    /// The blue - cyan - green - yellow - red color scale of the results.
    /// </summary>
    public static class ColorMap
    {
        /// <summary>Opaque ARGB colors from the smallest value to the largest.</summary>
        public static readonly int[] Scale = Build(251, Color.Blue, Color.Cyan, Color.LightGreen, Color.Yellow, Color.Red);

        private static int[] Build(int count, params Color[] stops)
        {
            var scale = new int[count];
            for (int i = 0; i < count; i++)
            {
                double position = (double)i / (count - 1) * (stops.Length - 1);
                int k = Math.Min((int)position, stops.Length - 2);
                double t = position - k;
                int Mix(int a, int b) => (int)Math.Round(a + (b - a) * t);
                scale[i] = Color.FromArgb(Mix(stops[k].R, stops[k + 1].R), Mix(stops[k].G, stops[k + 1].G), Mix(stops[k].B, stops[k + 1].B)).ToArgb();
            }
            return scale;
        }
    }
}
