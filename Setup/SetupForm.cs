// The setup window: three buttons and two status lines.
using System;
using System.Drawing;
using System.Windows.Forms;

namespace ObjExporterSetup
{
    internal sealed class SetupForm : Form
    {
        private readonly ISetupEnv _env;
        private readonly Action<string> _log;
        private readonly Label _userStatus = new Label();
        private readonly Label _machineStatus = new Label();
        private readonly Button _btnUser = new Button();
        private readonly Button _btnMachine = new Button();
        private readonly Button _btnRemove = new Button();
        private readonly ToolTip _tip = new ToolTip();

        private readonly Func<IWin32Window, ISetupUi> _uiFactory;

        public SetupForm(ISetupEnv env, Action<string> log, Func<IWin32Window, ISetupUi> uiFactory = null)
        {
            _env = env;
            _log = log;
            _uiFactory = uiFactory ?? (owner => new MessageBoxUi(owner));

            Text = "Navisworks Export to OBJ - Setup";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            Font = SystemFonts.MessageBoxFont;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            Padding = new Padding(14);

            var heading = new Label
            {
                Text = "Install or remove the Navisworks plugin \"Export to OBJ\".",
                AutoSize = true,
                Margin = new Padding(3, 3, 3, 10)
            };
            foreach (Label l in new[] { _userStatus, _machineStatus })
            {
                l.AutoSize = true;
                l.Margin = new Padding(3, 1, 3, 1);
            }
            _machineStatus.Margin = new Padding(3, 1, 3, 12);

            Configure(_btnUser, "Install for current user");
            Configure(_btnMachine, "Install for all users");
            Configure(_btnRemove, "Remove (current user and all users)");

            _btnUser.Click += delegate { Run(c => c.InstallForUser()); };
            _btnMachine.Click += delegate { Run(c => c.InstallForAllUsers()); };
            _btnRemove.Click += delegate { Run(c => c.Remove()); };

            _tip.SetToolTip(_btnUser, "Installs into:\n" + BundleInstaller.BundlePath(_env.UserRoot) + "\n(no administrator rights needed)");
            _tip.SetToolTip(_btnMachine, "Installs into:\n" + BundleInstaller.BundlePath(_env.MachineRoot) + "\n(asks for administrator permission)");
            _tip.SetToolTip(_btnRemove, "Removes the current-user copy and the all-users copy.\nAdministrator permission is only asked for when an all-users copy exists.");

            var root = new TableLayoutPanel
            {
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 1,
                Dock = DockStyle.Fill
            };
            root.Controls.Add(heading);
            root.Controls.Add(_userStatus);
            root.Controls.Add(_machineStatus);
            root.Controls.Add(_btnUser);
            root.Controls.Add(_btnMachine);
            root.Controls.Add(_btnRemove);
            Controls.Add(root);

            RefreshStatus();
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            RefreshStatus();   // the shield needs the window handles
        }

        private void Configure(Button b, string text)
        {
            b.Text = text;
            b.AutoSize = true;
            b.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            b.Dock = DockStyle.Fill;
            b.MinimumSize = new Size(Font.Height * 24, Font.Height * 2 + 8);
            b.Margin = new Padding(3, 4, 3, 4);
            b.FlatStyle = FlatStyle.System;
        }

        private void RefreshStatus()
        {
            bool user = BundleInstaller.IsInstalled(_env.UserRoot);
            bool machine = BundleInstaller.IsInstalled(_env.MachineRoot);
            _userStatus.Text = "Installed for current user:  " + (user ? "yes" : "no");
            _machineStatus.Text = "Installed for all users:  " + (machine ? "yes" : "no");

            // UAC shield: all-users install always needs it; remove only when an all-users copy exists
            Shield.Set(_btnMachine, !_env.IsAdmin);
            Shield.Set(_btnRemove, machine && !_env.IsAdmin);
        }

        private void Run(Func<SetupController, int> action)
        {
            bool closeWindow = false;
            SetBusy(true);
            try
            {
                var controller = new SetupController(_env, _uiFactory(this), _log, false, false);
                int code = action(controller);

                // Close after an install/removal that really happened. Stay open when it failed, was declined
                // or cancelled (also the "Navisworks is running" question), or when there was nothing to do.
                closeWindow = code == Exit.Ok && controller.Changed;
            }
            catch (Exception ex)
            {
                _log("unexpected error: " + ex);
                MessageBox.Show(this, "Unexpected error:\n\n" + ex.Message + "\n\nA log is written to:\n" + SetupLog.Path,
                                Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                SetBusy(false);
                RefreshStatus();
            }

            if (closeWindow) Close();
        }

        private void SetBusy(bool busy)
        {
            UseWaitCursor = busy;
            _btnUser.Enabled = !busy;
            _btnMachine.Enabled = !busy;
            _btnRemove.Enabled = !busy;
        }
    }
}
