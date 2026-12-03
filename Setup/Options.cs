// Command-line options of the setup program (no Windows dependency, testable).
using System;

namespace ObjExporterSetup
{
    internal enum SetupAction { None, InstallUser, InstallMachine, Remove, RemoveMachine }

    internal sealed class Options
    {
        public SetupAction Action = SetupAction.None;
        public bool Silent;
        public bool Elevated;     // internal: this is the administrator copy started by the normal copy
        public string ResultFile; // internal: where the administrator copy leaves its message for the normal copy
        public bool Help;
        public string Error;

        public const string Usage =
            "NavisworksExportToOBJ_Setup.exe  [option]\r\n\r\n" +
            "No option      show the setup window (3 buttons)\r\n" +
            "/user          install for the current user      (%APPDATA%\\Autodesk\\ApplicationPlugins)\r\n" +
            "/machine       install for all users             (C:\\ProgramData\\Autodesk\\ApplicationPlugins)\r\n" +
            "               asks for administrator permission when needed\r\n" +
            "/remove        remove the current-user copy and the all-users copy\r\n" +
            "               (asks for administrator permission only if an all-users copy exists)\r\n" +
            "/removemachine remove only the all-users copy (asks for administrator permission when needed)\r\n" +
            "/silent        no windows or questions; the result is the exit code\r\n" +
            "               0 = done, 1 = failed, 2 = cancelled / permission refused\r\n\r\n" +
            "From cmd use  start /wait NavisworksExportToOBJ_Setup.exe /user /silent  to wait for the result.\r\n" +
            "A log of the last run is written to %TEMP%\\NavisworksExportToOBJ_Setup.log";

        public static Options Parse(string[] args)
        {
            var o = new Options();
            foreach (string raw in args)
            {
                string flag = raw.Trim();
                while (flag.StartsWith("/") || flag.StartsWith("-")) flag = flag.Substring(1);
                if (flag.Length == 0) continue;
                string lower = flag.ToLowerInvariant();

                if (lower.StartsWith("result:") || lower.StartsWith("result="))
                {
                    o.ResultFile = flag.Substring(7);
                    continue;
                }

                switch (lower)
                {
                    case "user": o.Choose(SetupAction.InstallUser, raw); break;
                    case "machine": case "allusers": o.Choose(SetupAction.InstallMachine, raw); break;
                    case "remove": o.Choose(SetupAction.Remove, raw); break;
                    case "removemachine": o.Choose(SetupAction.RemoveMachine, raw); break;
                    case "silent": case "quiet": o.Silent = true; break;
                    case "elevated": o.Elevated = true; break;
                    case "?": case "h": case "help": o.Help = true; break;
                    default: if (o.Error == null) o.Error = "Unknown option: " + raw; break;
                }
            }
            return o;
        }

        private void Choose(SetupAction a, string raw)
        {
            if (Action != SetupAction.None && Action != a)
            {
                if (Error == null) Error = "Choose only one of /user, /machine, /remove, /removemachine (found: " + raw + ").";
                return;
            }
            Action = a;
        }
    }
}
