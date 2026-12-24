using System;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;
using FEMaster.Core;

namespace FEMaster.Form
{
    /// <summary>Makes a time curve of pulses from a duration, from the speed of a wheel, or from a frequency.</summary>
    internal sealed class PulseDialog : System.Windows.Forms.Form
    {
        private enum Given { Time, Speed, Frequency }

        // Lengths in mm and times in s. 60 km/h = 16667 mm/s; the length is that of a wheel with a radius of 150 mm at the surface.
        private static readonly (string Name, PulseShape Shape, Given Given, double Value, double Speed, string At, string Sizes, double Period)[] Examples =
        {
            ("Wheel at 60 km/h (mm, s)", PulseShape.Haversine, Given.Speed, 300, 16667, "0", "1", 1),
            ("Truck with 3 axles at 60 km/h (mm, s)", PulseShape.Haversine, Given.Speed, 300, 16667, "0; 3600; 4900", "0.6; 1; 1", 2),
            ("Flow number test, AASHTO T 378 (s)", PulseShape.Haversine, Given.Time, 0.1, 0, "0", "1", 1),
            ("Stiffness test, EN 12697-26 annex C (s)", PulseShape.Haversine, Given.Time, 0.248, 0, "0", "1", 3),
            ("Falling weight deflectometer (s)", PulseShape.HalfSine, Given.Time, 0.03, 0, "0", "1", 0),
            ("Press: up, hold, down (s)", PulseShape.Trapezoid, Given.Time, 4, 0, "0", "1", 10),
            ("On and off, 10 times a second (s)", PulseShape.Block, Given.Time, 0.05, 0, "0", "1", 0.1)
        };

        private readonly ComboBox example, shape, given;
        private readonly TextBox value, speed, at, sizes, period;
        private readonly Label valueLabel, speedLabel, atLabel;
        private readonly Chart chart = new Chart { Dock = DockStyle.Fill };
        private bool isFilling;

        /// <summary>The curve without a name; null while an entry is wrong.</summary>
        public TimeCurve Curve { get; private set; }

        public PulseDialog()
        {
            Theme.Dialog(this);
            Text = "Pulses";
            ClientSize = new Size(LogicalToDeviceUnits(760), LogicalToDeviceUnits(430));
            MinimumSize = Size;
            Padding = new Padding(LogicalToDeviceUnits(12));

            var fields = ValueDialog.NewTable();
            example = Choice("Start from", Examples.Select(x => x.Name));
            example.Width = shapeWidth();
            shape = Choice("Shape", new[] { "Haversine (sin\u00b2)", "Half sine", "Triangle", "Trapezoid", "Block" });
            given = Choice("Length of a pulse from", new[] { "Its duration", "Length and speed of a load", "Frequency" });
            value = ValueDialog.AddField(fields, "Duration", 0);
            valueLabel = LabelBefore(value);
            speed = ValueDialog.AddField(fields, "Speed", 0);
            speedLabel = LabelBefore(speed);
            at = ValueDialog.AddField(fields, "Pulses start at", 0);
            atLabel = LabelBefore(at);
            sizes = ValueDialog.AddField(fields, "Sizes (1 = the full load)", 0);
            period = ValueDialog.AddField(fields, "Repeats after (0 = never)", 0);
            fields.Controls.Add(new Label()); // takes the rest of the height
            foreach (var box in new[] { value, speed, at, sizes, period })
            {
                box.Width = shapeWidth();
                box.TextChanged += (s, e) => Rebuild();
            }

            var all = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 3 };
            all.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            all.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            all.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            all.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            all.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            all.Controls.Add(fields, 0, 0);
            all.Controls.Add(chart, 1, 0);
            var help = new Label
            {
                AutoSize = true, ForeColor = Theme.Dim, Margin = new Padding(3, 8, 3, 0),
                Text = "Several pulses: a list such as 0; 3600; 4900, with one size for all or one for each. Where they overlap they add up.\n"
                    + "Wheel with contact radius a: at the surface the length is 2a, at the depth z about 2(a + z). Speed in the units of the model."
            };
            all.Controls.Add(help, 0, 1);
            all.SetColumnSpan(help, 2);
            var buttons = ValueDialog.OkCancel(this, () => Curve != null);
            all.Controls.Add(buttons, 0, 2);
            all.SetColumnSpan(buttons, 2);
            Controls.Add(all);

            example.SelectedIndexChanged += (s, e) => Fill();
            shape.SelectedIndexChanged += (s, e) => Rebuild();
            given.SelectedIndexChanged += (s, e) => Rebuild();
            example.SelectedIndex = 0;

            int shapeWidth() => LogicalToDeviceUnits(230);

            ComboBox Choice(string label, System.Collections.Generic.IEnumerable<string> names)
            {
                var box = Theme.Choice(label);
                box.Width = shapeWidth();
                box.Items.AddRange(names.Cast<object>().ToArray());
                fields.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 6, 12, 6) });
                fields.Controls.Add(box);
                return box;
            }

            Label LabelBefore(Control box) => (Label)fields.Controls[fields.Controls.GetChildIndex(box) - 1];
        }

        private void Fill()
        {
            var x = Examples[example.SelectedIndex];
            isFilling = true;
            shape.SelectedIndex = (int)x.Shape;
            given.SelectedIndex = (int)x.Given;
            (value.Text, speed.Text, period.Text) = (Write(x.Value), Write(x.Speed), Write(x.Period));
            (at.Text, sizes.Text) = (WriteList(x.At), WriteList(x.Sizes));
            isFilling = false;
            Rebuild();

            string Write(double v) => v.ToString("R", CultureInfo.CurrentCulture);
            string WriteList(string list) => string.Join("; ", ReadList(list).Select(v => Write(v.Value)));
        }

        private static double?[] ReadList(string text) => text.Split(new[] { ';', ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries).Select(ValueDialog.Parse).ToArray();

        private void Rebuild()
        {
            if (isFilling) return;
            var kind = (Given)given.SelectedIndex;
            valueLabel.Text = kind switch { Given.Speed => "Length of the load", Given.Frequency => "Frequency", _ => "Duration" };
            atLabel.Text = kind == Given.Speed ? "Distances of the pulses" : "Pulses start at";
            speed.Visible = speedLabel.Visible = kind == Given.Speed;

            double? size = ValueDialog.Parse(value.Text), v = kind == Given.Speed ? ValueDialog.Parse(speed.Text) : 1, repeats = ValueDialog.Parse(period.Text);
            var (starts, factors) = (ReadList(at.Text), ReadList(sizes.Text));
            bool isRead = Mark(value, size > 0) & Mark(speed, v > 0) & Mark(period, repeats >= 0)
                & Mark(at, starts.Length > 0 && starts.All(t => t >= 0)) & Mark(sizes, factors.All(f => f != null) && (factors.Length == 1 || factors.Length == starts.Length));
            Curve = null;
            if (!isRead)
            {
                chart.Display("Check the red entries", Array.Empty<(double, double)>());
                return;
            }
            double duration = kind == Given.Frequency ? 1 / size.Value : size.Value / v.Value;
            try
            {
                Curve = TimeCurve.Pulses("", (PulseShape)shape.SelectedIndex, duration, starts.Select(t => t.Value / v.Value).ToArray(),
                    starts.Select((t, i) => factors[factors.Length == 1 ? 0 : i].Value).ToArray(), repeats.Value);
                chart.Display($"Factor, one pulse lasts {duration:G4}", Curve.Points);
            }
            catch (InvalidOperationException e)
            {
                chart.Display(e.Message.Replace("The curve \"\"", "The curve"), Array.Empty<(double, double)>());
            }

            static bool Mark(TextBox box, bool ok)
            {
                box.ForeColor = ok ? Theme.Text : Theme.Load;
                return ok;
            }
        }
    }
}
