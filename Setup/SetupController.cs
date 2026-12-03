// The decisions of the setup program: what to ask, when to ask for administrator rights, what to remove.
// Everything Windows-specific (UAC, process list, windows) sits behind two small interfaces so this
// can be tested.
using System;
using System.Collections.Generic;
using System.IO;

namespace ObjExporterSetup
{
    internal enum Answer { Yes, No, Cancel }

    internal static class Exit
    {
        public const int Ok = 0;
        public const int Failed = 1;
        public const int Declined = 2;   // the user said no, or refused the administrator prompt
    }

    internal sealed class ElevatedResult
    {
        public int Code;
        public string Message;   // what the administrator copy wants to tell the user (may be null)
    }

    internal interface ISetupUi
    {
        Answer Ask(string text, bool allowCancel);
        void Info(string text);
        void Error(string text);
    }

    internal interface ISetupEnv
    {
        string UserRoot { get; }      // %APPDATA%\Autodesk\ApplicationPlugins
        string MachineRoot { get; }   // C:\ProgramData\Autodesk\ApplicationPlugins
        bool IsAdmin { get; }
        bool NavisworksRunning { get; }
        /// <summary>Starts this program again with administrator rights, waits for it and returns its result.</summary>
        ElevatedResult RunElevated(string arguments);
        Stream OpenBundleZip();
    }

    internal sealed class SetupController
    {
        private readonly ISetupEnv _env;
        private readonly ISetupUi _ui;
        private readonly Action<string> _log;
        private readonly bool _silent;
        private readonly bool _elevated;   // true = this is the administrator copy started by the normal copy

        /// <summary>True once an installation or removal has really been carried out (the window uses this to close itself).</summary>
        public bool Changed { get; private set; }

        public SetupController(ISetupEnv env, ISetupUi ui, Action<string> log, bool silent, bool elevated)
        {
            _env = env;
            _ui = ui;
            _log = log ?? delegate { };
            _silent = silent;
            _elevated = elevated;
        }

        public int Run(SetupAction action)
        {
            _log("action: " + action + (_silent ? " (silent)" : "") + (_elevated ? " (elevated copy)" : "") +
                 ", admin: " + _env.IsAdmin);
            switch (action)
            {
                case SetupAction.InstallUser: return InstallForUser();
                case SetupAction.InstallMachine: return InstallForAllUsers();
                case SetupAction.Remove: return Remove();
                case SetupAction.RemoveMachine: return RemoveForAllUsersOnly();
                default: return Exit.Ok;
            }
        }

        // ------------------------------------------------------------------ install

        public int InstallForUser()
        {
            if (!_silent)
            {
                if (!NavisworksClosedOrIgnored()) return Exit.Declined;

                if (BundleInstaller.IsInstalled(_env.MachineRoot))
                {
                    Answer a = _ui.Ask(
                        "The plugin is also installed for all users:\n" + BundleInstaller.BundlePath(_env.MachineRoot) +
                        "\n\nWith both installed, Navisworks loads the plugin twice.\n" +
                        "Install for the current user anyway?\n\n" +
                        "(To avoid this, answer No and use \"Remove (current user and all users)\" first.)", false);
                    if (a != Answer.Yes) return Exit.Declined;
                }
            }
            return DoInstall(_env.UserRoot, "the current user");
        }

        public int InstallForAllUsers()
        {
            if (!_elevated)
            {
                // The normal copy asks first (as the real user), because only it can see - and remove - the
                // current user's own copy; an administrator copy may belong to a different account.
                if (!_silent)
                {
                    if (!NavisworksClosedOrIgnored()) return Exit.Declined;

                    if (BundleInstaller.IsInstalled(_env.UserRoot))
                    {
                        Answer a = _ui.Ask(
                            "The plugin is also installed for the current user:\n" + BundleInstaller.BundlePath(_env.UserRoot) +
                            "\n\nWith both installed, Navisworks loads the plugin twice.\n" +
                            "Remove the current-user copy now?\n\n" +
                            "Yes = remove it     No = keep it     Cancel = stop", true);
                        if (a == Answer.Cancel) return Exit.Declined;
                        if (a == Answer.Yes)
                        {
                            string err = TryRemove(_env.UserRoot, "the current user");
                            if (err != null) { _ui.Error(err); return Exit.Failed; }
                        }
                    }
                }

                if (!_env.IsAdmin)
                    return ReportElevated(Elevate("/machine"), "all users");
            }
            else if (!_env.IsAdmin)
            {
                return Fail("Administrator rights could not be obtained.");
            }

            return DoInstall(_env.MachineRoot, "all users");
        }

        // ------------------------------------------------------------------ remove

        /// <summary>Removes the current-user copy and the all-users copy.</summary>
        public int Remove()
        {
            bool userHas = BundleInstaller.IsInstalled(_env.UserRoot);
            bool machineHas = BundleInstaller.IsInstalled(_env.MachineRoot);

            if (!userHas && !machineHas)
            {
                if (!_silent)
                    _ui.Info("Nothing to remove: the plugin is not installed for the current user or for all users.");
                return Exit.Ok;
            }

            if (!_silent && !NavisworksClosedOrIgnored()) return Exit.Declined;

            var lines = new List<string>();
            int code = Exit.Ok;

            if (userHas)
            {
                string err = TryRemove(_env.UserRoot, "the current user");
                if (err != null) { if (!_silent) _ui.Error(err); return Exit.Failed; }
                lines.Add("Removed for the current user:\n" + BundleInstaller.BundlePath(_env.UserRoot));
            }

            if (machineHas)
            {
                string path = BundleInstaller.BundlePath(_env.MachineRoot);
                if (_env.IsAdmin)
                {
                    string err = TryRemove(_env.MachineRoot, "all users");
                    if (err != null) { lines.Add(err); code = Exit.Failed; }
                    else lines.Add("Removed for all users:\n" + path);
                }
                else
                {
                    // only now - and only because an all-users copy exists - administrator rights are needed
                    ElevatedResult r = Elevate("/removemachine");
                    if (r.Code == Exit.Ok) { Changed = true; lines.Add("Removed for all users:\n" + path); }
                    else if (r.Code == Exit.Declined)
                    {
                        lines.Add("NOT removed for all users (administrator permission was not given):\n" + path);
                        code = Exit.Declined;
                    }
                    else
                    {
                        lines.Add("NOT removed for all users:\n" + (r.Message ?? path));
                        code = Exit.Failed;
                    }
                }
            }

            if (!_silent)
            {
                string text = string.Join("\n\n", lines.ToArray());
                if (code == Exit.Failed) _ui.Error(text); else _ui.Info(text);
            }
            return code;
        }

        /// <summary>Removes only the all-users copy (this is also what the administrator copy runs).</summary>
        public int RemoveForAllUsersOnly()
        {
            if (!_env.IsAdmin)
            {
                if (_elevated) return Fail("Administrator rights could not be obtained.");
                if (!BundleInstaller.IsInstalled(_env.MachineRoot))
                {
                    if (!_silent) _ui.Info("Nothing to remove for all users.");
                    return Exit.Ok;
                }
                return ReportElevated(Elevate("/removemachine"), "all users");
            }

            if (!BundleInstaller.IsInstalled(_env.MachineRoot))
            {
                if (!_silent) _ui.Info("Nothing to remove for all users.");
                return Exit.Ok;
            }
            string err = TryRemove(_env.MachineRoot, "all users");
            if (err != null) return Fail(err);
            if (!_silent) _ui.Info("Removed for all users:\n" + BundleInstaller.BundlePath(_env.MachineRoot));
            return Exit.Ok;
        }

        // ------------------------------------------------------------------ pieces

        private int DoInstall(string root, string who)
        {
            string path = BundleInstaller.BundlePath(root);
            try
            {
                BundleInstaller.Install(root, _env.OpenBundleZip);
                Changed = true;
                _log("installed: " + path);
                if (!_silent)
                    _ui.Info("Installed for " + who + ":\n" + path + "\n\nStart (or restart) Navisworks to use it.");
                return Exit.Ok;
            }
            catch (Exception ex)
            {
                _log("install failed: " + ex);
                return Fail("Installing for " + who + " failed:\n\n" + ex.Message);
            }
        }

        private string TryRemove(string root, string who)
        {
            try
            {
                BundleInstaller.Remove(root);
                Changed = true;
                _log("removed: " + BundleInstaller.BundlePath(root));
                return null;
            }
            catch (Exception ex)
            {
                _log("remove failed: " + ex);
                return "Removing for " + who + " failed:\n\n" + ex.Message;
            }
        }

        private ElevatedResult Elevate(string action)
        {
            string args = action + " /elevated" + (_silent ? " /silent" : "");
            _log("asking for administrator rights: " + args);
            ElevatedResult r = _env.RunElevated(args);
            _log("administrator copy finished with code " + r.Code + (r.Message != null ? ": " + r.Message.Replace("\n", " ") : ""));
            return r;
        }

        private int ReportElevated(ElevatedResult r, string who)
        {
            if (r.Code == Exit.Declined)
            {
                if (!_silent) _ui.Info("Administrator permission was not given. Nothing was changed for " + who + ".");
                return Exit.Declined;
            }
            if (r.Code == Exit.Ok)
            {
                Changed = true;
                if (!_silent) _ui.Info(r.Message ?? "Done.");
                return Exit.Ok;
            }
            if (!_silent) _ui.Error(r.Message ?? "The operation failed.");
            return Exit.Failed;
        }

        private bool NavisworksClosedOrIgnored()
        {
            if (!_env.NavisworksRunning) return true;
            Answer a = _ui.Ask(
                "Navisworks is running.\n\n" +
                "Close Navisworks first: while it is open, the plugin files are locked and the installation " +
                "or removal can fail.\n\nContinue anyway?", false);
            return a == Answer.Yes;
        }

        private int Fail(string message)
        {
            _log("error: " + message.Replace("\n", " "));
            if (!_silent) _ui.Error(message);
            return Exit.Failed;
        }
    }
}
