using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using FEMaster.Core;

namespace FEMaster.Form
{
    /// <summary>Temperature and traffic of a year on a pavement, and what they add up to.</summary>
    internal sealed class YearDialog : System.Windows.Forms.Form
    {
        // Assumed: surface temperatures of a warm temperate climate, a ground that is soft after the thaw, and lengths in mm (16667 mm/s = 60 km/h).
        internal static readonly PavementYear Example = new PavementYear(
            new[] { (0, 2), (3, 4), (8, 7), (14, 10), (20, 12), (25, 14), (28, 15), (27, 14), (20, 10), (13, 6), (6, 3), (1, 2.0) }
                .Select((t, i) => new PavementMonth(t.Item1, t.Item2, 1000, i == 2 ? 0.6 : i == 3 ? 0.8 : 1)).ToArray(),
            new double[] { 4, 8, 24, 26, 26, 12 }, 14, 16667, 0.02, 10, 2.5, 0.45, 15);

        private readonly Model model;
        private readonly DataGridView grid = Theme.Grid("Months");
        private readonly TextBox traffic, hottest, speed, growth, fatigueTemperature, stiffness, exponent, limit;
        private readonly CheckBox vehicles;
        private WeatherDialog weather; // keeps its entries
        private readonly ComboBox show;
        private readonly Chart chart = new Chart { Dock = DockStyle.Fill };
        private readonly Label result;
        private readonly Button run, save;
        private readonly List<(string Name, Action Draw)> charts = new List<(string, Action)>();
        private CancellationTokenSource running;
        private PavementYear computed;
        private PavementYearResult results;

        /// <summary>What was entered; valid after OK.</summary>
        public PavementYear Year { get; private set; }

        public YearDialog(Model model, Action<string, Action<TextWriter>> saveTable)
        {
            this.model = model;
            var start = model.Year ?? Example;
            Theme.Dialog(this);
            Text = "Climate and traffic of a year";
            ClientSize = new Size(LogicalToDeviceUnits(1080), LogicalToDeviceUnits(760));
            MinimumSize = new Size(LogicalToDeviceUnits(980), LogicalToDeviceUnits(680));
            Padding = new Padding(LogicalToDeviceUnits(12));

            foreach (string column in new[] { "Month", "Surface temperature", "Daily swing \u00b1", "Wheels per day", "Ground stiffness" }) grid.Columns.Add(column, column);
            foreach (DataGridViewColumn c in grid.Columns) c.SortMode = DataGridViewColumnSortMode.NotSortable;
            grid.Columns[0].ReadOnly = true;
            grid.Columns[0].FillWeight = 60;
            grid.AllowUserToAddRows = grid.AllowUserToDeleteRows = false;
            for (int m = 0; m < 12; m++)
                grid.Rows.Add(CultureInfo.InvariantCulture.DateTimeFormat.GetAbbreviatedMonthName(m + 1), Write(start.Months[m].Temperature), Write(start.Months[m].Swing), Write(start.Months[m].Wheels), Write(start.Months[m].Ground));
            grid.CellValueChanged += (s, e) => Clear();
            grid.KeyDown += (s, e) =>
            {
                if (e.KeyData != (Keys.Control | Keys.V)) return;
                Paste(Clipboard.GetText());
                e.Handled = true;
            };

            var fields = ValueDialog.NewTable();
            traffic = Field("Traffic in equal parts of the day", 0);
            hottest = Field("Hottest hour of the day", start.HottestHour);
            speed = Field("Speed of the wheels, length per second", start.Speed);
            growth = Field("Traffic grows by % each year", start.Growth * 100);
            fatigueTemperature = Field("Fatigue law measured at temperature", start.FatigueTemperature);
            stiffness = Field("Fatigue: exponent k3 of the stiffness", start.FatigueStiffness);
            exponent = Field("Rut: exponent b of the wheels", start.RutExponent);
            limit = Field("Rut: depth that is allowed", start.RutLimit);
            bool canRoll = model.Traffic != null && Pavement.Of(model)?.Type == ProblemTypes.Axisymmetric;
            vehicles = new CheckBox { Text = "The vehicles of Analyse > Vehicles pass, not single wheels" + (canRoll ? "" : " (none given)"), AutoSize = true, Enabled = canRoll };
            vehicles.CheckedChanged += (s, e) => Clear();
            fields.Controls.Add(vehicles);
            fields.SetColumnSpan(vehicles, 2);

            var left = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Margin = Padding.Empty };
            left.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            left.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            left.Controls.Add(grid);
            left.Controls.Add(fields);

            run = CurvesDialog.Tool("Run", Run);
            run.BackColor = Theme.Accent;
            save = CurvesDialog.Tool("Save CSV...", () => saveTable("year", w => CsvExport.Year(w, computed, results, CultureInfo.CurrentCulture)));
            show = Theme.Choice("Chart");
            show.Width = LogicalToDeviceUnits(260);
            show.SelectedIndexChanged += (s, e) => Draw();
            result = new Label { AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(3, 8, 3, 0) };
            var right = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Margin = Padding.Empty };
            right.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            right.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            right.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            right.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            right.Controls.Add(CurvesDialog.Row(run, save, CurvesDialog.Tool("Weather...", AskWeather), show));
            right.Controls.Add(chart);
            right.Controls.Add(result);

            var all = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 3 };
            all.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 46));
            all.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 54));
            all.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            all.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            all.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            all.Controls.Add(left, 0, 0);
            all.Controls.Add(right, 1, 0);
            var help = new Label
            {
                AutoSize = true, ForeColor = Theme.Dim, Margin = new Padding(3, 8, 3, 0),
                Text = "Temperatures are those of the surface, which the sun makes warmer than the air. Wheels: passes in one track, all like the load of the model.\n"
                    + "Relaxation, viscosity, heat conductivity and heat capacity must be given in seconds. The fatigue constants k1 and k2 are in the panel of the model, under Pavement life.\n"
                    + "Ground stiffness: share of the modulus of the lowest layer. The 12 rows of 4 numbers can be pasted from a spreadsheet.\n"
                    + "Weather: finds the temperature and swing of the chosen month from air, sun and wind. With vehicles, the wheels of the months only tell how the traffic changes over the year."
            };
            all.Controls.Add(help, 0, 1);
            all.SetColumnSpan(help, 2);
            var buttons = ValueDialog.OkCancel(this, () => (Year = ReadYear()) != null);
            all.Controls.Add(buttons, 0, 2);
            all.SetColumnSpan(buttons, 2);
            AcceptButton = null; // Enter belongs to the table
            Controls.Add(all);
            FormClosed += (s, e) => running?.Cancel();
            traffic.Text = string.Join("; ", start.Traffic.Select(Write));
            Clear();

            TextBox Field(string label, double value)
            {
                var box = ValueDialog.AddField(fields, label, value);
                box.TextChanged += (s, e) => Clear();
                return box;
            }
        }

        private static string Write(double v) => v.ToString("R", CultureInfo.CurrentCulture);

        private void Stop()
        {
            if (running == null) return;
            running.Cancel();
            (run.Text, run.Enabled) = ("Stopping...", false);
        }

        private void Clear()
        {
            Stop();
            results = null;
            save.Enabled = show.Enabled = false;
            chart.Display("", Array.Empty<(double, double)>());
            Tell("Press Run to follow the year.", Theme.Dim);
        }

        private void Tell(string text, Color color) => (result.Text, result.ForeColor) = (text, color);

        // The surface of the chosen month, from a day of its weather.
        private void AskWeather()
        {
            weather ??= new WeatherDialog();
            if (weather.ShowDialog(this) != DialogResult.OK) return;
            try
            {
                var (mean, swing, hour) = PavementYear.SurfaceOf(model, weather.Curve, weather.Exchange);
                var cells = grid.Rows[grid.CurrentRow?.Index ?? 0].Cells;
                (cells[1].Value, cells[2].Value) = (Write(Math.Round(mean, 1)), Write(Math.Round(swing, 1)));
                hottest.Text = Write(Math.Round(hour, 1));
            }
            catch (InvalidOperationException e)
            {
                Tell(e.Message, Theme.Load);
            }
        }

        private void Paste(string text)
        {
            var rows = ValueDialog.ReadTable(text, 4);
            if (rows.Length != 12)
            {
                System.Media.SystemSounds.Beep.Play();
                return;
            }
            for (int m = 0; m < 12; m++)
                for (int c = 0; c < 4; c++) grid.Rows[m].Cells[c + 1].Value = rows[m][c];
        }

        // Null, with the reason below the chart, if something is wrong.
        private PavementYear ReadYear()
        {
            grid.EndEdit();
            bool isRead = true;
            double Number(TextBox box)
            {
                var v = ValueDialog.Parse(box.Text);
                box.ForeColor = v == null ? Theme.Load : Theme.Text;
                isRead &= v != null;
                return v ?? 0;
            }
            var months = grid.Rows.Cast<DataGridViewRow>().Select(row =>
            {
                var v = row.Cells.Cast<DataGridViewCell>().Skip(1).Select(c =>
                {
                    var value = ValueDialog.Parse(c.Value?.ToString() ?? "");
                    c.Style.ForeColor = value == null ? Theme.Load : Theme.Text;
                    isRead &= value != null;
                    return value ?? 0;
                }).ToArray();
                return new PavementMonth(v[0], v[1], v[2], v[3]);
            }).ToArray();
            var shares = traffic.Text.Split(new[] { ';', ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries).Select(ValueDialog.Parse).ToArray();
            bool areShares = shares.Length > 0 && shares.All(v => v != null);
            traffic.ForeColor = areShares ? Theme.Text : Theme.Load;
            var year = new PavementYear(months, shares.Select(v => v ?? 0).ToArray(), Number(hottest), Number(speed), Number(growth) / 100, Number(fatigueTemperature), Number(stiffness), Number(exponent), Number(limit));
            try
            {
                if (!isRead || !areShares) throw new InvalidOperationException("Check the red and empty entries.");
                year.Validate();
                return year;
            }
            catch (InvalidOperationException e)
            {
                Tell(e.Message, Theme.Load);
                return null;
            }
        }

        private async void Run()
        {
            if (running != null)
            {
                Stop();
                return;
            }
            if (ReadYear() is not { } year) return;
            Clear();
            var mine = running = new CancellationTokenSource();
            run.Text = "Stop";
            var traffic = vehicles.Checked ? model.Traffic : null;
            Tell($"Running. This takes about {(traffic == null ? "a minute" : "four minutes")} if the asphalt can yield, otherwise less.", Theme.Text);
            var progress = new Progress<(int Done, int All)>(p => { if (!mine.IsCancellationRequested && results == null) Tell($"Running: {p.Done} of {p.All}", Theme.Text); });
            try
            {
                var found = await Task.Run(() => year.Run(model, (done, all) => ((IProgress<(int, int)>)progress).Report((done, all)), mine.Token, traffic));
                if (mine.IsCancellationRequested) return;
                (computed, results) = (year, found);
                ShowResults();
            }
            catch (OperationCanceledException)
            {
                if (!IsDisposed) Tell("Stopped.", Theme.Dim);
            }
            catch (InvalidOperationException e)
            {
                if (!IsDisposed && !mine.IsCancellationRequested) Tell(e.Message, Theme.Load);
            }
            finally
            {
                running = null;
                (run.Text, run.Enabled) = ("Run", true);
            }
        }

        private void ShowResults()
        {
            var (year, r) = (computed, results);
            int parts = year.Traffic.Length;
            double asphalt = r.States.Sum(s => s.AsphaltDamage), ground = r.States.Sum(s => s.SubgradeDamage), rut = r.States.Sum(year.RutShare);
            charts.Clear();
            if (!double.IsNaN(asphalt)) Both("Fatigue of the asphalt", s => s.AsphaltDamage);
            if (!double.IsNaN(ground)) Both("Damage of the ground", s => s.SubgradeDamage);
            if (!double.IsNaN(rut))
            {
                Both("Rut", year.RutShare);
                charts.Add(("Rut over the years", () => chart.Display("Depth of the rut over the years", Enumerable.Range(0, 101).Select(i => (i * 0.3, year.Rut(rut * year.Traffics(i * 0.3)))).ToArray())));
            }
            charts.Add(("Strain of the asphalt by month", () => Steps("Tension at the bottom of the asphalt by month, in microstrain", ByMonth(s => s.AsphaltStrain * 1e6, true), 12)));
            charts.Add(("Temperature in the asphalt", () => chart.Display("Temperature in the middle of the asphalt over the hours of the year", r.AsphaltTemperatures.Select((t, h) => ((double)h, t)).ToArray())));
            charts.Add(("Temperature of the surface", () => chart.Display("Temperature of the surface over the hours of the year", r.SurfaceTemperatures.Select((t, h) => ((double)h, t)).ToArray())));

            show.Items.Clear();
            show.Items.AddRange(charts.Select(c => (object)c.Name).ToArray());
            save.Enabled = show.Enabled = true;
            show.SelectedIndex = 0;

            var lines = new List<string>();
            if (!double.IsNaN(asphalt)) lines.Add($"Asphalt: {Years(year.Life(asphalt))} until it cracks; at a constant {r.Constant.Asphalt:F1}\u00b0 {Years(year.Life(r.Constant.AsphaltDamage))}");
            if (!double.IsNaN(ground)) lines.Add($"Ground: {Years(year.Life(ground))}; at a constant temperature {Years(year.Life(r.Constant.SubgradeDamage))}");
            if (!double.IsNaN(rut)) lines.Add($"Rut: {year.Rut(rut):G3} after a year, {year.Rut(rut * year.Traffics(10)):G3} after 10, {year.RutLimit:G4} after {Years(year.RutLife(rut))}; at a constant temperature {year.Rut(year.RutShare(r.Constant)):G3} after a year");
            else lines.Add("No rut: no layer has a strength (cohesion or yield stress).");
            foreach (var v in r.Vehicles.OrderByDescending(v => double.IsNaN(v.Rut) ? v.Asphalt : v.Rut).Take(3))
                lines.Add($"{v.Name}: " + string.Join(", ", new[] { (v.Asphalt, "asphalt fatigue"), (v.Ground, "ground damage"), (v.Rut, "rut") }.Where(x => !double.IsNaN(x.Item1)).Select(x => $"{100 * x.Item1:F0} % of the {x.Item2}")));
            if (!double.IsNaN(rut) && PavementYear.RutIsBelow(model)) lines.Add("The asphalt has a friction angle: pressed by the wheel it hardly flows near the hot surface, so the hours of the rut are not reliable. A yield stress shows them.");
            if (double.IsNaN(asphalt) || double.IsNaN(ground)) lines.Add("Give k1 and k2 under Pavement life for the life of the asphalt and of the ground.");
            if (!model.Materials.Any(m => m.Thermal.C1 != 0 && (m.Relaxation.Length > 0 || m.Plasticity.Viscosity > 0)))
                lines.Add("The temperature changes nothing here: the asphalt needs relaxation terms and WLF constants (Edit > Fit Material to Tests).");
            Tell(string.Join("\n", lines), Theme.Text);

            static string Years(double years) => years > 999 ? "more than 999 years" : $"{years:G3} years";

            double[] ByMonth(Func<PavementState, double> of, bool largest = false) => r.States.GroupBy(s => s.Month).Select(g => largest ? g.Max(of) : g.Sum(of)).ToArray();

            void Both(string name, Func<PavementState, double> of)
            {
                double sum = Math.Max(r.States.Sum(of), double.Epsilon);
                charts.Add((name + " by month", () => Steps($"{name}: share of each month in %", ByMonth(s => 100 * of(s) / sum), 12)));
                charts.Add((name + " by time of day", () => Steps($"{name}: share of the parts of the day in %, over the hours", r.States.GroupBy(s => s.Part).Select(g => g.Sum(s => 100 * of(s) / sum)).ToArray(), 24)));
            }
        }

        private void Draw()
        {
            if (results != null && show.SelectedIndex >= 0) charts[show.SelectedIndex].Draw();
        }

        // Level pieces, from 0 to the end of the axis.
        private void Steps(string title, double[] values, double end)
            => chart.Display(title, values.SelectMany((v, i) => new[] { (i * end / values.Length, v), ((i + 1) * end / values.Length, v) }).Prepend((0, 0)).Append((end, 0)).ToArray());
    }
}
