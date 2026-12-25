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
    /// <summary>Vehicles with their axles that roll over a pavement, and what each of them does to it.</summary>
    internal sealed class VehiclesDialog : System.Windows.Forms.Form
    {
        // Assumed: usual European trucks, half of each axle, in N and mm (16667 mm/s = 60 km/h). The last one has 30 % too much behind the front axle.
        internal static readonly VehicleTraffic Example = new VehicleTraffic(new[]
        {
            new Vehicle("Truck, 2 axles", 100, 16667, new[] { new Axle(0, 35000, 0), new Axle(5000, 55000, 330) }),
            new Vehicle("Bus", 60, 16667, new[] { new Axle(0, 35000, 0), new Axle(6000, 57500, 330) }),
            new Vehicle("Semitrailer, 5 axles", 300, 16667, Semitrailer(1)),
            new Vehicle("Same, overloaded", 10, 16667, Semitrailer(1.3))
        }, 10, 2.5);

        private const int Inputs = 3; // columns of the vehicles that are typed in

        private readonly Model model;
        private readonly DataGridView vehicles = Theme.Grid("Vehicles"), axles = Theme.Grid("Axles");
        private readonly TextBox temperature, shares, fatigueTemperature, stiffness, exponent, limit;
        private readonly ComboBox state = Theme.Choice("Temperatures"); // one for all layers, those of the model, the hours of a day
        private readonly ComboBox show = Theme.Choice("Chart");
        private readonly Chart chart = new Chart { Dock = DockStyle.Fill };
        private readonly Label result;
        private readonly Button run, save;
        private readonly Control left;
        private readonly List<(string Name, Action Draw)> charts = new List<(string, Action)>();
        private CancellationTokenSource running;
        private VehicleTraffic computed;
        private VehicleState[] results;
        private DataGridViewRow chosen; // whose axles are shown
        private bool isShowing;

        /// <summary>What was entered; valid after OK.</summary>
        public VehicleTraffic Traffic { get; private set; }

        public VehiclesDialog(Model model, Action<string, Action<TextWriter>> saveTable)
        {
            this.model = model;
            var start = model.Traffic ?? Example;
            Theme.Dialog(this);
            Text = "Vehicles";
            ClientSize = new Size(LogicalToDeviceUnits(1180), LogicalToDeviceUnits(800));
            MinimumSize = new Size(LogicalToDeviceUnits(1060), LogicalToDeviceUnits(740));
            Padding = new Padding(LogicalToDeviceUnits(12));

            foreach (string column in new[] { "Vehicle", "Per day", "Speed", "Equals wheels", "% of asphalt damage", "% of ground damage", "% of rut" }) vehicles.Columns.Add(column, column);
            vehicles.Columns[0].FillWeight = 190;
            foreach (string column in new[] { "Behind the front", "Load on one side", "Distance of twin wheels" }) axles.Columns.Add(column, column);
            foreach (DataGridViewColumn c in vehicles.Columns.Cast<DataGridViewColumn>().Concat(axles.Columns.Cast<DataGridViewColumn>())) c.SortMode = DataGridViewColumnSortMode.NotSortable;
            for (int c = Inputs; c < vehicles.Columns.Count; c++)
            {
                vehicles.Columns[c].ReadOnly = true;
                vehicles.Columns[c].DefaultCellStyle.BackColor = Theme.Panel;
                vehicles.Columns[c].ToolTipText = "Found by Run";
            }
            vehicles.Columns[Inputs].ToolTipText = "How many wheels like the load of the model do as much to the asphalt as one pass of this vehicle";
            axles.Columns[2].ToolTipText = "Between the centers of a pair of wheels; 0 = one wheel";
            foreach (var v in start.Vehicles) vehicles.Rows[vehicles.Rows.Add(v.Name, Write(v.PerDay), Write(v.Speed))].Tag = v.Axles.Select(a => new[] { Write(a.Position), Write(a.Load), Write(a.Twin) }).ToArray();

            var fields = ValueDialog.NewTable();
            state.Items.AddRange(new object[] { "One temperature", "Shown by the model now", "24 hours of its day" });
            state.SelectedIndex = HasDay(model) ? 2 : model.Temperatures != null ? 1 : 0;
            state.Dock = DockStyle.Fill;
            fields.Controls.Add(new Label { Text = "Temperatures of the layers", AutoSize = true, Anchor = AnchorStyles.Left });
            fields.Controls.Add(state);
            temperature = ValueDialog.AddField(fields, "The one temperature", model.InitialTemperature);
            shares = ValueDialog.AddField(fields, "Traffic in equal parts of the day", 0);
            shares.Text = string.Join("; ", start.Shares.Select(Write));
            fatigueTemperature = ValueDialog.AddField(fields, "Fatigue law measured at temperature", start.FatigueTemperature);
            stiffness = ValueDialog.AddField(fields, "Fatigue: exponent k3 of the stiffness", start.FatigueStiffness);
            exponent = ValueDialog.AddField(fields, "Rut: exponent b of the passes", start.RutExponent);
            limit = ValueDialog.AddField(fields, "Rut: depth that is allowed", start.RutLimit);
            ShowState();

            var table = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Margin = Padding.Empty };
            table.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
            table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            table.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
            table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            table.Controls.Add(vehicles);
            table.Controls.Add(new Label { Text = "Axles of the chosen vehicle", AutoSize = true, Margin = new Padding(3, 8, 3, 4) });
            table.Controls.Add(axles);
            table.Controls.Add(fields);
            left = table;

            run = CurvesDialog.Tool("Run", Run);
            run.BackColor = Theme.Accent;
            save = CurvesDialog.Tool("Save CSV...", () => saveTable("vehicles", w => CsvExport.Vehicles(w, results, CultureInfo.CurrentCulture)));
            show.Width = LogicalToDeviceUnits(300);
            result = new Label { AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(3, 8, 3, 0) };
            var right = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Margin = Padding.Empty };
            right.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            right.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            right.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            right.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            right.Controls.Add(CurvesDialog.Row(run, save, show));
            right.Controls.Add(chart);
            right.Controls.Add(result);

            var all = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 3 };
            all.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 52));
            all.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 48));
            all.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            all.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            all.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            all.Controls.Add(left, 0, 0);
            all.Controls.Add(right, 1, 0);
            var help = new Label
            {
                AutoSize = true, ForeColor = Theme.Dim, Margin = new Padding(3, 8, 3, 0),
                Text = "Load: of the wheel, or of the pair of wheels, on one side of the axle. Every wheel has the pressure of the model, so a heavier one is felt over a larger circle.\n"
                    + "Write in the last row to add a vehicle or an axle; Del removes the row that is chosen. Rows of axles can be pasted from a spreadsheet.\n"
                    + "Relaxation must be given in seconds. The fatigue constants k1 and k2 are in the panel of the model, under Pavement life.\n"
                    + "The day is that of the weather beside the loaded surface (Air, with Weather of a day as its time curve). Rut: one track, and of twin wheels only one of the pair."
            };
            all.Controls.Add(help, 0, 1);
            all.SetColumnSpan(help, 2);
            var buttons = ValueDialog.OkCancel(this, () => (Traffic = ReadTraffic()) != null);
            all.Controls.Add(buttons, 0, 2);
            all.SetColumnSpan(buttons, 2);
            AcceptButton = null; // Enter belongs to the tables
            Controls.Add(all);

            foreach (var grid in new[] { vehicles, axles })
            {
                grid.CellValueChanged += (s, e) => Changed(e.ColumnIndex);
                grid.UserDeletedRow += (s, e) => Changed(0);
                // a whole row, though only one cell of it is marked
                grid.KeyDown += (s, e) =>
                {
                    if (e.KeyData != Keys.Delete || grid.CurrentRow is not { IsNewRow: false } row) return;
                    grid.Rows.Remove(row);
                    Changed(0);
                    e.Handled = true;
                };
            }
            axles.KeyDown += (s, e) =>
            {
                if (e.KeyData != (Keys.Control | Keys.V)) return;
                Paste(Clipboard.GetText());
                e.Handled = true;
            };
            vehicles.CurrentCellChanged += (s, e) => { if (vehicles.CurrentRow != chosen) ShowVehicle(); };
            vehicles.UserAddedRow += (s, e) => ShowVehicle(); // the row that is being written now takes axles
            foreach (var box in new[] { temperature, shares, fatigueTemperature, stiffness, exponent, limit }) box.TextChanged += (s, e) => Clear();
            state.SelectedIndexChanged += (s, e) =>
            {
                ShowState();
                Clear();
            };
            show.SelectedIndexChanged += (s, e) => Draw();
            FormClosed += (s, e) => running?.Cancel();
            Shown += (s, e) => ShowVehicle();
            Clear();
        }

        private static Axle[] Semitrailer(double load)
            => new[] { new Axle(0, 35000, 0), new Axle(3600, 55000 * load, 330), new Axle(9200, 36500 * load, 0), new Axle(10510, 36500 * load, 0), new Axle(11820, 36500 * load, 0) };

        private static bool HasDay(Model model) => model.Curves.Any(c => c.Period == 86400) && model.Conditions.Any(c => c.Kind == ConditionKind.HeatExchange && c.Curve > 0);

        private void ShowState() => (temperature.Enabled, shares.Enabled) = (state.SelectedIndex == 0, state.SelectedIndex == 2);

        private static string Write(double v) => v.ToString("R", CultureInfo.CurrentCulture);

        private void Tell(string text, Color color) => (result.Text, result.ForeColor) = (text, color);

        private void Changed(int column)
        {
            if (isShowing || column < 0) return;
            if (chosen is { IsNewRow: false })
                chosen.Tag = axles.Rows.Cast<DataGridViewRow>().Where(r => !r.IsNewRow).Select(r => r.Cells.Cast<DataGridViewCell>().Select(c => c.Value?.ToString() ?? "").ToArray()).ToArray();
            Clear();
        }

        private void ShowVehicle()
        {
            if (isShowing) return;
            isShowing = true;
            chosen = vehicles.CurrentRow;
            axles.Rows.Clear();
            axles.Enabled = chosen is { IsNewRow: false };
            if (chosen?.Tag is string[][] rows)
                foreach (var row in rows) axles.Rows.Add(row.Cast<object>().ToArray());
            isShowing = false;
            Draw();
        }

        private void Paste(string text)
        {
            var rows = ValueDialog.ReadTable(text, 3);
            if (rows.Length == 0 || chosen is not { IsNewRow: false })
            {
                System.Media.SystemSounds.Beep.Play();
                return;
            }
            chosen.Tag = rows.Select(r => r.Take(3).ToArray()).ToArray();
            ShowVehicle();
            Clear();
        }

        private void Clear()
        {
            running?.Cancel();
            results = null;
            save.Enabled = show.Enabled = false;
            isShowing = true;
            foreach (DataGridViewRow row in vehicles.Rows)
                for (int c = Inputs; c < row.Cells.Count; c++) row.Cells[c].Value = null;
            isShowing = false;
            Draw();
            Tell("Press Run to let the vehicles roll.", Theme.Dim);
        }

        // Null, with the reason below the chart, if something is wrong.
        private VehicleTraffic ReadTraffic()
        {
            vehicles.EndEdit();
            axles.EndEdit();
            try
            {
                double Number(string text, string what) => ValueDialog.Parse(text ?? "") ?? throw new InvalidOperationException($"{what}: \"{text}\" is not a number.");
                var read = vehicles.Rows.Cast<DataGridViewRow>().Where(r => !r.IsNewRow).Select((row, i) =>
                {
                    string name = row.Cells[0].Value?.ToString().Trim() is { Length: > 0 } given ? given : $"Vehicle {i + 1}";
                    return new Vehicle(name, Number(row.Cells[1].Value?.ToString(), name + ", per day"), Number(row.Cells[2].Value?.ToString(), name + ", speed"),
                        ((string[][])row.Tag ?? Array.Empty<string[]>()).Select(a => new Axle(Number(a[0], name + ", place of an axle"), Number(a[1], name + ", load of an axle"),
                            a[2] == "" ? 0 : Number(a[2], name + ", twin wheels"))).ToArray());
                }).ToArray();
                var traffic = new VehicleTraffic(read, Number(fatigueTemperature.Text, "Temperature of the fatigue law"), Number(stiffness.Text, "Exponent k3"))
                {
                    RutExponent = Number(exponent.Text, "Exponent b"), RutLimit = Number(limit.Text, "Depth of the rut"),
                    Shares = shares.Text.Split(new[] { ';', ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries).Select(t => Number(t, "Traffic in parts of the day")).ToArray()
                };
                traffic.Validate();
                return traffic;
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
                running.Cancel();
                (run.Text, run.Enabled) = ("Stopping...", false);
                return;
            }
            if (ReadTraffic() is not { } traffic) return;
            if (state.SelectedIndex == 0 && !ValueDialog.Check(temperature)) return;
            Clear();
            var mine = running = new CancellationTokenSource();
            int chosenState = state.SelectedIndex;
            double one = ValueDialog.Parse(temperature.Text) ?? 0;
            left.Enabled = false;
            run.Text = "Stop";
            Tell("Running. A day takes about four minutes if the asphalt can yield.", Theme.Text);
            var progress = new Progress<(int Done, int All)>(p => { if (!mine.IsCancellationRequested && results == null) Tell($"Running: {p.Done} of {p.All}", Theme.Text); });
            try
            {
                var found = await Task.Run(() =>
                {
                    if (chosenState == 1 && model.Temperatures == null) throw new InvalidOperationException("The model shows no temperatures now: run its analysis first.");
                    var (depths, hourly) = chosenState == 2 ? VehicleTraffic.Day(model) : (null, null);
                    if (chosenState == 0) (depths, hourly) = (new[] { 0.0 }, new[] { new[] { one } });
                    else if (chosenState == 1)
                    {
                        var (z, now) = VehicleTraffic.Profile(model);
                        (depths, hourly) = (z, new[] { now });
                    }
                    var states = chosenState == 2 ? traffic.Hours(hourly) : new[] { new RoadState(hourly[0], 1) };
                    return traffic.Run(model, depths, states, true, (done, all) => ((IProgress<(int, int)>)progress).Report((done, all)), mine.Token);
                });
                if (IsDisposed || mine.IsCancellationRequested) return;
                (computed, results) = (traffic, found);
                ShowResults();
            }
            catch (OperationCanceledException)
            {
            }
            catch (InvalidOperationException e)
            {
                if (!IsDisposed && !mine.IsCancellationRequested) Tell(e.Message, Theme.Load);
            }
            finally
            {
                running = null;
                if (!IsDisposed)
                {
                    left.Enabled = run.Enabled = true;
                    run.Text = "Run";
                    if (mine.IsCancellationRequested) Tell("Stopped.", Theme.Dim);
                }
            }
        }

        // What all passes of a vehicle in one state do in a day.
        private double Asphalt(VehicleState s, int vehicle) => s.Road.Days * s.Passes[vehicle].Vehicle.PerDay * s.Passes[vehicle].AsphaltDamage;
        private double Ground(VehicleState s, int vehicle) => s.Road.Days * s.Passes[vehicle].Vehicle.PerDay * s.Passes[vehicle].GroundDamage;
        private double Rut(VehicleState s, int vehicle) => s.Road.Days * computed.RutShare(s.Passes[vehicle]);

        private void ShowResults()
        {
            int count = computed.Vehicles.Length;
            var all = Enumerable.Range(0, count).ToArray();
            double Day(Func<VehicleState, int, double> of) => results.Sum(s => all.Sum(k => of(s, k)));
            double asphalt = Day(Asphalt), ground = Day(Ground), rut = Day(Rut);
            isShowing = true;
            foreach (int k in all)
            {
                var cells = vehicles.Rows[k].Cells;
                double Of(Func<VehicleState, int, double> of) => results.Sum(s => of(s, k));
                cells[Inputs].Value = Text(results.Sum(s => s.Road.Days * s.Passes[k].AsphaltDamage) / results.Sum(s => s.Road.Days * s.Passes[k].AsphaltDamage / s.Passes[k].AsphaltWheels), "G3");
                cells[Inputs + 1].Value = Text(100 * Of(Asphalt) / asphalt, "F1");
                cells[Inputs + 2].Value = Text(100 * Of(Ground) / ground, "F1");
                cells[Inputs + 3].Value = Text(100 * Of(Rut) / rut, "F1");
            }
            isShowing = false;

            charts.Clear();
            var lines = new List<string>();
            if (results.Length > 1)
            {
                if (!double.IsNaN(asphalt)) ByHour("Fatigue of the asphalt", Asphalt, p => p.AsphaltDamage, asphalt);
                if (!double.IsNaN(ground)) ByHour("Damage of the ground", Ground, p => p.GroundDamage, ground);
                if (!double.IsNaN(rut)) ByHour("Rut", Rut, p => Math.Pow(Math.Max(p.Settlement, 0), 1 / computed.RutExponent), rut);
                charts.Add(("Surface temperature by hour", () => Hourly("Temperature of the surface over the hours of the day", results.Select(s => s.Road.Temperatures[0]))));
            }
            charts.Add(("Strain of the asphalt, across the road", () => Strain("Tension across the road", p => p.Across)));
            charts.Add(("Strain of the asphalt, along the road", () => Strain("Tension along the road", p => p.Along)));
            charts.Add(("Strain of the ground, downward", () => Strain("Compression of the ground", p => p.Ground)));
            show.Items.Clear();
            show.Items.AddRange(charts.Select(c => (object)c.Name).ToArray());
            save.Enabled = show.Enabled = true;
            show.SelectedIndex = 0;

            lines.Insert(0, "If every day is like this one:");
            if (!double.IsNaN(ground)) lines.Insert(1, $"Ground: {Years(1 / ground / 365)}");
            if (!double.IsNaN(asphalt)) lines.Insert(1, $"Asphalt: {Years(1 / asphalt / 365)} until it cracks");
            lines.Add(double.IsNaN(rut) ? "No rut: no layer has a strength (cohesion or yield stress)."
                : $"Rut: {Math.Pow(365 * rut, computed.RutExponent):G3} after a year, {computed.RutLimit:G4} after {Years(Math.Pow(computed.RutLimit, 1 / computed.RutExponent) / rut / 365)}");
            if (!double.IsNaN(rut) && PavementYear.RutIsBelow(model)) lines.Add("The asphalt has a friction angle: pressed by the wheel it hardly flows near the hot surface, so the hours of the rut are not reliable. A yield stress shows them.");
            if (double.IsNaN(asphalt) || double.IsNaN(ground)) lines.Add("Give k1 and k2 under Pavement life for the damage of the asphalt and of the ground.");
            if (model.Materials.All(m => m.Relaxation.Length == 0)) lines.Add("Speed and temperature change nothing here: the asphalt has no relaxation terms.");
            Tell(string.Join("\n", lines), Theme.Text);

            static string Text(double v, string format) => double.IsFinite(v) ? v.ToString(format) : "-";
            static string Years(double years) => years > 999 ? "more than 999 years" : $"{years:G3} years";

            // The 4 hours in a row that do the most are those worth a restriction.
            void ByHour(string name, Func<VehicleState, int, double> of, Func<VehiclePass, double> onePass, double sum)
            {
                charts.Add((name + " by hour", () => Hourly($"{name}: share of each hour in %", results.Select(s => 100 * all.Sum(k => of(s, k)) / sum))));
                charts.Add((name + ", one pass by hour", () =>
                {
                    int k = Chosen;
                    var values = results.Select(s => onePass(s.Passes[k])).ToArray();
                    Hourly($"{name}: one pass of {computed.Vehicles[k].Name}, in % of the mean hour", values.Select(v => 100 * v / values.Average()));
                }));
                double In(int from, Func<VehicleState, double> what) => Enumerable.Range(from, 4).Sum(h => what(results[h % 24]));
                double Hour(VehicleState s) => all.Sum(k => of(s, k));
                int worst = Enumerable.Range(0, 24).MaxBy(h => In(h, Hour));
                lines.Add($"{name}: {100 * In(worst, Hour) / sum:F0} % from {worst} to {(worst + 4) % 24} h, with {100 * In(worst, s => s.Road.Days):F0} % of the vehicles");
            }
        }

        private int Chosen => vehicles.CurrentRow is { } row && row.Index < computed.Vehicles.Length ? row.Index : 0;

        // Level pieces, from 0 to 24 hours.
        private void Hourly(string title, IEnumerable<double> values)
            => chart.Display(title, values.SelectMany((v, h) => new[] { ((double)h, v), (h + 1.0, v) }).Prepend((0, 0)).Append((24, 0)).ToArray());

        private void Strain(string what, Func<VehiclePass, double[]> of)
        {
            int hour = Enumerable.Range(0, results.Length).MaxBy(s => of(results[s].Passes[Chosen]).Max());
            var p = results[hour].Passes[Chosen];
            string when = results.Length > 1 ? $" from {hour} to {hour + 1} h, when it is largest" : "";
            chart.Display($"{what}, microstrain, while it passes{when}", p.Distances.Select((x, k) => (x, of(p)[k] * 1e6)).ToArray());
        }

        private void Draw()
        {
            if (results != null && show.SelectedIndex >= 0) charts[show.SelectedIndex].Draw();
            else chart.Display("", Array.Empty<(double, double)>());
        }
    }
}
