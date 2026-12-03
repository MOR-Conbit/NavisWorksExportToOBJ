// Tests for the setup program's logic: install/replace/remove, elevation decisions, prompts, options.
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using ObjExporterSetup;

namespace ObjExporterTests
{
    internal sealed class FakeEnv : ISetupEnv
    {
        public string UserRoot { get; set; }
        public string MachineRoot { get; set; }
        public bool Admin;
        public bool NwRunning;
        public bool DeclineElevation;
        public byte[] Zip;
        public List<string> ElevatedArgs = new List<string>();
        public bool IsAdmin { get { return Admin; } }
        public bool NavisworksRunning { get { return NwRunning; } }
        public Stream OpenBundleZip() { return new MemoryStream(Zip); }

        public ElevatedResult RunElevated(string args)
        {
            ElevatedArgs.Add(args);
            if (DeclineElevation) return new ElevatedResult { Code = Exit.Declined };

            // the administrator copy: same folders, administrator rights, its own (recording) ui
            var child = new FakeEnv { UserRoot = UserRoot, MachineRoot = MachineRoot, Admin = true, NwRunning = NwRunning, Zip = Zip };
            var ui = new ScriptUi();
            Options o = Options.Parse(args.Split(' '));
            int code = new SetupController(child, ui, null, o.Silent, o.Elevated).Run(o.Action);
            return new ElevatedResult { Code = code, Message = ui.LastMessage };
        }
    }

    internal sealed class ScriptUi : ISetupUi
    {
        public Queue<Answer> Answers = new Queue<Answer>();
        public List<string> Asked = new List<string>(), Infos = new List<string>(), Errors = new List<string>();
        public string LastMessage;
        public Answer Ask(string text, bool allowCancel)
        {
            Asked.Add(text);
            return Answers.Count > 0 ? Answers.Dequeue() : Answer.Yes;
        }
        public void Info(string text) { Infos.Add(text); LastMessage = text; }
        public void Error(string text) { Errors.Add(text); LastMessage = text; }
    }

    internal static class SetupTests
    {
        static int fails;
        static void Check(bool ok, string name) { Console.WriteLine((ok ? "PASS  " : "FAIL  ") + name); if (!ok) fails++; }

        static byte[] MakeZip(string dllText)
        {
            var ms = new MemoryStream();
            using (var za = new ZipArchive(ms, ZipArchiveMode.Create, true))
            {
                Add(za, "PackageContents.xml", "<ApplicationPackage/>");
                Add(za, "Contents/v24/ObjExporter.dll", dllText);
                Add(za, "Contents/v24/ObjExporter.xaml", "xaml");
                Add(za, "Contents/v24/en-US/ObjExporter.xaml", "xaml-en");
            }
            return ms.ToArray();
        }

        static void Add(ZipArchive za, string name, string text)
        {
            var e = za.CreateEntry(name);
            using (var w = new StreamWriter(e.Open(), new UTF8Encoding(false))) w.Write(text);
        }

        static string Dll(string root) { return Path.Combine(root, BundleInstaller.BundleName, "Contents", "v24", "ObjExporter.dll"); }
        static string Read(string p) { return File.Exists(p) ? File.ReadAllText(p) : null; }

        static FakeEnv NewEnv(string tmp, bool admin, string dll)
        {
            return new FakeEnv
            {
                UserRoot = Path.Combine(tmp, "user", "Autodesk", "ApplicationPlugins"),
                MachineRoot = Path.Combine(tmp, "machine", "Autodesk", "ApplicationPlugins"),
                Admin = admin,
                Zip = MakeZip(dll)
            };
        }

        static SetupController Ctl(FakeEnv env, ScriptUi ui, bool silent = false)
        {
            return new SetupController(env, ui, null, silent, false);
        }

        public static int Run()
        {
            fails = 0;
            string tmp = Path.Combine(Path.GetTempPath(), "objsetup_test_" + Guid.NewGuid().ToString("N"));
            int n = 0;
            Func<string> fresh = () => Path.Combine(tmp, "t" + (n++));

            // ---------------------------------------------------------------- install for the current user
            {
                var env = NewEnv(fresh(), false, "dll-v1"); var ui = new ScriptUi();
                int code = Ctl(env, ui).Run(SetupAction.InstallUser);
                Check(code == Exit.Ok && Read(Dll(env.UserRoot)) == "dll-v1", "user install: DLL copied to the per-user ApplicationPlugins folder");
                string b = Path.Combine(env.UserRoot, BundleInstaller.BundleName);
                Check(File.Exists(Path.Combine(b, "PackageContents.xml")) && File.Exists(Path.Combine(b, "Contents", "v24", "en-US", "ObjExporter.xaml")),
                      "user install: whole folder with subfolders copied");
                Check(env.ElevatedArgs.Count == 0, "user install: never asks for administrator rights");
                Check(ui.Asked.Count == 0 && ui.Infos.Count == 1 && ui.Infos[0].Contains(b), "user install: one confirmation naming the folder");
                Check(!Directory.Exists(b + ".new") && !Directory.Exists(b + ".old"), "user install: no temporary folders left");
            }
            {   // replacing an existing copy
                var env = NewEnv(fresh(), false, "dll-v1");
                Ctl(env, new ScriptUi()).Run(SetupAction.InstallUser);
                string b = Path.Combine(env.UserRoot, BundleInstaller.BundleName);
                File.WriteAllText(Path.Combine(b, "Contents", "v24", "stale.dll"), "old");
                File.WriteAllText(Path.Combine(b, "stale.txt"), "old");
                env.Zip = MakeZip("dll-v2");
                int code = Ctl(env, new ScriptUi()).Run(SetupAction.InstallUser);
                Check(code == Exit.Ok && Read(Dll(env.UserRoot)) == "dll-v2", "replace: existing files are overwritten");
                Check(!File.Exists(Path.Combine(b, "stale.txt")) && !File.Exists(Path.Combine(b, "Contents", "v24", "stale.dll")), "replace: stale files of the old version are gone");
            }
            {   // failure while swapping: the old copy must come back intact
                var env = NewEnv(fresh(), false, "dll-v1");
                Ctl(env, new ScriptUi()).Run(SetupAction.InstallUser);
                env.Zip = MakeZip("dll-v2");
                BundleInstaller.BeforeSwapHook = delegate { throw new IOException("simulated failure"); };
                var ui = new ScriptUi();
                int code = Ctl(env, ui).Run(SetupAction.InstallUser);
                BundleInstaller.BeforeSwapHook = null;
                string b = Path.Combine(env.UserRoot, BundleInstaller.BundleName);
                Check(code == Exit.Failed && ui.Errors.Count == 1, "failure: reported as an error, exit code 1");
                Check(Read(Dll(env.UserRoot)) == "dll-v1" && !Directory.Exists(b + ".new") && !Directory.Exists(b + ".old"),
                      "failure: the previous installation is restored intact, no leftovers");
            }
            {   // corrupt installer data
                var env = NewEnv(fresh(), false, "dll-v1");
                Ctl(env, new ScriptUi()).Run(SetupAction.InstallUser);
                env.Zip = new byte[] { 1, 2, 3, 4, 5 };
                int code = Ctl(env, new ScriptUi()).Run(SetupAction.InstallUser);
                Check(code == Exit.Failed && Read(Dll(env.UserRoot)) == "dll-v1", "corrupt data: install fails, old copy untouched");
            }
            {   // zip entries with a path escaping the target, and with backslashes
                var env = NewEnv(fresh(), false, "x");
                var ms = new MemoryStream();
                using (var za = new ZipArchive(ms, ZipArchiveMode.Create, true)) { Add(za, "../evil.txt", "evil"); Add(za, "PackageContents.xml", "x"); }
                env.Zip = ms.ToArray();
                int code = Ctl(env, new ScriptUi()).Run(SetupAction.InstallUser);
                Check(code == Exit.Failed && !File.Exists(Path.Combine(env.UserRoot, "evil.txt")) && !File.Exists(Path.Combine(Path.GetDirectoryName(env.UserRoot), "evil.txt")),
                      "safety: an entry that points outside the target folder is refused");

                var env2 = NewEnv(fresh(), false, "x");
                var ms2 = new MemoryStream();
                using (var za = new ZipArchive(ms2, ZipArchiveMode.Create, true)) { Add(za, "Contents\\v24\\ObjExporter.dll", "backslash"); Add(za, "PackageContents.xml", "x"); }
                env2.Zip = ms2.ToArray();
                Ctl(env2, new ScriptUi()).Run(SetupAction.InstallUser);
                Check(Read(Dll(env2.UserRoot)) == "backslash", "zip entries written with backslashes are unpacked into the right subfolders");
            }

            // ---------------------------------------------------------------- Navisworks running / double install
            {
                var env = NewEnv(fresh(), false, "dll-v1"); env.NwRunning = true;
                var ui = new ScriptUi(); ui.Answers.Enqueue(Answer.No);
                int code = Ctl(env, ui).Run(SetupAction.InstallUser);
                Check(code == Exit.Declined && ui.Asked.Count == 1 && ui.Asked[0].Contains("Navisworks is running") && !Directory.Exists(env.UserRoot),
                      "Navisworks running + 'No': nothing is installed");
                var ui2 = new ScriptUi(); ui2.Answers.Enqueue(Answer.Yes);
                code = Ctl(env, ui2).Run(SetupAction.InstallUser);
                Check(code == Exit.Ok && Read(Dll(env.UserRoot)) == "dll-v1", "Navisworks running + 'Yes': installs anyway");
            }
            {   // user install while an all-users copy exists
                var env = NewEnv(fresh(), true, "dll-v1");
                Ctl(env, new ScriptUi()).Run(SetupAction.InstallMachine);
                env.Admin = false;
                var ui = new ScriptUi(); ui.Answers.Enqueue(Answer.No);
                int code = Ctl(env, ui).Run(SetupAction.InstallUser);
                Check(code == Exit.Declined && ui.Asked.Count == 1 && ui.Asked[0].Contains("also installed for all users") && !Directory.Exists(env.UserRoot),
                      "user install with an all-users copy present: warns, 'No' installs nothing");
                var ui2 = new ScriptUi(); ui2.Answers.Enqueue(Answer.Yes);
                code = Ctl(env, ui2).Run(SetupAction.InstallUser);
                Check(code == Exit.Ok && Read(Dll(env.UserRoot)) == "dll-v1", "user install with an all-users copy present: 'Yes' installs anyway");
            }

            // ---------------------------------------------------------------- install for all users
            {   // normal user: asks for administrator rights, the administrator copy installs
                var env = NewEnv(fresh(), false, "dll-v1"); var ui = new ScriptUi();
                int code = Ctl(env, ui).Run(SetupAction.InstallMachine);
                Check(code == Exit.Ok && Read(Dll(env.MachineRoot)) == "dll-v1", "all-users install as a normal user: installed via the administrator copy");
                Check(env.ElevatedArgs.Count == 1 && env.ElevatedArgs[0] == "/machine /elevated", "all-users install: administrator copy started with '/machine /elevated' (" + string.Join("|", env.ElevatedArgs) + ")");
                Check(ui.Infos.Count == 1 && ui.Infos[0].Contains("Installed for all users") && ui.Errors.Count == 0, "all-users install: the normal copy reports the administrator copy's message once");
                Check(!Directory.Exists(env.UserRoot), "all-users install: nothing is written to the user folder");
            }
            {   // refused administrator prompt
                var env = NewEnv(fresh(), false, "dll-v1"); env.DeclineElevation = true; var ui = new ScriptUi();
                int code = Ctl(env, ui).Run(SetupAction.InstallMachine);
                Check(code == Exit.Declined && !Directory.Exists(env.MachineRoot) && ui.Infos.Count == 1 && ui.Infos[0].Contains("permission was not given"),
                      "all-users install: refused administrator prompt changes nothing and says so");
            }
            {   // already administrator: no prompt
                var env = NewEnv(fresh(), true, "dll-v1");
                int code = Ctl(env, new ScriptUi()).Run(SetupAction.InstallMachine);
                Check(code == Exit.Ok && env.ElevatedArgs.Count == 0 && Read(Dll(env.MachineRoot)) == "dll-v1", "all-users install as administrator: no extra elevation");
            }
            {   // a current-user copy exists: Yes / No / Cancel
                var env = NewEnv(fresh(), false, "dll-v1");
                Ctl(env, new ScriptUi()).Run(SetupAction.InstallUser);
                var ui = new ScriptUi(); ui.Answers.Enqueue(Answer.Yes);
                int code = Ctl(env, ui).Run(SetupAction.InstallMachine);
                Check(code == Exit.Ok && !Directory.Exists(Path.Combine(env.UserRoot, BundleInstaller.BundleName)) && Read(Dll(env.MachineRoot)) == "dll-v1",
                      "all-users install, current-user copy exists, 'Yes': current-user copy removed, all-users installed");

                var env2 = NewEnv(fresh(), false, "dll-v1");
                Ctl(env2, new ScriptUi()).Run(SetupAction.InstallUser);
                var ui2 = new ScriptUi(); ui2.Answers.Enqueue(Answer.No);
                code = Ctl(env2, ui2).Run(SetupAction.InstallMachine);
                Check(code == Exit.Ok && Read(Dll(env2.UserRoot)) == "dll-v1" && Read(Dll(env2.MachineRoot)) == "dll-v1", "... 'No': both kept (user was warned)");

                var env3 = NewEnv(fresh(), false, "dll-v1");
                Ctl(env3, new ScriptUi()).Run(SetupAction.InstallUser);
                var ui3 = new ScriptUi(); ui3.Answers.Enqueue(Answer.Cancel);
                code = Ctl(env3, ui3).Run(SetupAction.InstallMachine);
                Check(code == Exit.Declined && env3.ElevatedArgs.Count == 0 && !Directory.Exists(env3.MachineRoot) && Read(Dll(env3.UserRoot)) == "dll-v1",
                      "... 'Cancel': nothing changes and no administrator prompt is shown");
            }

            // ---------------------------------------------------------------- remove
            {   // nothing installed
                var env = NewEnv(fresh(), false, "dll-v1"); var ui = new ScriptUi();
                int code = Ctl(env, ui).Run(SetupAction.Remove);
                Check(code == Exit.Ok && env.ElevatedArgs.Count == 0 && ui.Infos.Count == 1 && ui.Infos[0].Contains("Nothing to remove"), "remove: nothing installed -> says so, no administrator prompt");
            }
            {   // only the current user's copy: NO elevation
                var env = NewEnv(fresh(), false, "dll-v1");
                Ctl(env, new ScriptUi()).Run(SetupAction.InstallUser);
                var ui = new ScriptUi();
                int code = Ctl(env, ui).Run(SetupAction.Remove);
                Check(code == Exit.Ok && env.ElevatedArgs.Count == 0 && !Directory.Exists(Path.Combine(env.UserRoot, BundleInstaller.BundleName)),
                      "remove: only a current-user copy -> removed WITHOUT asking for administrator rights");
            }
            {   // only an all-users copy, normal user: elevation needed
                var env = NewEnv(fresh(), true, "dll-v1");
                Ctl(env, new ScriptUi()).Run(SetupAction.InstallMachine);
                env.Admin = false;
                var ui = new ScriptUi();
                int code = Ctl(env, ui).Run(SetupAction.Remove);
                Check(code == Exit.Ok && env.ElevatedArgs.Count == 1 && env.ElevatedArgs[0] == "/removemachine /elevated" && !Directory.Exists(Path.Combine(env.MachineRoot, BundleInstaller.BundleName)),
                      "remove: an all-users copy exists -> administrator rights requested, copy removed (" + string.Join("|", env.ElevatedArgs) + ")");
            }
            {   // both, normal user
                var env = NewEnv(fresh(), true, "dll-v1");
                Ctl(env, new ScriptUi()).Run(SetupAction.InstallMachine);
                env.Admin = false;
                Ctl(env, new ScriptUi()).Run(SetupAction.InstallUser);
                var ui = new ScriptUi();
                int code = Ctl(env, ui).Run(SetupAction.Remove);
                Check(code == Exit.Ok && env.ElevatedArgs.Count == 1 && !Directory.Exists(Path.Combine(env.MachineRoot, BundleInstaller.BundleName))
                      && !Directory.Exists(Path.Combine(env.UserRoot, BundleInstaller.BundleName)), "remove: both copies removed, one administrator prompt");
                Check(ui.Infos.Count == 1 && ui.Infos[0].Contains("current user") && ui.Infos[0].Contains("all users"), "remove: a single summary mentions both");
            }
            {   // both, administrator prompt refused: user copy is gone, all-users copy stays, and the message says so
                var env = NewEnv(fresh(), true, "dll-v1");
                Ctl(env, new ScriptUi()).Run(SetupAction.InstallMachine);
                env.Admin = false;
                Ctl(env, new ScriptUi()).Run(SetupAction.InstallUser);
                env.DeclineElevation = true;
                var ui = new ScriptUi();
                int code = Ctl(env, ui).Run(SetupAction.Remove);
                Check(code == Exit.Declined && !Directory.Exists(Path.Combine(env.UserRoot, BundleInstaller.BundleName)) && Directory.Exists(Path.Combine(env.MachineRoot, BundleInstaller.BundleName)),
                      "remove with a refused prompt: current-user copy removed, all-users copy kept");
                Check(ui.Infos.Count == 1 && ui.Infos[0].Contains("NOT removed for all users"), "remove with a refused prompt: the message says what was NOT removed");
            }
            {   // administrator already: no prompt at all
                var env = NewEnv(fresh(), true, "dll-v1");
                Ctl(env, new ScriptUi()).Run(SetupAction.InstallMachine);
                Ctl(env, new ScriptUi()).Run(SetupAction.InstallUser);
                int code = Ctl(env, new ScriptUi()).Run(SetupAction.Remove);
                Check(code == Exit.Ok && env.ElevatedArgs.Count == 0 && !Directory.Exists(Path.Combine(env.MachineRoot, BundleInstaller.BundleName)), "remove as administrator: no extra elevation");
            }
            {   // /removemachine as a normal user with nothing there: no prompt
                var env = NewEnv(fresh(), false, "dll-v1");
                int code = Ctl(env, new ScriptUi()).Run(SetupAction.RemoveMachine);
                Check(code == Exit.Ok && env.ElevatedArgs.Count == 0, "/removemachine with nothing installed for all users: no administrator prompt");
            }

            // ---------------------------------------------------------------- silent
            {
                var env = NewEnv(fresh(), false, "dll-v1"); env.NwRunning = true;
                Ctl(env, new ScriptUi()).Run(SetupAction.InstallUser);   // a user copy exists
                var ui = new ScriptUi();
                int code = Ctl(env, ui, true).Run(SetupAction.InstallMachine);
                Check(code == Exit.Ok && ui.Asked.Count == 0 && ui.Infos.Count == 0 && ui.Errors.Count == 0, "silent: no question, no message");
                Check(env.ElevatedArgs.Count == 1 && env.ElevatedArgs[0] == "/machine /elevated /silent", "silent: administrator copy also runs silently (" + string.Join("|", env.ElevatedArgs) + ")");
                Check(Directory.Exists(Path.Combine(env.UserRoot, BundleInstaller.BundleName)), "silent: an existing current-user copy is not removed behind the user's back");
                var env2 = NewEnv(fresh(), false, "dll-v1"); env2.DeclineElevation = true;
                Check(Ctl(env2, new ScriptUi(), true).Run(SetupAction.InstallMachine) == Exit.Declined, "silent: refused administrator prompt -> exit code 2");
            }

            // ---------------------------------------------------------------- command line
            {
                Options o = Options.Parse(new[] { "/user", "/silent" });
                Check(o.Action == SetupAction.InstallUser && o.Silent && o.Error == null, "options: /user /silent");
                o = Options.Parse(new[] { "-MACHINE" });
                Check(o.Action == SetupAction.InstallMachine && !o.Silent, "options: -MACHINE (any case, '-' or '/')");
                o = Options.Parse(new[] { "--remove" });
                Check(o.Action == SetupAction.Remove, "options: --remove");
                o = Options.Parse(new[] { "/removemachine", "/elevated", "/result:C:\\Temp\\a b\\r.result" });
                Check(o.Action == SetupAction.RemoveMachine && o.Elevated && o.ResultFile == "C:\\Temp\\a b\\r.result", "options: /removemachine /elevated /result:<path with spaces>");
                o = Options.Parse(new string[0]);
                Check(o.Action == SetupAction.None && o.Error == null, "options: no arguments = show the window");
                Check(Options.Parse(new[] { "/bogus" }).Error != null, "options: unknown option -> error");
                Check(Options.Parse(new[] { "/user", "/remove" }).Error != null, "options: two actions -> error");
                Check(Options.Parse(new[] { "/user", "/user" }).Error == null, "options: the same action twice is fine");
                Check(Options.Parse(new[] { "/?" }).Help, "options: /? shows help");
            }

            // ---------------------------------------------------------------- "Changed": the window closes only after real success
            {
                Func<FakeEnv, ScriptUi, SetupAction, bool[]> go = (e, u, a) =>
                {
                    var c = Ctl(e, u); int code = c.Run(a);
                    return new[] { code == Exit.Ok, c.Changed, code == Exit.Ok && c.Changed };   // ok, changed, window would close
                };
                bool[] r;

                r = go(NewEnv(fresh(), false, "dll-v1"), new ScriptUi(), SetupAction.InstallUser);
                Check(r[2], "closes: install for current user succeeded");

                var nw = NewEnv(fresh(), false, "dll-v1"); nw.NwRunning = true; var nwUi = new ScriptUi(); nwUi.Answers.Enqueue(Answer.No);
                r = go(nw, nwUi, SetupAction.InstallUser);
                Check(!r[2] && !r[1], "stays open: 'Navisworks is running' warning answered No");

                var bad = NewEnv(fresh(), false, "dll-v1"); bad.Zip = new byte[] { 9, 9, 9 };
                r = go(bad, new ScriptUi(), SetupAction.InstallUser);
                Check(!r[2] && !r[1], "stays open: the installation failed");

                var both = NewEnv(fresh(), true, "dll-v1"); Ctl(both, new ScriptUi()).Run(SetupAction.InstallMachine); both.Admin = false;
                var noUi = new ScriptUi(); noUi.Answers.Enqueue(Answer.No);
                r = go(both, noUi, SetupAction.InstallUser);
                Check(!r[2] && !r[1], "stays open: 'also installed for all users' question answered No");

                r = go(NewEnv(fresh(), false, "dll-v1"), new ScriptUi(), SetupAction.InstallMachine);
                Check(r[2], "closes: install for all users succeeded (administrator copy)");

                var dec = NewEnv(fresh(), false, "dll-v1"); dec.DeclineElevation = true;
                r = go(dec, new ScriptUi(), SetupAction.InstallMachine);
                Check(!r[2] && !r[1], "stays open: administrator prompt refused");

                var cu = NewEnv(fresh(), false, "dll-v1"); Ctl(cu, new ScriptUi()).Run(SetupAction.InstallUser);
                var cuUi = new ScriptUi(); cuUi.Answers.Enqueue(Answer.Cancel);
                r = go(cu, cuUi, SetupAction.InstallMachine);
                Check(!r[2] && !r[1], "stays open: cancelled at the 'remove the current-user copy?' question");

                r = go(NewEnv(fresh(), false, "dll-v1"), new ScriptUi(), SetupAction.Remove);
                Check(r[0] && !r[2], "stays open: nothing to remove (nothing was changed)");

                var ru = NewEnv(fresh(), false, "dll-v1"); Ctl(ru, new ScriptUi()).Run(SetupAction.InstallUser);
                r = go(ru, new ScriptUi(), SetupAction.Remove);
                Check(r[2], "closes: current-user copy removed");

                var rb = NewEnv(fresh(), true, "dll-v1"); Ctl(rb, new ScriptUi()).Run(SetupAction.InstallMachine); rb.Admin = false;
                Ctl(rb, new ScriptUi()).Run(SetupAction.InstallUser);
                var rbDec = NewEnv(fresh(), true, "dll-v1");   // same setup, but the administrator prompt will be refused
                Ctl(rbDec, new ScriptUi()).Run(SetupAction.InstallMachine); rbDec.Admin = false;
                Ctl(rbDec, new ScriptUi()).Run(SetupAction.InstallUser); rbDec.DeclineElevation = true;
                r = go(rbDec, new ScriptUi(), SetupAction.Remove);
                Check(r[1] && !r[0] && !r[2], "stays open: removal only half done (all-users part refused) - something changed, but not a success");

                r = go(rb, new ScriptUi(), SetupAction.Remove);
                Check(r[2], "closes: both copies removed");
            }

            try { Directory.Delete(tmp, true); } catch { }
            return fails;
        }
    }
}
