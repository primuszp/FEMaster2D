using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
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
        private readonly TextBox temperature, fatigueTemperature, stiffness;
        private readonly CheckBox shown;
        private readonly ComboBox show = Theme.Choice("Chart");
        private readonly Chart chart = new Chart { Dock = DockStyle.Fill };
        private readonly Label result;
        private readonly Button run, save;
        private readonly Control left;
        private VehiclePass[] results;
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
            ClientSize = new Size(LogicalToDeviceUnits(1120), LogicalToDeviceUnits(740));
            MinimumSize = new Size(LogicalToDeviceUnits(1000), LogicalToDeviceUnits(660));
            Padding = new Padding(LogicalToDeviceUnits(12));

            foreach (string column in new[] { "Vehicle", "Per day", "Speed", "Equals wheels", "% of asphalt damage", "% of ground damage" }) vehicles.Columns.Add(column, column);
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
            temperature = ValueDialog.AddField(fields, "Temperature of the layers", model.InitialTemperature);
            shown = new CheckBox { Text = "Use the temperatures that the model shows now", AutoSize = true, Enabled = model.Temperatures != null, Checked = model.Temperatures != null };
            fields.Controls.Add(shown);
            fields.SetColumnSpan(shown, 2);
            fatigueTemperature = ValueDialog.AddField(fields, "Fatigue law measured at temperature", start.FatigueTemperature);
            stiffness = ValueDialog.AddField(fields, "Fatigue: exponent k3 of the stiffness", start.FatigueStiffness);
            temperature.Enabled = !shown.Checked;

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
            show.Width = LogicalToDeviceUnits(260);
            show.Items.AddRange(new object[] { "Asphalt, across the road", "Asphalt, along the road", "Ground, downward" });
            show.SelectedIndex = 0;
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
                    + "Relaxation must be given in seconds. The fatigue constants k1 and k2 are in the panel of the model, under Pavement life. Permanent settlement is not part of this."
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
            temperature.TextChanged += (s, e) => Clear();
            fatigueTemperature.TextChanged += (s, e) => Clear();
            stiffness.TextChanged += (s, e) => Clear();
            shown.CheckedChanged += (s, e) =>
            {
                temperature.Enabled = !shown.Checked;
                Clear();
            };
            show.SelectedIndexChanged += (s, e) => Draw();
            Shown += (s, e) => ShowVehicle();
            Clear();
        }

        private static Axle[] Semitrailer(double load)
            => new[] { new Axle(0, 35000, 0), new Axle(3600, 55000 * load, 330), new Axle(9200, 36500 * load, 0), new Axle(10510, 36500 * load, 0), new Axle(11820, 36500 * load, 0) };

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
                var traffic = new VehicleTraffic(read, Number(fatigueTemperature.Text, "Temperature of the fatigue law"), Number(stiffness.Text, "Exponent k3"));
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
            if (ReadTraffic() is not { } traffic) return;
            if (!shown.Checked && !ValueDialog.Check(temperature)) return;
            Clear();
            var (depths, temperatures) = shown.Checked ? VehicleTraffic.Profile(model) : (new[] { 0.0 }, new[] { ValueDialog.Parse(temperature.Text).Value });
            left.Enabled = run.Enabled = false;
            Tell("Running, for some seconds.", Theme.Text);
            string error = null;
            VehiclePass[] found = null;
            try
            {
                found = await Task.Run(() => traffic.Run(model, depths, temperatures));
            }
            catch (InvalidOperationException e)
            {
                error = e.Message;
            }
            if (IsDisposed) return;
            left.Enabled = run.Enabled = true;
            if (error == null) ShowResults(found);
            else Tell(error, Theme.Load);
        }

        private void ShowResults(VehiclePass[] found)
        {
            results = found;
            double asphalt = found.Sum(p => p.Vehicle.PerDay * p.AsphaltDamage), ground = found.Sum(p => p.Vehicle.PerDay * p.GroundDamage);
            isShowing = true;
            for (int i = 0; i < found.Length; i++)
            {
                var (cells, p) = (vehicles.Rows[i].Cells, found[i]);
                cells[Inputs].Value = Text(p.AsphaltWheels, "G3");
                cells[Inputs + 1].Value = Text(100 * p.Vehicle.PerDay * p.AsphaltDamage / asphalt, "F1");
                cells[Inputs + 2].Value = Text(100 * p.Vehicle.PerDay * p.GroundDamage / ground, "F1");
            }
            isShowing = false;
            save.Enabled = show.Enabled = true;
            Draw();

            var lines = new List<string>();
            if (!double.IsNaN(asphalt)) lines.Add($"Asphalt: {Years(asphalt)} until it cracks, if every day has this temperature and traffic");
            if (!double.IsNaN(ground)) lines.Add($"Ground: {Years(ground)}");
            if (double.IsNaN(asphalt) || double.IsNaN(ground)) lines.Add("Give k1 and k2 under Pavement life for the damage of the asphalt and of the ground.");
            if (model.Materials.All(m => m.Relaxation.Length == 0)) lines.Add("Speed and temperature change nothing here: the asphalt has no relaxation terms.");
            Tell(string.Join("\n", lines), Theme.Text);

            static string Text(double v, string format) => double.IsFinite(v) ? v.ToString(format) : "-";
            static string Years(double perDay) => 1 / perDay / 365 is var years && years > 999 ? "more than 999 years" : $"{years:G3} years";
        }

        private void Draw()
        {
            int i = vehicles.CurrentRow?.Index ?? -1;
            if (results == null || i < 0 || i >= results.Length)
            {
                chart.Display("", Array.Empty<(double, double)>());
                return;
            }
            var p = results[i];
            var (what, strain) = show.SelectedIndex switch { 0 => ("Tension across the road", p.Across), 1 => ("Tension along the road", p.Along), _ => ("Compression of the ground", p.Ground) };
            chart.Display($"{what}, microstrain, while it passes", p.Distances.Select((x, k) => (x, strain[k] * 1e6)).ToArray());
        }
    }
}
