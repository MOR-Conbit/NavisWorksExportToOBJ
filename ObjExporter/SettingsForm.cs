// The "Export setup" dialog. Plain WinForms, built in code, auto-sized (no pixel constants).
using System;
using System.Drawing;
using System.Windows.Forms;

namespace ObjExporterPlugin
{
    internal sealed class SettingsForm : Form
    {
        private sealed class Choice
        {
            public string Text;
            public string Unit;
            public int Decimals;
            public override string ToString() { return Text; }
        }

        // General
        private readonly CheckBox _zToY = MakeCheck("Convert Z-axis to Y-axis");
        private readonly ComboBox _units = MakeCombo();
        private readonly ComboBox _accuracy = MakeCombo();
        private readonly CheckBox _sectioning = MakeCheck("Including sectioning export");
        private readonly CheckBox _colors = MakeCheck("Include model colors in export");
        // Export optimization
        private readonly CheckBox _faster = MakeCheck("Faster geometry verification");
        private readonly CheckBox _normals = MakeCheck("Export vertex normals");
        private readonly CheckBox _dupes = MakeCheck("Remove duplicate geometry");
        // Developer
        private readonly CheckBox _native = MakeCheck("Use Navisworks enumeration");
        private readonly CheckBox _log = MakeCheck("Write progress log");
        private readonly CheckBox _diag = MakeCheck("Write section diagnostics on empty exports");
        private readonly CheckBox _flip = MakeCheck("Flip section exclusion side");
        private readonly CheckBox _detailed = MakeCheck("Detailed export summary");

        private readonly ToolTip _tip = new ToolTip();
        private readonly Button _ok = new Button();
        private readonly Button _cancel = new Button();
        private readonly Button _reset = new Button();

        /// <summary>The settings chosen by the user (set when OK is pressed).</summary>
        public ExportSettings Result { get; private set; }

        public SettingsForm(ExportSettings current)
        {
            Text = "Export setup";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterScreen;
            Font = SystemFonts.MessageBoxFont;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            Padding = new Padding(12);

            _tip.AutoPopDelay = 30000;
            _tip.InitialDelay = 400;
            _tip.ReshowDelay = 200;
            _tip.ShowAlways = true;

            _units.Items.Add(new Choice { Text = "Same as Navisworks model (no scaling)", Unit = "" });
            foreach (string n in UnitTable.Names) _units.Items.Add(new Choice { Text = n, Unit = n });
            foreach (int d in ExportSettings.AccuracyChoices)
                _accuracy.Items.Add(new Choice { Text = ExportSettings.AccuracyText(d), Decimals = d });
            _units.Width = Font.Height * 19;
            _accuracy.Width = Font.Height * 19;

            AddTips();

            // ---- General
            var combos = new TableLayoutPanel
            {
                AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 2, Margin = new Padding(0)
            };
            combos.Controls.Add(MakeLabel("Export units"), 0, 0);
            combos.Controls.Add(_units, 1, 0);
            combos.Controls.Add(MakeLabel("Export accuracy"), 0, 1);
            combos.Controls.Add(_accuracy, 1, 1);

            GroupBox general = MakeGroup("General", _zToY, combos, _sectioning, _colors);

            // ---- Export optimization
            var warning = new Label
            {
                Text = "Warning: verify the export afterwards to check that nothing was missed.",
                AutoSize = true,
                MaximumSize = new Size(Font.Height * 26, 0),
                ForeColor = Color.Firebrick,
                Margin = new Padding(Font.Height + 8, 0, 3, 6)
            };
            GroupBox optimization = MakeGroup("Export optimization", _faster, warning, _normals, _dupes);

            // ---- Developer
            GroupBox developer = MakeGroup("Developer", _native, _log, _diag, _flip, _detailed);

            // ---- Buttons
            _ok.Text = "OK";
            _ok.DialogResult = DialogResult.OK;
            _cancel.Text = "Cancel";
            _cancel.DialogResult = DialogResult.Cancel;
            _reset.Text = "Reset to defaults";
            foreach (Button b in new[] { _ok, _cancel, _reset })
            {
                b.AutoSize = true;
                b.AutoSizeMode = AutoSizeMode.GrowAndShrink;
                b.MinimumSize = new Size(Font.Height * 5, 0);
                b.Padding = new Padding(6, 1, 6, 1);
            }
            _ok.Click += delegate { Result = ReadControls(); };
            _reset.Click += delegate { ShowSettings(new ExportSettings()); };
            AcceptButton = _ok;
            CancelButton = _cancel;

            var buttons = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.RightToLeft,
                WrapContents = false,
                AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Dock = DockStyle.Fill,
                Margin = new Padding(0, 4, 0, 0)
            };
            buttons.Controls.Add(_ok);       // rightmost
            buttons.Controls.Add(_cancel);
            buttons.Controls.Add(_reset);    // leftmost

            var root = new TableLayoutPanel
            {
                AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 1, Dock = DockStyle.Fill
            };
            root.Controls.Add(general);
            root.Controls.Add(optimization);
            root.Controls.Add(developer);
            root.Controls.Add(buttons);
            Controls.Add(root);

            ShowSettings(current);
        }

        // ------------------------------------------------------------------ values <-> controls

        private void ShowSettings(ExportSettings s)
        {
            _zToY.Checked = s.ConvertZToY;
            _sectioning.Checked = s.IncludeSectioning;
            _colors.Checked = s.IncludeModelColors;
            _detailed.Checked = s.DetailedSummary;
            _faster.Checked = s.FasterGeometryVerification;
            _normals.Checked = s.ExportNormals;
            _dupes.Checked = s.RemoveDuplicateGeometry;
            _native.Checked = s.UseNavisworksEnumeration;
            _log.Checked = s.WriteProgressLog;
            _diag.Checked = s.WriteSectionDiagnostics;
            _flip.Checked = s.FlipSectionSide;

            _units.SelectedIndex = 0;
            for (int i = 0; i < _units.Items.Count; i++)
                if (((Choice)_units.Items[i]).Unit == s.ExportUnit) { _units.SelectedIndex = i; break; }

            _accuracy.SelectedIndex = 0;
            for (int i = 0; i < _accuracy.Items.Count; i++)
                if (((Choice)_accuracy.Items[i]).Decimals == s.AccuracyDecimals) { _accuracy.SelectedIndex = i; break; }
        }

        private ExportSettings ReadControls()
        {
            var s = new ExportSettings();
            s.ConvertZToY = _zToY.Checked;
            s.IncludeSectioning = _sectioning.Checked;
            s.IncludeModelColors = _colors.Checked;
            s.DetailedSummary = _detailed.Checked;
            s.FasterGeometryVerification = _faster.Checked;
            s.ExportNormals = _normals.Checked;
            s.RemoveDuplicateGeometry = _dupes.Checked;
            s.UseNavisworksEnumeration = _native.Checked;
            s.WriteProgressLog = _log.Checked;
            s.WriteSectionDiagnostics = _diag.Checked;
            s.FlipSectionSide = _flip.Checked;
            s.ExportUnit = ((Choice)_units.SelectedItem).Unit;
            s.AccuracyDecimals = ((Choice)_accuracy.SelectedItem).Decimals;
            return s;
        }

        // ------------------------------------------------------------------ tooltips

        private void AddTips()
        {
            _tip.SetToolTip(_zToY,
                "Rotates the model from Navisworks' Z-up orientation to Y-up (x, y, z become x, z, -y).\n" +
                "Leave off to keep the axes as they are in Navisworks.");
            _tip.SetToolTip(_units,
                "The unit the OBJ is scaled to. If you import the file using this unit, the model keeps its real size\n" +
                "(for example a model in meters exported as Millimeters is scaled by 1000).\n" +
                "'Same as Navisworks model' leaves the coordinates unscaled.");
            _tip.SetToolTip(_accuracy,
                "Coordinates are rounded to this step, in the export unit, and points that become identical are merged.\n" +
                "Fewer decimals give a smaller file. 'All decimals' keeps full precision.");
            _tip.SetToolTip(_colors,
                "On: the colors of the Navisworks model are written to the .mtl file, so the importing program shows them.\n" +
                "Off: no colors are exported (no .mtl file); the importing program uses its own appearance.");
            _tip.SetToolTip(_sectioning,
                "On: only what is inside the active section planes / section box is exported.\n" +
                "Off: sectioning is ignored.");
            _tip.SetToolTip(_faster,
                "Skips whole branches of the model tree that lie completely outside the section.\n" +
                "Much faster on large models. Verify the export afterwards to check that nothing was missed.");
            _tip.SetToolTip(_normals,
                "Vertex normals make the file larger. Turning this off lowers the file size,\n" +
                "but not all programs are able to import an OBJ file without normals.");
            _tip.SetToolTip(_dupes,
                "Skips triangles that are exact copies of an earlier triangle (same three points, same orientation),\n" +
                "for example geometry that exists twice in the model.");

            _tip.SetToolTip(_native,
                "For testing only. Lets Navisworks enumerate the model tree itself,\n" +
                "which will likely cause significantly longer export times.");
            _tip.SetToolTip(_log,
                "Writes a progress log with timings to:\n" + ExportSettings.ProgressLogPath + "\n" +
                "(overwritten at every export)");
            _tip.SetToolTip(_diag,
                "Only when an export with an active section comes out empty (nothing left after sectioning):\n" +
                "saves the raw section data that Navisworks reports to '<export name>.sections.json',\n" +
                "in the same folder as the exported OBJ file. Nothing is written when the export contains geometry.");
            _tip.SetToolTip(_flip,
                "Off (standard): the side of section PLANES that is kept matches what Navisworks shows.\n" +
                "Switch on to reverse it - only needed if the export contains the part that Navisworks cuts away.\n" +
                "Has no effect on a section box.");
            _tip.SetToolTip(_detailed,
                "On: the message after the export shows all details (times, counts, removed triangles).\n" +
                "Off: it only shows the number of triangles and where the file was saved.");
            _tip.SetToolTip(_ok,
                "Saves your choices to:\n" + ExportSettings.UserDefaultsPath);
        }

        // ------------------------------------------------------------------ layout helpers

        private static CheckBox MakeCheck(string text)
        {
            return new CheckBox { Text = text, AutoSize = true, Margin = new Padding(3, 4, 3, 4) };
        }

        private static ComboBox MakeCombo()
        {
            var c = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Margin = new Padding(3, 3, 3, 3) };
            return c;
        }

        private static Label MakeLabel(string text)
        {
            return new Label
            {
                Text = text, AutoSize = true, Anchor = AnchorStyles.Left,
                Margin = new Padding(3, 3, 12, 3), TextAlign = ContentAlignment.MiddleLeft
            };
        }

        private static GroupBox MakeGroup(string title, params Control[] rows)
        {
            var gb = new GroupBox
            {
                Text = title, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Dock = DockStyle.Fill, Padding = new Padding(8, 4, 8, 8), Margin = new Padding(0, 0, 0, 8)
            };
            var flow = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.TopDown, WrapContents = false,
                AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Fill
            };
            foreach (Control c in rows) flow.Controls.Add(c);
            gb.Controls.Add(flow);
            return gb;
        }
    }
}
