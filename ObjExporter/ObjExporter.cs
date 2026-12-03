using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Windows.Forms;
using Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.Plugins;
using ComApiBridge = Autodesk.Navisworks.Api.ComApi.ComApiBridge;
using NwCom = Autodesk.Navisworks.Api.Interop.ComApi;
using NwApp = Autodesk.Navisworks.Api.Application;

namespace ObjExporterPlugin
{
    // The tab / panel / button names come from here and from ObjExporter.xaml.
    // The ribbon ids below must match the ids used in ObjExporter.xaml.
    [Plugin("ObjExporter", "CUST", DisplayName = "Export to OBJ", ToolTip = "Export the model (or selection) to Wavefront OBJ + MTL")]
    [RibbonLayout("ObjExporter.xaml")]
    [RibbonTab("ID_ObjExporter_Tab", DisplayName = "Export to OBJ")]
    [Command(ExportCommandId, DisplayName = "Export to OBJ",
             ToolTip = "Export the model (or selection) to Wavefront OBJ + MTL",
             Icon = "ObjExporter_16.png", LargeIcon = "ObjExporter_32.png")]
    [Command(SetupCommandId, DisplayName = "Export setup",
             ToolTip = "Change the OBJ export settings",
             Icon = "ObjExporter_Setup_16.png", LargeIcon = "ObjExporter_Setup_32.png")]
    public class ObjExportPlugin : CommandHandlerPlugin
    {
        private const string ExportCommandId = "ID_ObjExporter_Export";
        private const string SetupCommandId = "ID_ObjExporter_Setup";

        // ------------------------------------------------------------------ fixed settings
        // The user-adjustable settings live in ExportSettings (Export setup dialog, saved per user).

        // Manual walk only: also look for children below items that have geometry. On = exact.
        // (Turning it off was tested: it saved nothing, because the walk time is spent creating
        // the ModelItem objects, which happens once per node whichever way the tree is walked.)
        private static readonly bool WalkBelowGeometryItems = true;

        // Safety margin for "Faster geometry verification" (branch pruning), as a fraction of the
        // box size: a branch's box must be outside the section by more than this to be skipped.
        private static readonly double PrunePadFraction = 0.01;

        // ------------------------------------------------------------------ command

        public override int ExecuteCommand(string name, params string[] parameters)
        {
            if (name == ExportCommandId) RunExport(LoadSettings());
            else if (name == SetupCommandId) ShowSetup();
            return 0;
        }

        /// <summary>Reads the UserDefaults file and tells the user about anything in it that was not understood.</summary>
        private static ExportSettings LoadSettings()
        {
            ExportSettings st = ExportSettings.Load();
            if (st.Problems.Count > 0)
            {
                int shown = Math.Min(st.Problems.Count, 8);
                string text = string.Join("\n", st.Problems.GetRange(0, shown).ToArray());
                if (st.Problems.Count > shown) text += "\n... and " + (st.Problems.Count - shown) + " more.";
                MessageBox.Show("Some settings in the file\n" + ExportSettings.UserDefaultsPath +
                                "\ncould not be used:\n\n" + text +
                                "\n\nThe defaults are used for these. Pressing OK in Export setup rewrites the file.",
                                "OBJ Export - settings", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            return st;
        }

        private static void ShowSetup()
        {
            ExportSettings current = LoadSettings();
            using (var form = new SettingsForm(current))
            {
                if (form.ShowDialog() != DialogResult.OK || form.Result == null) return;
                try
                {
                    form.Result.Save();
                }
                catch (Exception ex)
                {
                    MessageBox.Show("The settings could not be saved to:\n" + ExportSettings.UserDefaultsPath +
                                    "\n\n" + ex.Message,
                                    "Export setup");
                }
            }
        }

        private static void RunExport(ExportSettings st)
        {
            Document doc = NwApp.ActiveDocument;
            if (doc == null || doc.Models.Count == 0)
            {
                MessageBox.Show("No model is open.", "OBJ Export");
                return;
            }

            // Selection or whole model?
            ModelItemCollection source;
            if (doc.CurrentSelection.SelectedItems.Count > 0 &&
                MessageBox.Show("Export only the current selection?\n(No = export the whole model)",
                    "OBJ Export", MessageBoxButtons.YesNo) == DialogResult.Yes)
            {
                source = doc.CurrentSelection.SelectedItems;
            }
            else
            {
                source = doc.Models.CreateCollectionFromRootItems();
            }

            string defaultName = string.IsNullOrEmpty(doc.FileName)
                ? "model"
                : Path.GetFileNameWithoutExtension(doc.FileName);

            string objPath;
            using (var dlg = new SaveFileDialog())
            {
                dlg.Filter = "Wavefront OBJ (*.obj)|*.obj";
                dlg.FileName = defaultName + ".obj";
                if (dlg.ShowDialog() != DialogResult.OK) return;
                objPath = dlg.FileName;
            }

            // Sectioning of the current viewpoint
            string rawSectionJson;
            SectionSet sections = ReadSections(doc, st, out rawSectionJson);
            if (sections.Warning != null)
            {
                // A section that could not be interpreted (e.g. a rotated section box): keep its raw data next to
                // the OBJ - that data is what is needed to add support for it. Saved whatever the answer below is.
                string savedNote = "";
                if (WriteSectionDump(objPath, rawSectionJson))
                    savedNote = "\n\nThe raw section data was saved as:\n" +
                                Path.ChangeExtension(objPath, ".sections.json") +
                                "\n(it can be used to add support for this case)";

                if (MessageBox.Show(sections.Warning + savedNote + "\n\nExport WITHOUT sectioning?",
                        "OBJ Export", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
                    return;
                sections = new SectionSet();
            }

            Exception error;
            ExportStats stats = ExportWithProgress(doc, source, objPath, sections, st, out error);

            // With section PLANES the kept side is a convention that is not documented. If the planes
            // enclose a volume and the side is wrong, NOTHING is left. Offer the other side first.
            if (error == null && stats != null && !stats.Cancelled && stats.TrianglesWritten == 0
                && sections.HasPlanes && sections.FromPlanes)
            {
                if (MessageBox.Show(
                        "Nothing is left after applying the section planes.\n\n" +
                        "Try the other side of the planes?\n" +
                        "(If that is right, switch \"Flip section exclusion side\" in Export setup to make it permanent.)",
                        "OBJ Export", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                {
                    sections = sections.Flipped();
                    stats = ExportWithProgress(doc, source, objPath, sections, st, out error);
                }
            }

            if (error != null || (stats != null && stats.Cancelled))
            {
                TryDelete(objPath);
                TryDelete(Path.ChangeExtension(objPath, ".mtl"));
            }

            if (error != null)
            {
                MessageBox.Show("Export failed:\n" + error.Message, "OBJ Export");
                return;
            }
            if (stats.Cancelled)
            {
                MessageBox.Show("Export cancelled. No files were kept.", "OBJ Export");
                return;
            }

            // "Write section diagnostics on empty exports": only when a section left nothing.
            if (st.WriteSectionDiagnostics && sections.HasPlanes && stats.TrianglesWritten == 0)
                stats.SectionDataSaved = WriteSectionDump(objPath, rawSectionJson);

            MessageBox.Show(BuildReport(stats, sections, objPath, st), "OBJ Export");
        }

        // ------------------------------------------------------------------ sectioning

        private static ExportStats ExportWithProgress(Document doc, ModelItemCollection source, string objPath,
                                                      SectionSet sections, ExportSettings st, out Exception error)
        {
            error = null;
            ExportStats stats = null;
            Progress progress = NwApp.BeginProgress("Export to OBJ", "Writing " + Path.GetFileName(objPath));
            try
            {
                stats = Export(doc, source, objPath, sections, st, progress);
            }
            catch (Exception ex)
            {
                error = ex;
            }
            finally
            {
                NwApp.EndProgress();
            }
            return stats;
        }

        private static bool WriteSectionDump(string objPath, string rawJson)
        {
            if (rawJson == null) return false;
            try
            {
                File.WriteAllText(Path.ChangeExtension(objPath, ".sections.json"), rawJson);
                return true;
            }
            catch { return false; /* diagnostics only */ }
        }

        private static SectionSet ReadSections(Document doc, ExportSettings st, out string rawJson)
        {
            rawJson = null;
            if (!st.IncludeSectioning) return new SectionSet();
            try
            {
                var view = doc.ActiveView;   // (var: 'View' is also a WinForms type)
                if (view == null) return new SectionSet();
                rawJson = view.GetClippingPlanes();
            }
            catch (Exception ex)
            {
                var s = new SectionSet();
                s.Warning = "The current sectioning could not be read (" + ex.Message + ").";
                return s;
            }
            return SectionParser.Parse(rawJson, st.SectionPlanesFlippedForParser);
        }

        // ------------------------------------------------------------------ export

        private struct Frame
        {
            public ModelItem Item;
            public double Lo, Hi; // share of the progress bar that belongs to this subtree
        }

        /// <summary>Everything the tree walk needs, so both walk strategies share the same per-node code.</summary>
        private sealed class WalkContext
        {
            public Stopwatch Total;
            public readonly Stopwatch Props = new Stopwatch();     // IsHidden / HasGeometry reads
            public readonly Stopwatch Children = new Stopwatch();  // child enumeration (manual walk)
            public readonly Stopwatch Extract = new Stopwatch();   // colour, bbox, geometry
            public readonly Stopwatch Bbox = new Stopwatch();      // group bounding boxes (pruning)
            public ExportStats Stats;
            public ExportSettings Settings;
            public SectionSet Sections;
            public ObjMeshWriter Writer;
            public TriangleCollector Collector;
            public Dictionary<string, string> Materials;
            public List<string> MtlLines;
            public Progress Progress;
            public long LastUpdate = -1000, LastLog = -100000;
            public int ObjectIndex;
            public ModelItem LastItem;     // most recently visited node (for the log only)
            public StreamWriter Log;       // null when logging is off

            public void LogLine(string text)
            {
                if (Log == null) return;
                try { Log.WriteLine(Total.Elapsed.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture).PadLeft(8) + " s  " + text); }
                catch { }
            }

            private string LastItemName()
            {
                try { return LastItem == null ? "-" : LastItem.DisplayName; } catch { return "?"; }
            }

            /// <summary>Refreshes the progress bar a few times per second. False = user cancelled.</summary>
            public bool Tick(double fraction)
            {
                long now = Total.ElapsedMilliseconds;
                if (now - LastUpdate < 250) return true;
                LastUpdate = now;
                Progress.Update(fraction);
                if (Log != null && now - LastLog >= 5000)
                {
                    LastLog = now;
                    LogLine("progress " + fraction.ToString("P1", CultureInfo.InvariantCulture) +
                            "  nodes " + Stats.NodesVisited.ToString("N0", CultureInfo.InvariantCulture) +
                            "  geometry items " + Stats.ItemsWithGeometry.ToString("N0", CultureInfo.InvariantCulture) +
                            "  groups pruned " + Stats.GroupsPruned.ToString("N0", CultureInfo.InvariantCulture) +
                            "  triangles " + Writer.TrianglesWritten.ToString("N0", CultureInfo.InvariantCulture) +
                            "  last: " + LastItemName());
                }
                if (IsCanceled(Progress)) { Stats.Cancelled = true; return false; }
                return true;
            }
        }

        /// <summary>
        /// Looks at one node: skips it if hidden, exports it if it has geometry, and (with a section
        /// active) decides whether its whole branch lies outside the section.
        /// </summary>
        /// <returns>false if the node is hidden.</returns>
        private static bool VisitNode(WalkContext c, ModelItem item, out bool hasGeometry, out bool prune)
        {
            prune = false;
            c.Stats.NodesVisited++;
            c.LastItem = item;
            c.Props.Start();
            bool hidden = item.IsHidden;
            hasGeometry = !hidden && item.HasGeometry;
            c.Props.Stop();
            if (hidden) { c.Stats.HiddenNodes++; return false; }

            if (hasGeometry)
            {
                c.Stats.ItemsWithGeometry++;
                bool first = c.Stats.ItemsWithGeometry == 1;
                c.Extract.Start();
                long t0 = c.Total.ElapsedMilliseconds;
                bool outside = ExportItem(item, c.ObjectIndex++, c.Sections, c.Writer, c.Collector, c.Materials, c.MtlLines, c.Stats, c.Settings.IncludeModelColors);
                c.Extract.Stop();
                if (first) c.Stats.FirstItemSeconds = (c.Total.ElapsedMilliseconds - t0) / 1000.0;
                prune = outside;   // its box includes everything below it
            }
            else if (c.Settings.FasterGeometryVerification && c.Sections.HasPlanes)
            {
                c.Bbox.Start();
                c.Stats.GroupsTested++;
                try
                {
                    var bb = item.BoundingBox();
                    var mn = bb.Min; var mx = bb.Max;
                    if (c.Sections.IsBoxFullyOutside(mn.X, mn.Y, mn.Z, mx.X, mx.Y, mx.Z, PrunePadFraction))
                    {
                        prune = true;
                        c.Stats.GroupsPruned++;
                    }
                }
                catch { /* unknown box: do not prune */ }
                c.Bbox.Stop();
            }
            return true;
        }

        /// <summary>
        /// Streams through the model: the OBJ is opened immediately and every geometry item is
        /// written as soon as the walk reaches it. Progress is approximate.
        /// </summary>
        private static ExportStats Export(Document doc, ModelItemCollection source, string objPath,
                                          SectionSet sections, ExportSettings st, Progress progress)
        {
            var stats = new ExportStats();
            string mtlPath = Path.ChangeExtension(objPath, ".mtl");

            // Scale from the model's units (as Navisworks reports them) to the chosen export unit.
            stats.ModelUnit = doc.Units.ToString();
            stats.ExportUnit = st.ExportUnit;
            double scale = UnitTable.Scale(stats.ModelUnit, st.ExportUnit);
            stats.ScaleFactor = scale;

            var c = new WalkContext();
            c.Total = Stopwatch.StartNew();
            c.Stats = stats;
            c.Settings = st;
            c.Sections = sections;
            c.Progress = progress;
            c.Materials = new Dictionary<string, string>(); // color key -> material name
            c.MtlLines = new List<string>();

            progress.Update(0.0);
            List<ModelItem> roots = GetRoots(source);
            stats.StartItems = roots.Count;

            if (st.WriteProgressLog)
            {
                try
                {
                    string logPath = ExportSettings.ProgressLogPath;
                    c.Log = new StreamWriter(logPath, false) { AutoFlush = true };
                    stats.LogPath = logPath;
                    c.LogLine("export started: " + roots.Count + " start item(s), walk = " +
                              (st.UseNavisworksEnumeration ? "native" : "manual") +
                              ", below geometry = " + WalkBelowGeometryItems +
                              ", section planes = " + sections.Planes.Count);
                }
                catch { c.Log = null; }
            }

            try
            {
            using (var writer = new ObjMeshWriter(objPath, st.AccuracyDecimals, st.ExportNormals, st.RemoveDuplicateGeometry))
            {
                writer.WriteLine("# Exported from Navisworks");
                if (st.IncludeModelColors) writer.WriteLine("mtllib " + Path.GetFileName(mtlPath));   // no colors = no material library

                c.Writer = writer;
                c.Collector = new TriangleCollector(writer, scale, st.ConvertZToY);

                if (st.UseNavisworksEnumeration) WalkNative(c, roots);
                else WalkManual(c, roots);

                progress.Update(1.0);

                stats.TrianglesIn = c.Collector.TrianglesIn;
                stats.TrianglesCut = c.Collector.TrianglesCut;
                stats.TrianglesRemovedBySection = c.Collector.TrianglesRemoved;
                stats.TrianglesWritten = writer.TrianglesWritten;
                stats.DuplicateTriangles = writer.DuplicateTriangles;
                stats.DegenerateTriangles = writer.DegenerateTriangles;
                stats.Vertices = writer.VertexCount;
                stats.Normals = writer.NormalCount;
            }

            if (!stats.Cancelled)
            {
                if (st.IncludeModelColors) File.WriteAllLines(mtlPath, c.MtlLines);
                stats.MaterialCount = c.Materials.Count;
                stats.FileBytes = new FileInfo(objPath).Length;
            }
            c.LogLine((stats.Cancelled ? "cancelled" : "finished") + ": nodes " + stats.NodesVisited +
                      ", geometry items " + stats.ItemsWithGeometry + ", triangles " + stats.TrianglesWritten);
            }
            finally
            {
                if (c.Log != null) c.Log.Dispose();
            }
            stats.Seconds = c.Total.Elapsed.TotalSeconds;
            stats.ExtractSeconds = c.Extract.Elapsed.TotalSeconds;
            stats.PropsSeconds = c.Props.Elapsed.TotalSeconds;
            stats.ChildrenSeconds = c.Children.Elapsed.TotalSeconds;
            stats.BboxSeconds = c.Bbox.Elapsed.TotalSeconds;
            return stats;
        }

        /// <summary>
        /// Navisworks enumerates the descendants itself. Work is split into units (the children of each
        /// start item) only so the progress bar can move; hidden start items / top-level items are
        /// pruned, deeper hidden parents are not (each node is checked on its own).
        /// </summary>
        private static void WalkNative(WalkContext c, List<ModelItem> roots)
        {
            bool geo, prn;
            for (int ri = 0; ri < roots.Count && !c.Stats.Cancelled; ri++)
            {
                ModelItem root = roots[ri];
                double rLo = (double)ri / roots.Count, rHi = (double)(ri + 1) / roots.Count;

                if (!VisitNode(c, root, out geo, out prn)) continue;   // hidden start item: skip its subtree

                var tops = new List<ModelItem>();
                foreach (ModelItem child in root.Children) tops.Add(child);

                for (int ti = 0; ti < tops.Count; ti++)
                {
                    double lo = rLo + (rHi - rLo) * ti / tops.Count;
                    if (!c.Tick(lo)) return;

                    ModelItem top = tops[ti];
                    if (top.IsHidden) continue;               // hidden top-level item: skip its subtree
                    c.LogLine("branch " + (ti + 1) + "/" + tops.Count + " starts: " + top.DisplayName);

                    foreach (ModelItem d in top.DescendantsAndSelf)
                    {
                        VisitNode(c, d, out geo, out prn);
                        if (!c.Tick(lo)) return;
                    }
                }
            }
        }

        /// <summary>Manual depth-first walk: exact pruning of hidden subtrees, finer progress, slower.</summary>
        private static void WalkManual(WalkContext c, List<ModelItem> roots)
        {
            var stack = new Stack<Frame>();
            for (int i = roots.Count - 1; i >= 0; i--)
            {
                Frame f;
                f.Item = roots[i];
                f.Lo = (double)i / roots.Count;
                f.Hi = (double)(i + 1) / roots.Count;
                stack.Push(f);
            }

            var kids = new List<ModelItem>();
            while (stack.Count > 0)
            {
                Frame frame = stack.Pop();
                if (!c.Tick(frame.Lo)) return;

                bool geo, prune;
                if (!VisitNode(c, frame.Item, out geo, out prune)) continue;   // hidden: skip item and its subtree
                if (prune) continue;                                           // outside the section: skip its subtree
                if (geo && !WalkBelowGeometryItems) continue;

                c.Children.Start();
                kids.Clear();
                foreach (ModelItem child in frame.Item.Children) kids.Add(child);
                c.Children.Stop();

                int n = kids.Count;
                for (int i = n - 1; i >= 0; i--)
                {
                    Frame cf;
                    cf.Item = kids[i];
                    cf.Lo = frame.Lo + (frame.Hi - frame.Lo) * i / n;
                    cf.Hi = frame.Lo + (frame.Hi - frame.Lo) * (i + 1) / n;
                    stack.Push(cf);
                }
            }
        }

        /// <returns>true if the item lies completely outside the section (nothing was exported).</returns>
        private static bool ExportItem(ModelItem item, int index, SectionSet sections, ObjMeshWriter writer,
                                       TriangleCollector collector, Dictionary<string, string> materials,
                                       List<string> mtlLines, ExportStats stats, bool includeColors)
        {
            // Which section planes actually cut this item? Skip it if it is entirely cut away.
            ClipPlane[] active = ActivePlanes(item, sections, ref stats.ItemsSkippedBySection);
            if (active == null) return true;

            // With colors off no material is looked up or written at all (no usemtl lines, no .mtl file).
            writer.BeginObject(Sanitize(item.DisplayName, index), includeColors ? GetMaterial(item, materials, mtlLines) : null);
            collector.SetActivePlanes(active);

            NwCom.InwOaPath path = ComApiBridge.ToInwOaPath(item);
            foreach (NwCom.InwOaFragment3 frag in path.Fragments())
            {
                collector.SetTransform((NwCom.InwLTransform3f3)frag.GetLocalToWorldMatrix());
                frag.GenerateSimplePrimitives(NwCom.nwEVertexProperty.eNORMAL, collector);
            }
            return false;
        }

        /// <summary>
        /// Start points of the walk. Items that sit below another selected item are dropped (the walk
        /// reaches them anyway - exporting both was a source of duplicate geometry), as are items
        /// under a hidden parent. The only hash set is over these start items, not the whole tree.
        /// </summary>
        private static List<ModelItem> GetRoots(ModelItemCollection source)
        {
            var all = new List<ModelItem>();
            foreach (ModelItem it in source) all.Add(it);
            var set = new HashSet<ModelItem>(all);

            var roots = new List<ModelItem>(all.Count);
            foreach (ModelItem it in all)
            {
                bool skip = false;
                foreach (ModelItem a in it.Ancestors)
                {
                    if (a.IsHidden || set.Contains(a)) { skip = true; break; }
                }
                if (!skip) roots.Add(it);
            }
            return roots;
        }

        private static readonly ClipPlane[] NoPlanes = new ClipPlane[0];

        /// <returns>null = item is completely outside the section; otherwise the planes that cut it.</returns>
        private static ClipPlane[] ActivePlanes(ModelItem item, SectionSet sections, ref int skippedCounter)
        {
            if (!sections.HasPlanes) return NoPlanes;

            try
            {
                var bb = item.BoundingBox();
                var mn = bb.Min; var mx = bb.Max;
                if (mn.X <= mx.X && mn.Y <= mx.Y && mn.Z <= mx.Z)
                {
                    bool outside;
                    ClipPlane[] active = sections.ActivePlanesFor(mn.X, mn.Y, mn.Z, mx.X, mx.Y, mx.Z, out outside);
                    if (outside) { skippedCounter++; return null; }
                    return active;
                }
            }
            catch { /* fall through: just clip against everything */ }

            return sections.Planes.ToArray();
        }

        // Progress.IsCanceled / Canceled: the property name differs between API versions,
        // so look it up instead of binding to it at compile time.
        private static readonly PropertyInfo CancelProperty = FindCancelProperty();

        private static PropertyInfo FindCancelProperty()
        {
            foreach (string n in new[] { "IsCanceled", "Canceled", "IsCancelled", "Cancelled" })
            {
                PropertyInfo pi = typeof(Progress).GetProperty(n);
                if (pi != null && pi.PropertyType == typeof(bool)) return pi;
            }
            return null;
        }

        private static bool IsCanceled(Progress p)
        {
            if (CancelProperty == null) return false;
            try { return (bool)CancelProperty.GetValue(p, null); } catch { return false; }
        }

        private static string BuildReport(ExportStats s, SectionSet sections, string objPath, ExportSettings st)
        {
            var ci = CultureInfo.CurrentCulture;
            var sb = new System.Text.StringBuilder();
            sb.AppendLine("Exported " + s.TrianglesWritten.ToString("N0", ci) + " triangles to:");
            sb.AppendLine(objPath);
            if (!st.DetailedSummary) return sb.ToString();   // short summary: just these two lines

            sb.AppendLine();
            sb.AppendLine("File size: " + (s.FileBytes / (1024.0 * 1024.0)).ToString("N1", ci) + " MB");
            sb.AppendLine("Units: model " + s.ModelUnit + " -> " +
                          (string.IsNullOrEmpty(s.ExportUnit) ? "same (no scaling)" : s.ExportUnit +
                           " (x " + s.ScaleFactor.ToString("0.######", ci) + ")") +
                          ",  accuracy " + ExportSettings.AccuracyText(st.AccuracyDecimals));
            double other = s.Seconds - s.ExtractSeconds - s.PropsSeconds - s.ChildrenSeconds - s.BboxSeconds;
            sb.AppendLine("Time: " + s.Seconds.ToString("N1", ci) + " s total");
            sb.AppendLine("  geometry/colour extraction: " + s.ExtractSeconds.ToString("N1", ci) + " s  (first item " +
                          s.FirstItemSeconds.ToString("N1", ci) + " s, " + s.ItemsWithGeometry.ToString("N0", ci) + " items)");
            sb.AppendLine("  start items: " + s.StartItems + ",  hidden nodes skipped: " + s.HiddenNodes.ToString("N0", ci));
            sb.AppendLine("  tree walk: " + s.NodesVisited.ToString("N0", ci) + " nodes  -  property reads " +
                          s.PropsSeconds.ToString("N1", ci) + " s, child lookups " + s.ChildrenSeconds.ToString("N1", ci) +
                          " s, enumeration/other " + other.ToString("N1", ci) + " s");
            if (s.GroupsTested > 0)
                sb.AppendLine("  section pruning: " + s.GroupsTested.ToString("N0", ci) + " groups tested, " +
                              s.GroupsPruned.ToString("N0", ci) + " branches skipped (box tests " +
                              s.BboxSeconds.ToString("N1", ci) + " s)");
            if (s.LogPath != null) sb.AppendLine("Progress log: " + s.LogPath);
            sb.AppendLine("Colors: " + (st.IncludeModelColors ? "included (" + s.MaterialCount.ToString("N0", ci) + " materials)" : "not included"));
            sb.AppendLine("Shared vertices: " + s.Vertices.ToString("N0", ci) +
                          (st.ExportNormals ? "   normals: " + s.Normals.ToString("N0", ci) : "   normals: off"));
            sb.AppendLine("Duplicate triangles removed: " + s.DuplicateTriangles.ToString("N0", ci) +
                          (st.RemoveDuplicateGeometry ? "" : "  (removal is off)"));
            sb.AppendLine("Zero-area triangles removed: " + s.DegenerateTriangles.ToString("N0", ci));

            if (sections.HasPlanes)
            {
                sb.AppendLine();
                sb.AppendLine("Sectioning applied: " + sections.Summary);
                sb.AppendLine("  triangles cut by the section: " + s.TrianglesCut.ToString("N0", ci));
                sb.AppendLine("  triangles removed by the section: " +
                              (s.TrianglesRemovedBySection).ToString("N0", ci) +
                              "  (+ " + s.ItemsSkippedBySection.ToString("N0", ci) + " whole items outside it)");
                if (s.TrianglesWritten == 0)
                {
                    sb.AppendLine("  Nothing is left after sectioning. If that is unexpected, the section side may be " +
                                  "inverted (\"Flip section exclusion side\" in Export setup) or the section data is not " +
                                  "read correctly (switch on \"Write section diagnostics on empty exports\" and send the file).");
                }
                if (s.TrianglesWritten == 0)
                    sb.Append(sections.Describe());
                if (s.SectionDataSaved)
                    sb.AppendLine("  Section data saved as " + Path.GetFileName(Path.ChangeExtension(objPath, ".sections.json")));
            }
            else if (!string.IsNullOrEmpty(sections.Summary) && sections.Summary != "No sectioning active")
            {
                sb.AppendLine();
                sb.AppendLine("Sectioning: " + sections.Summary + ".");
            }
            return sb.ToString();
        }

        private static void TryDelete(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }

        private static string GetMaterial(ModelItem item, Dictionary<string, string> materials, List<string> mtlLines)
        {
            double r = 0.7, g = 0.7, b = 0.7;
            try
            {
                var c = item.Geometry.ActiveColor;
                r = c.R; g = c.G; b = c.B;
            }
            catch { /* fall back to grey */ }

            string key = string.Format(CultureInfo.InvariantCulture, "{0:F3} {1:F3} {2:F3}", r, g, b);
            string name;
            if (!materials.TryGetValue(key, out name))
            {
                name = "mat_" + materials.Count;
                materials[key] = name;
                mtlLines.Add("newmtl " + name);
                mtlLines.Add("Kd " + key);
                mtlLines.Add("Ka 0 0 0");
                mtlLines.Add("d 1.0");
                mtlLines.Add("");
            }
            return name;
        }

        private static string Sanitize(string name, int index)
        {
            if (string.IsNullOrWhiteSpace(name)) return "item_" + index;
            return name.Replace(' ', '_').Replace('\n', '_').Replace('\r', '_') + "_" + index;
        }
    }

    internal class ExportStats
    {
        public bool Cancelled;
        public int ItemsWithGeometry;
        public int ItemsSkippedBySection; // field (not property) so it can be passed by ref
        public long TrianglesIn, TrianglesCut, TrianglesRemovedBySection;
        public int TrianglesWritten, DuplicateTriangles, DegenerateTriangles, Vertices, Normals;
        public long FileBytes;
        public double Seconds, ExtractSeconds, FirstItemSeconds, PropsSeconds, ChildrenSeconds, BboxSeconds;
        public long NodesVisited, GroupsTested, GroupsPruned, HiddenNodes;
        public int StartItems;
        public string LogPath;
        public bool SectionDataSaved;
        public int MaterialCount;
        public string ModelUnit, ExportUnit;
        public double ScaleFactor = 1.0;
    }

    /// <summary>
    /// Receives triangles from Navisworks for one fragment at a time, transforms them to
    /// world space, clips them against the active section planes, converts units/orientation
    /// and hands them to the OBJ writer.
    /// </summary>
    internal class TriangleCollector : NwCom.InwSimplePrimitivesCB
    {
        private readonly ObjMeshWriter _out;
        private readonly double _scale;
        private readonly bool _yUp;
        private readonly SectionClipper _clipper = new SectionClipper();
        private ClipPlane[] _planes = new ClipPlane[0];
        private readonly double[] _m = new double[16];
        private bool _flip;

        public long TrianglesIn { get; private set; }
        public long TrianglesCut { get; private set; }
        public long TrianglesRemoved { get; private set; }

        public TriangleCollector(ObjMeshWriter output, double scale, bool yUp)
        {
            _out = output; _scale = scale; _yUp = yUp;
        }

        public void SetActivePlanes(ClipPlane[] planes)
        {
            _planes = planes ?? new ClipPlane[0];
        }

        public void SetTransform(NwCom.InwLTransform3f3 t)
        {
            Array a = (Array)(object)t.Matrix; // 1-based, 16 elements, row-vector convention
            for (int i = 0; i < 16; i++) _m[i] = Convert.ToDouble(a.GetValue(i + 1));

            // Mirroring transforms reverse winding; detect via 3x3 determinant sign.
            double det =
                _m[0] * (_m[5] * _m[10] - _m[6] * _m[9]) -
                _m[1] * (_m[4] * _m[10] - _m[6] * _m[8]) +
                _m[2] * (_m[4] * _m[9] - _m[5] * _m[8]);
            _flip = det < 0;
        }

        public void Triangle(NwCom.InwSimpleVertex v1, NwCom.InwSimpleVertex v2, NwCom.InwSimpleVertex v3)
        {
            TrianglesIn++;
            Vtx a = ToWorld(v1), b = ToWorld(v2), c = ToWorld(v3);
            if (_flip) { Vtx t = b; b = c; c = t; }

            if (_planes.Length == 0)
            {
                Emit(a, b, c);
                return;
            }

            int n = _clipper.Clip(a, b, c, _planes);
            if (n == 0) { TrianglesRemoved++; return; }
            if (_clipper.Modified) TrianglesCut++;

            Vtx[] poly = _clipper.Result;
            for (int i = 1; i < n - 1; i++) Emit(poly[0], poly[i], poly[i + 1]);
        }

        // Lines, points and snap points aren't exported.
        public void Line(NwCom.InwSimpleVertex v1, NwCom.InwSimpleVertex v2) { }
        public void Point(NwCom.InwSimpleVertex v1) { }
        public void SnapPoint(NwCom.InwSimpleVertex v1) { }

        private void Emit(Vtx a, Vtx b, Vtx c)
        {
            _out.AddTriangle(ToOutput(a), ToOutput(b), ToOutput(c));
        }

        /// <summary>Local -> world (Navisworks document units, Navisworks axes).</summary>
        private Vtx ToWorld(NwCom.InwSimpleVertex v)
        {
            Array c = (Array)(object)v.coord;
            Array n = (Array)(object)v.normal;

            double x = Convert.ToDouble(c.GetValue(1));
            double y = Convert.ToDouble(c.GetValue(2));
            double z = Convert.ToDouble(c.GetValue(3));

            Vtx r;
            // Position: p' = p * M (row vectors, translation in last row)
            r.X = x * _m[0] + y * _m[4] + z * _m[8] + _m[12];
            r.Y = x * _m[1] + y * _m[5] + z * _m[9] + _m[13];
            r.Z = x * _m[2] + y * _m[6] + z * _m[10] + _m[14];

            double nx = Convert.ToDouble(n.GetValue(1));
            double ny = Convert.ToDouble(n.GetValue(2));
            double nz = Convert.ToDouble(n.GetValue(3));

            // Normal: rotation part only, then normalise (fine for uniform scale)
            r.NX = nx * _m[0] + ny * _m[4] + nz * _m[8];
            r.NY = nx * _m[1] + ny * _m[5] + nz * _m[9];
            r.NZ = nx * _m[2] + ny * _m[6] + nz * _m[10];
            double len = Math.Sqrt(r.NX * r.NX + r.NY * r.NY + r.NZ * r.NZ);
            if (len > 1e-12) { r.NX /= len; r.NY /= len; r.NZ /= len; }
            if (_flip) { r.NX = -r.NX; r.NY = -r.NY; r.NZ = -r.NZ; }
            return r;
        }

        /// <summary>World -> output (scaled to metres, optionally Z-up to Y-up).</summary>
        private Vtx ToOutput(Vtx v)
        {
            v.X *= _scale; v.Y *= _scale; v.Z *= _scale;
            if (_yUp)
            {
                // (x, y, z) Z-up  ->  (x, z, -y) Y-up
                double ty = v.Y; v.Y = v.Z; v.Z = -ty;
                double tny = v.NY; v.NY = v.NZ; v.NZ = -tny;
            }
            return v;
        }
    }
}
