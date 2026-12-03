// User-adjustable export settings + unit table. No Navisworks dependency (testable).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace ObjExporterPlugin
{
    /// <summary>Linear units and their size in metres.</summary>
    internal static class UnitTable
    {
        // Same list (and order) the exporter has always supported.
        public static readonly string[] Names =
        {
            "Millimeters", "Centimeters", "Meters", "Kilometers", "Inches", "Feet",
            "Yards", "Miles", "Micrometers", "Mils", "Microinches"
        };

        public static bool IsKnown(string name)
        {
            return Array.IndexOf(Names, name) >= 0;
        }

        public static double MetersPerUnit(string name)
        {
            switch (name)
            {
                case "Millimeters": return 0.001;
                case "Centimeters": return 0.01;
                case "Meters": return 1.0;
                case "Kilometers": return 1000.0;
                case "Inches": return 0.0254;
                case "Feet": return 0.3048;
                case "Yards": return 0.9144;
                case "Miles": return 1609.344;
                case "Micrometers": return 1e-6;
                case "Mils": return 2.54e-5;
                case "Microinches": return 2.54e-8;
                default: return 1.0;
            }
        }

        /// <summary>
        /// Factor that turns a coordinate in the model's unit into one in the export unit,
        /// e.g. model Meters -> export Millimeters = 1000. An empty export unit means "no scaling".
        /// </summary>
        public static double Scale(string modelUnit, string exportUnit)
        {
            if (string.IsNullOrEmpty(exportUnit)) return 1.0;
            return MetersPerUnit(modelUnit) / MetersPerUnit(exportUnit);
        }
    }

    internal sealed class ExportSettings
    {
        // ---- General
        public bool ConvertZToY = false;               // "Convert Z-axis to Y-axis"
        public string ExportUnit = "";                 // "Export units" ("" = same as the Navisworks model, no scaling)
        public int AccuracyDecimals = 4;               // "Export accuracy": 1..6 decimals, -1 = all decimals
        public bool IncludeSectioning = true;          // "Including sectioning export"
        public bool IncludeModelColors = true;         // "Include model colors in export"

        // ---- Export optimization
        public bool FasterGeometryVerification = true; // PruneBySection
        public bool ExportNormals = true;              // WriteNormals
        public bool RemoveDuplicateGeometry = true;    // RemoveDuplicateTriangles

        // ---- Developer
        public bool DetailedSummary = false;           // "Detailed export summary"
        public bool UseNavisworksEnumeration = false;  // UseNativeEnumeration
        public bool WriteProgressLog = false;          // WriteProgressLog
        public bool WriteSectionDiagnostics = false;   // "Write section diagnostics on empty exports"
        // "Flip section exclusion side". Off = standard: the side of section PLANES that is kept matches what
        // Navisworks shows (found by testing). On = the opposite, i.e. the wrong side for normal use.
        public bool FlipSectionSide = false;

        /// <summary>
        /// What the plane parser has to be told. The parser's own un-flipped state keeps the opposite side of the
        /// standard one, so the standard state (FlipSectionSide = off) means "flip" for the parser.
        /// </summary>
        public bool SectionPlanesFlippedForParser
        {
            get { return !FlipSectionSide; }
        }

        /// <summary>Things in the UserDefaults file that could not be used (filled by Load; not saved).</summary>
        public readonly List<string> Problems = new List<string>();

        /// <summary>Allowed values for AccuracyDecimals (-1 = all decimals).</summary>
        public static readonly int[] AccuracyChoices = { 1, 2, 3, 4, 5, 6, -1 };

        public const string SameAsModelText = "Same as model";

        public static string AccuracyText(int decimals)
        {
            if (decimals < 0) return "All decimals";
            return (1.0 / Math.Pow(10, decimals)).ToString("0." + new string('0', decimals), CultureInfo.InvariantCulture);
        }

        public static string ProgressLogPath
        {
            get { return Path.Combine(Path.GetTempPath(), "ObjExporter_progress.log"); }
        }

        // ------------------------------------------------------------ the settings file

        private const string FileName = "NavisworksExportToOBJ_UserDefaults";

        private static string PluginsRoot
        {
            get
            {
                // The per-user ApplicationPlugins folder: always writable for the user, whatever the
                // plugin's own location (per user or for all users).
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                                    "Autodesk", "ApplicationPlugins");
            }
        }

        /// <summary>%APPDATA%\Autodesk\ApplicationPlugins\NavisworksExportToOBJ_UserDefaults</summary>
        public static string UserDefaultsPath
        {
            get { return Path.Combine(PluginsRoot, FileName); }
        }

        /// <summary>
        /// Reads the user's settings. If the file does not exist yet it is created with the defaults, so it
        /// can be found. Never throws.
        /// </summary>
        public static ExportSettings Load()
        {
            return LoadOrCreate(UserDefaultsPath);
        }

        internal static ExportSettings LoadOrCreate(string path)
        {
            if (File.Exists(path)) return Load(path);

            var s = new ExportSettings();
            try { s.Save(path); } catch { /* not writable: just use the defaults */ }
            return s;
        }

        /// <summary>Reads a settings file; anything missing or not understood keeps its default (and is reported in Problems).</summary>
        public static ExportSettings Load(string path)
        {
            var s = new ExportSettings();
            try
            {
                if (!File.Exists(path)) return s;
                string[] lines = File.ReadAllLines(path);
                for (int i = 0; i < lines.Length; i++)
                {
                    string line = lines[i].Trim();
                    if (line.Length == 0 || line[0] == '#' || line[0] == ';' || line[0] == '[') continue;
                    int sep = line.IndexOfAny(new[] { ':', '=' });
                    if (sep <= 0) { s.Problems.Add("Line " + (i + 1) + ": \"" + line + "\" is not in the form  Name: value."); continue; }
                    s.Apply(i + 1, line.Substring(0, sep), line.Substring(sep + 1).Trim());
                }
            }
            catch (Exception ex)
            {
                s.Problems.Add("The file could not be read (" + ex.Message + ").");
            }
            return s;
        }

        // names as shown in the Export setup dialog (they are also the names used in the file)
        private const string KZ = "Convert Z-axis to Y-axis";
        private const string KUnits = "Export units";
        private const string KAccuracy = "Export accuracy";
        private const string KSection = "Including sectioning export";
        private const string KColors = "Include model colors in export";
        private const string KFaster = "Faster geometry verification";
        private const string KNormals = "Export vertex normals";
        private const string KDupes = "Remove duplicate geometry";
        private const string KDetailed = "Detailed export summary";
        private const string KNative = "Use Navisworks enumeration";
        private const string KLog = "Write progress log";
        private const string KDiag = "Write section diagnostics on empty exports";
        private const string KFlip = "Flip section exclusion side";

        private void Apply(int lineNo, string rawKey, string val)
        {
            string key = string.Join(" ", rawKey.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries));
            string where = "Line " + lineNo + " (" + key + "): ";
            bool b;

            if (Is(key, KZ)) { if (ParseBool(val, out b)) ConvertZToY = b; else BadBool(where, val); }
            else if (Is(key, KSection)) { if (ParseBool(val, out b)) IncludeSectioning = b; else BadBool(where, val); }
            else if (Is(key, KColors)) { if (ParseBool(val, out b)) IncludeModelColors = b; else BadBool(where, val); }
            else if (Is(key, KFaster)) { if (ParseBool(val, out b)) FasterGeometryVerification = b; else BadBool(where, val); }
            else if (Is(key, KNormals)) { if (ParseBool(val, out b)) ExportNormals = b; else BadBool(where, val); }
            else if (Is(key, KDupes)) { if (ParseBool(val, out b)) RemoveDuplicateGeometry = b; else BadBool(where, val); }
            else if (Is(key, KDetailed)) { if (ParseBool(val, out b)) DetailedSummary = b; else BadBool(where, val); }
            else if (Is(key, KNative)) { if (ParseBool(val, out b)) UseNavisworksEnumeration = b; else BadBool(where, val); }
            else if (Is(key, KLog)) { if (ParseBool(val, out b)) WriteProgressLog = b; else BadBool(where, val); }
            else if (Is(key, KDiag)) { if (ParseBool(val, out b)) WriteSectionDiagnostics = b; else BadBool(where, val); }
            else if (Is(key, KFlip)) { if (ParseBool(val, out b)) FlipSectionSide = b; else BadBool(where, val); }
            else if (Is(key, KUnits))
            {
                string unit;
                if (ParseUnit(val, out unit)) ExportUnit = unit;
                else Problems.Add(where + "\"" + val + "\" is not a known unit (use: " + SameAsModelText + ", " +
                                  string.Join(", ", UnitTable.Names) + "). The default is used.");
            }
            else if (Is(key, KAccuracy))
            {
                int dec;
                if (ParseAccuracy(val, out dec)) AccuracyDecimals = dec;
                else Problems.Add(where + "\"" + val + "\" is not an allowed accuracy (use: 0.1, 0.01, 0.001, 0.0001, 0.00001, 0.000001 or All decimals). The default is used.");
            }
            else Problems.Add("Line " + lineNo + ": \"" + key + "\" is not a known setting (ignored).");
        }

        private void BadBool(string where, string val)
        {
            Problems.Add(where + "\"" + val + "\" is not true or false. The default is used.");
        }

        private static bool Is(string key, string name)
        {
            return string.Equals(key, name, StringComparison.OrdinalIgnoreCase);
        }

        private static bool ParseBool(string v, out bool result)
        {
            switch (v.Trim().ToLowerInvariant())
            {
                case "true": case "yes": case "on": case "1": result = true; return true;
                case "false": case "no": case "off": case "0": result = false; return true;
            }
            result = false;
            return false;
        }

        private static bool ParseUnit(string v, out string unit)
        {
            unit = "";
            string t = v.Trim();
            if (t.Length == 0 || t.StartsWith("same", StringComparison.OrdinalIgnoreCase)
                || t.Equals("none", StringComparison.OrdinalIgnoreCase)) return true;
            foreach (string n in UnitTable.Names)
                if (string.Equals(n, t, StringComparison.OrdinalIgnoreCase)) { unit = n; return true; }
            return false;
        }

        private static bool ParseAccuracy(string v, out int decimals)
        {
            decimals = 4;
            string t = v.Trim();
            string flat = t.Replace(" ", "").ToLowerInvariant();
            if (flat == "alldecimals" || flat == "all") { decimals = -1; return true; }

            double d;
            // accept both 0.001 and 0,001
            if (!double.TryParse(t.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out d)) return false;
            for (int n = 1; n <= 6; n++)
                if (Math.Abs(d - 1.0 / Math.Pow(10, n)) < 1e-12) { decimals = n; return true; }
            return false;
        }

        // ------------------------------------------------------------ saving

        public void Save()
        {
            Save(UserDefaultsPath);
        }

        /// <summary>Writes the settings, one "Name: value" line each (no comments), in the order of the dialog.</summary>
        public void Save(string path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string[] lines =
            {
                KZ + ": " + Bool(ConvertZToY),
                KUnits + ": " + (ExportUnit.Length == 0 ? SameAsModelText : ExportUnit),
                KAccuracy + ": " + AccuracyText(AccuracyDecimals),
                KSection + ": " + Bool(IncludeSectioning),
                KColors + ": " + Bool(IncludeModelColors),
                KFaster + ": " + Bool(FasterGeometryVerification),
                KNormals + ": " + Bool(ExportNormals),
                KDupes + ": " + Bool(RemoveDuplicateGeometry),
                KNative + ": " + Bool(UseNavisworksEnumeration),
                KLog + ": " + Bool(WriteProgressLog),
                KDiag + ": " + Bool(WriteSectionDiagnostics),
                KFlip + ": " + Bool(FlipSectionSide),
                KDetailed + ": " + Bool(DetailedSummary)
            };
            // Windows line endings so every Notepad version shows the lines properly
            File.WriteAllText(path, string.Join("\r\n", lines) + "\r\n", new UTF8Encoding(false));
        }

        private static string Bool(bool v) { return v ? "true" : "false"; }
    }
}
