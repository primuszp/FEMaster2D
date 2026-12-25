using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;
using FEMaster.Core;

namespace FEMaster.Form
{
    /// <summary>Turns the air, sun, sky and wind of a day into a time curve for the air beside an edge.</summary>
    internal sealed class WeatherDialog : System.Windows.Forms.Form
    {
        // Assumed days in Central Europe
        private static readonly (string Name, double Coldest, double Warmest, double Sunrise, double Sunset, double Sun, double Sky)[] Examples =
        {
            ("Hot summer day", 17, 33, 5, 20, 900, 15), ("Overcast summer day", 16, 22, 5, 20, 250, 3),
            ("Spring day", 7, 18, 6, 18, 700, 17), ("Clear winter day", -6, 2, 7.5, 16, 350, 20)
        };

        private readonly ComboBox example, unit;
        private readonly TextBox coldest, warmest, sunrise, sunset, sun, absorbed, wind, sky;
        private readonly CheckBox oneRound;
        private readonly DataGridView grid;
        private readonly Chart chart = new Chart { Dock = DockStyle.Fill };
        private readonly Label result;
        private bool isFilling;

        /// <summary>Whole temperatures beside the surface over the seconds of the day; null while an entry is wrong.</summary>
        public TimeCurve Curve { get; private set; }

        /// <summary>Heat per area, second and degree, in the units of the model.</summary>
        public double Exchange { get; private set; }

        public bool FollowsOneRound => oneRound.Checked;

        public WeatherDialog()
        {
            Theme.Dialog(this);
            Text = "Weather of a day";
            ClientSize = new Size(LogicalToDeviceUnits(1000), LogicalToDeviceUnits(560));
            MinimumSize = Size;
            Padding = new Padding(LogicalToDeviceUnits(12));

            var fields = ValueDialog.NewTable();
            example = Choice("Start from", Examples.Select(x => x.Name));
            coldest = ValueDialog.AddField(fields, "Coldest air, °C", 0);
            warmest = ValueDialog.AddField(fields, "Warmest air, °C", 0);
            sunrise = ValueDialog.AddField(fields, "Sunrise, hour", 0);
            sunset = ValueDialog.AddField(fields, "Sunset, hour", 0);
            sun = ValueDialog.AddField(fields, "Highest sunshine, W/m²", 0);
            sky = ValueDialog.AddField(fields, "Sky colder than the air by", 0);
            wind = ValueDialog.AddField(fields, "Wind, m/s", 2);
            absorbed = ValueDialog.AddField(fields, "Absorbed share of the sun", 0.9);
            unit = Choice("Lengths of the model in", new[] { "mm (N, MPa)", "m (N, Pa)" });
            unit.SelectedIndex = 0;
            foreach (var box in new[] { coldest, warmest, sunrise, sunset, sun }) box.TextChanged += (s, e) => FillHours();
            foreach (var box in new[] { sky, wind, absorbed }) box.TextChanged += (s, e) => Rebuild();
            unit.SelectedIndexChanged += (s, e) => Rebuild();
            oneRound = new CheckBox { Text = "Analyse one day that is like the day before", Checked = true, AutoSize = true, Margin = new Padding(3, 10, 3, 3) };
            fields.Controls.Add(oneRound);
            fields.SetColumnSpan(oneRound, 2);
            fields.Controls.Add(new Label()); // takes the rest of the height

            grid = Theme.Grid("Weather by the hour");
            foreach (string name in new[] { "Hour", "Air, °C", "Sun, W/m²" }) grid.Columns.Add(name, name);
            foreach (DataGridViewColumn c in grid.Columns) c.SortMode = DataGridViewColumnSortMode.NotSortable;
            grid.CellValueChanged += (s, e) => Rebuild();
            grid.UserDeletedRow += (s, e) => Rebuild();
            grid.KeyDown += (s, e) =>
            {
                if (e.KeyData != (Keys.Control | Keys.V)) return;
                Paste(Clipboard.GetText());
                e.Handled = true;
            };
            var table = CurvesDialog.Column(grid, CurvesDialog.Row(CurvesDialog.Tool("From file...", () => { if (ValueDialog.AskTableFile(this) is { } text) Paste(text); })));
            result = new Label { AutoSize = true, Margin = new Padding(3, 8, 3, 0) };

            var all = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 3 };
            all.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            all.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 36));
            all.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 64));
            all.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            all.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            all.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            all.Controls.Add(fields, 0, 0);
            all.Controls.Add(table, 1, 0);
            all.Controls.Add(CurvesDialog.Column(chart, result), 2, 0);
            var help = new Label
            {
                AutoSize = true, ForeColor = Theme.Dim, Margin = new Padding(3, 8, 3, 0),
                Text = "The line is the air that would warm the surface as much as air, sun and sky together; the surface itself follows it more slowly. Dots: the air alone.\n"
                    + "Measured weather: paste or read rows with an hour, the air and the sunshine, also over several days. The model must use seconds."
            };
            all.Controls.Add(help, 0, 1);
            all.SetColumnSpan(help, 3);
            var buttons = ValueDialog.OkCancel(this, () => grid.EndEdit() && Curve != null);
            all.Controls.Add(buttons, 0, 2);
            all.SetColumnSpan(buttons, 3);
            AcceptButton = null; // Enter belongs to the table
            Controls.Add(all);

            example.SelectedIndexChanged += (s, e) => Fill();
            example.SelectedIndex = 0;

            ComboBox Choice(string label, IEnumerable<string> names)
            {
                var box = Theme.Choice(label);
                box.Items.AddRange(names.Cast<object>().ToArray());
                fields.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 6, 12, 6) });
                fields.Controls.Add(box);
                return box;
            }
        }

        private static string Write(double v) => v.ToString("R", CultureInfo.CurrentCulture);

        private void Fill()
        {
            var x = Examples[example.SelectedIndex];
            isFilling = true;
            (coldest.Text, warmest.Text, sunrise.Text, sunset.Text, sun.Text, sky.Text) = (Write(x.Coldest), Write(x.Warmest), Write(x.Sunrise), Write(x.Sunset), Write(x.Sun), Write(x.Sky));
            isFilling = false;
            FillHours();
        }

        // The table always holds the weather that counts; these five numbers only fill it.
        private void FillHours()
        {
            if (isFilling) return;
            var boxes = new[] { coldest, warmest, sunrise, sunset, sun };
            foreach (var box in boxes) box.ForeColor = ValueDialog.Parse(box.Text) != null ? Theme.Text : Theme.Load;
            if (boxes.Any(b => ValueDialog.Parse(b.Text) == null))
            {
                Refuse("Check the red entries.");
                return;
            }
            double[] v = boxes.Select(b => ValueDialog.Parse(b.Text).Value).ToArray();
            try
            {
                Show(Weather.ClearDay(v[0], v[1], v[2], v[3], v[4]).Select(h => new[] { Write(h.Hour), Write(h.Air), Write(h.Sun) }));
            }
            catch (InvalidOperationException e)
            {
                Refuse(e.Message);
            }
        }

        private void Show(IEnumerable<string[]> rows)
        {
            isFilling = true;
            grid.Rows.Clear();
            foreach (var row in rows) grid.Rows.Add(row[0], row[1], row[2]);
            isFilling = false;
            Rebuild();
        }

        private void Paste(string text)
        {
            var rows = ValueDialog.ReadTable(text, 3);
            if (rows.Length == 0) System.Media.SystemSounds.Beep.Play();
            else Show(rows);
        }

        private void Refuse(string why)
        {
            Curve = null;
            result.ForeColor = Theme.Load;
            result.Text = why;
            chart.Display("", Array.Empty<(double, double)>());
        }

        private void Rebuild()
        {
            if (isFilling) return;
            var hours = new List<WeatherHour>();
            bool isRead = true;
            foreach (DataGridViewRow row in grid.Rows)
            {
                if (row.IsNewRow) continue;
                var values = row.Cells.Cast<DataGridViewCell>().Select(c => ValueDialog.Parse(c.Value?.ToString() ?? "")).ToArray();
                for (int i = 0; i < values.Length; i++) row.Cells[i].Style.ForeColor = values[i] == null ? Theme.Load : Theme.Text;
                if (values.Contains(null)) isRead = false;
                else hours.Add(new WeatherHour(values[0].Value, values[1].Value, values[2].Value));
            }
            foreach (var box in new[] { sky, wind, absorbed })
            {
                bool ok = ValueDialog.Parse(box.Text) != null;
                box.ForeColor = ok ? Theme.Text : Theme.Load;
                isRead &= ok;
            }
            if (!isRead)
            {
                Refuse("Check the red and empty entries.");
                return;
            }
            try
            {
                var (curve, exchange) = Weather.OnSurface(hours, ValueDialog.Parse(absorbed.Text).Value, ValueDialog.Parse(wind.Text).Value, ValueDialog.Parse(sky.Text).Value);
                Curve = curve;
                Exchange = Math.Round(exchange, 2) / (unit.SelectedIndex == 0 ? 1000 : 1); // W/m2 = N/(m s), and lengths may be in mm
                chart.Display("°C over the hours", curve.Points.Select(p => (p.Time / 3600, p.Factor)).ToArray(), hours.Select(h => (h.Hour, h.Air)).ToArray());
                result.ForeColor = Theme.Text;
                result.Text = $"Heat exchange with air and sky: {exchange:F1} W/m² per degree = {Exchange:G4} in the model";
            }
            catch (InvalidOperationException e)
            {
                Refuse(e.Message);
            }
        }
    }
}
