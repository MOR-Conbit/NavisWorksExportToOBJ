// Copies the embedded bundle into an ApplicationPlugins folder, replaces it, removes it.
// File operations only - no Windows-specific code (testable).
using System;
using System.IO;
using System.IO.Compression;

namespace ObjExporterSetup
{
    internal static class BundleInstaller
    {
        public const string BundleName = "CUST.ObjExporter.bundle";

        /// <summary>Test seam: called after the old bundle has been moved aside and before the new one is moved in.</summary>
        internal static Action BeforeSwapHook = null;

        public static string BundlePath(string pluginsRoot)
        {
            return Path.Combine(pluginsRoot, BundleName);
        }

        public static bool IsInstalled(string pluginsRoot)
        {
            return Directory.Exists(BundlePath(pluginsRoot));
        }

        /// <summary>
        /// Installs the bundle (a zip with PackageContents.xml and Contents\...) into pluginsRoot,
        /// replacing an existing copy completely (no stale files stay behind).
        /// All-or-nothing: the new copy is unpacked next to the target first, the old copy is moved
        /// aside (this fails cleanly if Navisworks has its files open), then swapped; any failure
        /// puts the old copy back.
        /// </summary>
        public static void Install(string pluginsRoot, Func<Stream> openZip)
        {
            Directory.CreateDirectory(pluginsRoot);
            string target = BundlePath(pluginsRoot);
            string staging = target + ".new";
            string backup = target + ".old";

            DeleteQuiet(staging);   // leftovers of an earlier failed run
            DeleteQuiet(backup);

            try
            {
                using (Stream s = openZip())
                    Unpack(s, staging);
            }
            catch
            {
                DeleteQuiet(staging);
                throw;
            }

            bool hadOld = Directory.Exists(target);
            if (hadOld)
            {
                try
                {
                    Directory.Move(target, backup);
                }
                catch (Exception ex)
                {
                    DeleteQuiet(staging);
                    throw new IOException("The existing plugin folder could not be replaced - its files are probably in use (is Navisworks running?). " + ex.Message, ex);
                }
            }

            try
            {
                if (BeforeSwapHook != null) BeforeSwapHook();
                Directory.Move(staging, target);
            }
            catch
            {
                if (hadOld)
                {
                    try { Directory.Move(backup, target); } catch { /* nothing more we can do */ }
                }
                DeleteQuiet(staging);
                throw;
            }

            if (hadOld) DeleteQuiet(backup);
        }

        /// <summary>
        /// Removes the bundle folder. It is renamed first, so that files in use make this fail cleanly
        /// instead of leaving a half-deleted plugin behind.
        /// </summary>
        public static void Remove(string pluginsRoot)
        {
            string target = BundlePath(pluginsRoot);
            if (!Directory.Exists(target)) return;

            string gone = target + ".old";
            DeleteQuiet(gone);
            try
            {
                Directory.Move(target, gone);
            }
            catch (Exception ex)
            {
                throw new IOException("The plugin folder could not be removed - its files are probably in use (is Navisworks running?). " + ex.Message, ex);
            }
            DeleteQuiet(gone);
        }

        // ------------------------------------------------------------------ helpers

        private static void Unpack(Stream zip, string destination)
        {
            string root = Path.GetFullPath(destination);
            if (!root.EndsWith(Path.DirectorySeparatorChar.ToString())) root += Path.DirectorySeparatorChar;
            Directory.CreateDirectory(destination);

            using (var archive = new ZipArchive(zip, ZipArchiveMode.Read))
            {
                foreach (ZipArchiveEntry entry in archive.Entries)
                {
                    string name = entry.FullName.Replace('\\', '/');
                    if (name.EndsWith("/")) continue;   // directory entry

                    string dest = Path.GetFullPath(Path.Combine(root, name.Replace('/', Path.DirectorySeparatorChar)));
                    if (!dest.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("The installer data contains an unsafe path: " + entry.FullName);

                    Directory.CreateDirectory(Path.GetDirectoryName(dest));
                    entry.ExtractToFile(dest, true);
                }
            }
        }

        private static void DeleteQuiet(string path)
        {
            try { if (Directory.Exists(path)) Directory.Delete(path, true); }
            catch { /* best effort */ }
        }
    }
}
