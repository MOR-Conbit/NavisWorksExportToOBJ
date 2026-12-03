// The Windows-specific parts: administrator check, UAC prompt, process list, message boxes, log.
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Windows.Forms;

namespace ObjExporterSetup
{
    internal sealed class WinEnv : ISetupEnv
    {
        public string UserRoot
        {
            get
            {
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                                    "Autodesk", "ApplicationPlugins");
            }
        }

        public string MachineRoot
        {
            get
            {
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                                    "Autodesk", "ApplicationPlugins");
            }
        }

        /// <summary>True only when this process is running elevated (an administrator account that has not
        /// been through the UAC prompt is NOT an administrator here, which is what we want).</summary>
        public bool IsAdmin
        {
            get
            {
                using (WindowsIdentity id = WindowsIdentity.GetCurrent())
                    return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
            }
        }

        public bool NavisworksRunning
        {
            get
            {
                try { return Process.GetProcessesByName("Roamer").Length > 0; }   // Navisworks Manage / Simulate
                catch { return false; }
            }
        }

        public Stream OpenBundleZip()
        {
            Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("bundle.zip");
            if (s == null) throw new InvalidOperationException("The installer data (bundle.zip) is missing from this program. Rebuild the solution.");
            return s;
        }

        /// <summary>Starts this program again with the "runas" verb (UAC prompt) and waits for it.</summary>
        public ElevatedResult RunElevated(string arguments)
        {
            string resultFile = Path.Combine(Path.GetTempPath(), "NavisworksExportToOBJ_Setup_" + Guid.NewGuid().ToString("N") + ".result");

            var psi = new ProcessStartInfo
            {
                FileName = Assembly.GetExecutingAssembly().Location,
                Arguments = arguments + " /result:\"" + resultFile + "\"",
                UseShellExecute = true,
                Verb = "runas"
            };

            try
            {
                using (Process p = Process.Start(psi))
                {
                    p.WaitForExit();
                    return new ElevatedResult { Code = p.ExitCode, Message = ReadResult(resultFile) };
                }
            }
            catch (Win32Exception ex)
            {
                if (ex.NativeErrorCode == 1223)   // ERROR_CANCELLED: the user pressed No in the UAC prompt
                    return new ElevatedResult { Code = Exit.Declined };
                return new ElevatedResult { Code = Exit.Failed, Message = "The administrator copy could not be started: " + ex.Message };
            }
            finally
            {
                try { if (File.Exists(resultFile)) File.Delete(resultFile); } catch { }
            }
        }

        private static string ReadResult(string path)
        {
            try
            {
                if (!File.Exists(path)) return null;
                string t = File.ReadAllText(path);
                int bar = t.IndexOf('|');
                return bar >= 0 ? t.Substring(bar + 1) : t;
            }
            catch { return null; }
        }
    }

    internal sealed class MessageBoxUi : ISetupUi
    {
        private const string Title = "Navisworks Export to OBJ - Setup";
        private readonly IWin32Window _owner;

        public MessageBoxUi(IWin32Window owner) { _owner = owner; }

        public Answer Ask(string text, bool allowCancel)
        {
            DialogResult r = MessageBox.Show(_owner, text, Title,
                allowCancel ? MessageBoxButtons.YesNoCancel : MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (r == DialogResult.Yes) return Answer.Yes;
            if (r == DialogResult.No) return Answer.No;
            return Answer.Cancel;
        }

        public void Info(string text)
        {
            MessageBox.Show(_owner, text, Title, MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        public void Error(string text)
        {
            MessageBox.Show(_owner, text + "\n\nA log is written to:\n" + SetupLog.Path, Title, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    /// <summary>The administrator copy has no window: it leaves its message for the normal copy in a file.</summary>
    internal sealed class ResultFileUi : ISetupUi
    {
        private readonly string _path;
        public ResultFileUi(string path) { _path = path; }
        public Answer Ask(string text, bool allowCancel) { return Answer.No; }
        public void Info(string text) { Write("OK|" + text); }
        public void Error(string text) { Write("ERR|" + text); }
        private void Write(string t) { try { File.WriteAllText(_path, t); } catch { } }
    }

    internal sealed class SilentUi : ISetupUi
    {
        public Answer Ask(string text, bool allowCancel) { return Answer.No; }
        public void Info(string text) { }
        public void Error(string text) { }
    }

    /// <summary>%TEMP%\NavisworksExportToOBJ_Setup.log - what the last runs did (useful for /silent runs).</summary>
    internal static class SetupLog
    {
        public static readonly string Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "NavisworksExportToOBJ_Setup.log");

        public static void Write(string line)
        {
            try
            {
                if (File.Exists(Path) && new FileInfo(Path).Length > 200000) File.Delete(Path);
                File.AppendAllText(Path, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + line + "\r\n");
            }
            catch { /* logging must never break the setup */ }
        }
    }

    internal static class Shield
    {
        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern IntPtr SendMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        private const uint BCM_SETSHIELD = 0x160C;

        /// <summary>Shows or hides the UAC shield on a button (Windows only; harmless elsewhere).</summary>
        public static void Set(Button b, bool on)
        {
            try
            {
                b.FlatStyle = FlatStyle.System;
                SendMessage(b.Handle, BCM_SETSHIELD, IntPtr.Zero, on ? (IntPtr)1 : IntPtr.Zero);
            }
            catch { }
        }
    }
}
