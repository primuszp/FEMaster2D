using System;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using FEMaster.Core;
using FEMaster.Form.Drawing;

namespace FEMaster.Form
{
    public partial class MainForm : System.Windows.Forms.Form
    {
        private readonly Scene scene;
        private readonly MeshEntity meshEntity;
        private readonly ModelEditor editor = new ModelEditor();

        private Model model => editor.Model;

        public MainForm()
        {
            InitializeComponent();

            scene = new Scene(viewport);
            scene.Attach(meshEntity = new MeshEntity(model));
            InitializeEditor();
            scene.Attach(new Crosshair());
        }

        #region File Menu

        private void OnSaveImageAsClick(object sender, EventArgs e)
        {
            using (var dialog = new SaveFileDialog())
            {
                dialog.Title = "Save Image As";
                dialog.Filter = "PNG Files|*.png|JPEG Files|*.jpg|BMP Files|*.bmp|TIFF Files|*.tiff|All Files|*.*";
                dialog.FilterIndex = 1;

                if (dialog.ShowDialog() != DialogResult.OK) return;

                var format = dialog.FilterIndex switch { 1 => ImageFormat.Png, 2 => ImageFormat.Jpeg, 4 => ImageFormat.Tiff, _ => ImageFormat.Bmp };
                using (var bmp = new System.Drawing.Bitmap(viewport.Width, viewport.Height))
                {
                    viewport.DrawToBitmap(bmp, viewport.ClientRectangle);
                    TryWrite(() => { using (var file = File.Create(dialog.FileName)) bmp.Save(file, format); });
                }
            }
        }

        private void OnOpenClick(object sender, EventArgs e)
        {
            if (!ConfirmDiscard()) return;

            using (var dialog = new OpenFileDialog())
            {
                dialog.Title = "Open FEM file";
                dialog.Filter = FileFilter;

                if (dialog.ShowDialog() == DialogResult.OK) OpenFile(dialog.FileName);
            }
        }

        private void OnExitClick(object sender, EventArgs e) => Close();

        #endregion

        #region Analyse Menu

        private async void OnAnalyseClick(object sender, EventArgs e)
        {
            var m = model;
            string message = "Analysis failed";

            SetAnalysisRunning(true);
            try
            {
                await Task.Run(() => m.Analyse());
                message = $"Analysis complete - {m.ElementsNo} elements, {m.NodesNo} nodes";
                if (m.Failure != null)
                {
                    message = m.Failure;
                    MessageBox.Show(message, "Analysis", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
                if (m != model) message = "The model was changed during the analysis. Run it again to see results.";
                else meshEntity.AutoScaleDeformationZoom(Math.Max(viewport.Width, viewport.Height) / viewport.Zoom);
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message, "Analysis Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                SetAnalysisRunning(false);
                UpdateUi();
                properties.Grid.Refresh(); // shows results too
                scene.Invalidate();
                statusLabel.Text = message;
            }
        }

        private void SetAnalysisRunning(bool running)
        {
            isAnalysing                        = running;
            timeSlider.Enabled                 = !running;
            runButton.Enabled = analyseMenuItem.Enabled = !running;
            progressBar.Visible                = running;
            progressBar.MarqueeAnimationSpeed  = running ? 30 : 0;
            statusLabel.Text                   = running ? "Analysing..." : "Ready";
            Cursor                             = running ? Cursors.WaitCursor : Cursors.Default;
            statusStrip.Refresh();
        }

        private void OnRefineMeshClick(object sender, EventArgs e)
        {
            editTool.Try(editor.RefineMesh);
        }

        private void OnDefZoomClick(object sender, EventArgs e)
        {
            var input = ValueDialog.Ask(this, "Deformation zoom", ("Zoom factor", meshEntity.DeformationZoom));
            if (input == null) return;
            meshEntity.DeformationZoom = input[0];
            scene.Invalidate();
        }

        #endregion

        #region Show Menu

        private void OnShowMenuOpening(object sender, EventArgs e)
        {
            showModelMenuItem.Checked = meshEntity.ShowUndeformed;
            showDeformedMenuItem.Checked = meshEntity.ShowDeformed;
            showNodeNumbersMenuItem.Checked = meshEntity.ShowNodeNumbers;
            showEdgesMenuItem.Checked = meshEntity.ShowElementEdges;

            foreach (var item in showMenu.DropDownItems.OfType<ToolStripMenuItem>())
                if (item.Tag is ResultType type) item.Checked = meshEntity.ShowResult == type;
        }

        private void OnShowResultClick(object sender, EventArgs e)
        {
            if (sender == showModelMenuItem)
                meshEntity.ShowUndeformed = !meshEntity.ShowUndeformed;
            else if (sender == showDeformedMenuItem)
                meshEntity.ShowDeformed = !meshEntity.ShowDeformed;
            else if (sender == showNodeNumbersMenuItem)
                meshEntity.ShowNodeNumbers = !meshEntity.ShowNodeNumbers;
            else if (sender == showEdgesMenuItem)
                meshEntity.ShowElementEdges = !meshEntity.ShowElementEdges;
            else if (((ToolStripItem)sender).Tag is ResultType type)
            {
                meshEntity.ShowResult = type;
                UpdateNames();
            }

            scene.Invalidate();
        }

        #endregion

        #region Results Menu

        private void OnShowReportClick(object sender, EventArgs e)
        {
            if (!model.HasResults) return;

            using (var form = new System.Windows.Forms.Form())
            {
                form.Text = "Analysis Report";
                form.Size = new System.Drawing.Size(700, 500);
                form.StartPosition = FormStartPosition.CenterParent;
                Theme.DarkTitleBar(form);

                var textBox = new System.Windows.Forms.TextBox
                {
                    Dock = DockStyle.Fill,
                    Multiline = true,
                    ScrollBars = ScrollBars.Both,
                    ReadOnly = true,
                    Font = new System.Drawing.Font("Consolas", 10),
                    BackColor = Theme.Panel,
                    ForeColor = Theme.Text,
                    WordWrap = false,
                    Text = model.Report()
                };

                form.Controls.Add(textBox);
                form.ShowDialog(this);
            }
        }

        #endregion

        #region Private Helpers

        /// <param name="size">Shows no more than this much from the axis and from the top.</param>
        private void FitToView(double size = double.PositiveInfinity)
        {
            var points = model.Nodes.Select(n => (n.X, n.Y)).Concat(model.Contours.SelectMany(c => c)).ToList();

            // an empty drawing starts with a 100 x 100 area
            double xMin = 0, xMax = 100, yMin = 0, yMax = 100;
            if (points.Count > 0)
            {
                xMin = points.Min(p => p.X); xMax = points.Max(p => p.X);
                yMin = points.Min(p => p.Y); yMax = points.Max(p => p.Y);
            }

            if (model.ProblemType == ProblemTypes.Axisymmetric) xMin = Math.Min(xMin, 0); // keep the axis in view
            xMax = Math.Min(xMax, xMin + size);
            yMin = Math.Max(yMin, yMax - size);

            double w = xMax - xMin;
            double h = yMax - yMin;
            if (w < double.Epsilon || h < double.Epsilon) return;

            const double margin = 0.1;
            double scale = (1 - 2 * margin) * Math.Min(viewport.Width / w, viewport.Height / h);
            if (scale > 0) viewport.Show((xMin + xMax) / 2, (yMin + yMax) / 2, scale); // a minimized window has no size
        }

        #endregion
    }
}
