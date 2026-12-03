using System;
using System.Windows.Forms;

namespace ObjExporterSetup
{
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            Options o = Options.Parse(args);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            try
            {
                if (o.Error != null || o.Help)
                {
                    if (!o.Silent)
                        MessageBox.Show((o.Error != null ? o.Error + "\r\n\r\n" : "") + Options.Usage,
                                        "Navisworks Export to OBJ - Setup",
                                        MessageBoxButtons.OK, o.Error != null ? MessageBoxIcon.Warning : MessageBoxIcon.Information);
                    return o.Error != null ? Exit.Failed : Exit.Ok;
                }

                var env = new WinEnv();
                Action<string> log = SetupLog.Write;

                if (o.Action == SetupAction.None)
                {
                    if (o.Silent) return Exit.Ok;   // nothing to do without a window
                    using (var form = new SetupForm(env, log)) Application.Run(form);
                    return Exit.Ok;
                }

                ISetupUi ui;
                if (o.ResultFile != null) ui = new ResultFileUi(o.ResultFile);   // administrator copy: no window
                else if (o.Silent) ui = new SilentUi();
                else ui = new MessageBoxUi(null);

                return new SetupController(env, ui, log, o.Silent, o.Elevated).Run(o.Action);
            }
            catch (Exception ex)
            {
                SetupLog.Write("unexpected error: " + ex);
                if (!o.Silent && o.ResultFile == null)
                    MessageBox.Show("Unexpected error:\n\n" + ex.Message + "\n\nA log is written to:\n" + SetupLog.Path,
                                    "Navisworks Export to OBJ - Setup", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return Exit.Failed;
            }
        }
    }
}
