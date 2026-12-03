using System;
using System.Collections.Generic;
using System.IO;
using System.Globalization;
using ObjExporterPlugin;

static class T
{
    static int fails = 0;
    static void Check(bool ok, string name) { Console.WriteLine((ok ? "PASS  " : "FAIL  ") + name); if (!ok) fails++; }
    static bool Near(double a, double b, double e) { return Math.Abs(a - b) < e; }

    static Vtx V(double x, double y, double z, double nx, double ny, double nz)
    { Vtx v; v.X = x; v.Y = y; v.Z = z; v.NX = nx; v.NY = ny; v.NZ = nz; return v; }

    // unit cube [0,1]^3, 12 triangles, flat normals, outward winding
    static List<Vtx[]> Cube(double ox, double oy, double oz, double s)
    {
        var t = new List<Vtx[]>();
        Action<double[], double[], double[], double[], double[]> quad = (p0, p1, p2, p3, n) =>
        {
            Vtx a = V(ox + p0[0] * s, oy + p0[1] * s, oz + p0[2] * s, n[0], n[1], n[2]);
            Vtx b = V(ox + p1[0] * s, oy + p1[1] * s, oz + p1[2] * s, n[0], n[1], n[2]);
            Vtx c = V(ox + p2[0] * s, oy + p2[1] * s, oz + p2[2] * s, n[0], n[1], n[2]);
            Vtx d = V(ox + p3[0] * s, oy + p3[1] * s, oz + p3[2] * s, n[0], n[1], n[2]);
            t.Add(new[] { a, b, c }); t.Add(new[] { a, c, d });
        };
        quad(new double[]{0,0,0}, new double[]{0,1,0}, new double[]{1,1,0}, new double[]{1,0,0}, new double[]{0,0,-1}); // bottom
        quad(new double[]{0,0,1}, new double[]{1,0,1}, new double[]{1,1,1}, new double[]{0,1,1}, new double[]{0,0,1});  // top
        quad(new double[]{0,0,0}, new double[]{1,0,0}, new double[]{1,0,1}, new double[]{0,0,1}, new double[]{0,-1,0}); // front
        quad(new double[]{0,1,0}, new double[]{0,1,1}, new double[]{1,1,1}, new double[]{1,1,0}, new double[]{0,1,0}); // back
        quad(new double[]{0,0,0}, new double[]{0,0,1}, new double[]{0,1,1}, new double[]{0,1,0}, new double[]{-1,0,0}); // left
        quad(new double[]{1,0,0}, new double[]{1,1,0}, new double[]{1,1,1}, new double[]{1,0,1}, new double[]{1,0,0});  // right
        return t;
    }

    static double Area(Vtx a, Vtx b, Vtx c)
    {
        double ux = b.X - a.X, uy = b.Y - a.Y, uz = b.Z - a.Z, vx = c.X - a.X, vy = c.Y - a.Y, vz = c.Z - a.Z;
        double cx = uy * vz - uz * vy, cy = uz * vx - ux * vz, cz = ux * vy - uy * vx;
        return 0.5 * Math.Sqrt(cx * cx + cy * cy + cz * cz);
    }

    static void ClipAll(List<Vtx[]> mesh, ClipPlane[] planes, out double area, out int tris, out double maxSide, out int cut, out int removed)
    {
        var c = new SectionClipper();
        area = 0; tris = 0; maxSide = double.MinValue; cut = 0; removed = 0;
        foreach (var t in mesh)
        {
            int n = c.Clip(t[0], t[1], t[2], planes);
            if (n == 0) { removed++; continue; }
            if (c.Modified) cut++;
            for (int i = 1; i < n - 1; i++)
            {
                area += Area(c.Result[0], c.Result[i], c.Result[i + 1]); tris++;
                foreach (var p in planes)
                    foreach (var v in new[] { c.Result[0], c.Result[i], c.Result[i + 1] })
                        maxSide = Math.Max(maxSide, p.Side(v.X, v.Y, v.Z));
            }
        }
    }

    static void Main()
    {
        var cube = Cube(0, 0, 0, 1);
        double area; int tris, cut, removed; double maxSide;

        // --- clipping
        ClipAll(cube, new ClipPlane[0], out area, out tris, out maxSide, out cut, out removed);
        Check(Near(area, 6.0, 1e-9) && tris == 12, "no planes: area 6, 12 tris");

        ClipAll(cube, new[] { new ClipPlane(0, 0, 1, 0.5) }, out area, out tris, out maxSide, out cut, out removed);
        Check(Near(area, 3.0, 1e-9), "z<=0.5: kept surface area = 3.0 (got " + area + ")");
        Check(maxSide <= 1e-7, "z<=0.5: no output vertex above the plane");
        Check(removed == 2, "z<=0.5: the 2 top triangles removed (got " + removed + ")");
        Check(cut == 8, "z<=0.5: the 8 side-wall triangles that cross the plane were cut (got " + cut + ")");

        ClipAll(cube, new[] { new ClipPlane(0, 0, -1, -0.5) }, out area, out tris, out maxSide, out cut, out removed);
        Check(Near(area, 3.0, 1e-9), "z>=0.5 (flipped plane): area = 3.0");

        // two planes: z<=0.5 and x<=0.25
        ClipAll(cube, new[] { new ClipPlane(0, 0, 1, 0.5), new ClipPlane(1, 0, 0, 0.25) }, out area, out tris, out maxSide, out cut, out removed);
        // kept: bottom 0.25, front 0.25*0.5, back 0.125, left 0.5, top removed, right removed => 0.25+0.125+0.125+0.5 = 1.0
        Check(Near(area, 1.0, 1e-9) && maxSide <= 1e-7, "two planes: area = 1.0 (got " + area + ")");

        // everything outside
        ClipAll(cube, new[] { new ClipPlane(0, 0, 1, -5) }, out area, out tris, out maxSide, out cut, out removed);
        Check(tris == 0 && removed == 12, "plane below model: everything removed");

        // plane exactly on a face (z<=1): nothing should change
        ClipAll(cube, new[] { new ClipPlane(0, 0, 1, 1.0) }, out area, out tris, out maxSide, out cut, out removed);
        Check(Near(area, 6.0, 1e-9) && cut == 0, "plane coincident with top face: nothing cut");

        // normals interpolate & stay unit length
        {
            var c = new SectionClipper();
            Vtx a = V(0, 0, 0, 0, 0, 1), b = V(1, 0, 0, 1, 0, 0), d = V(0, 1, 0, 0, 1, 0);
            int n = c.Clip(a, b, d, new[] { new ClipPlane(1, 0, 0, 0.5) });
            bool unit = true;
            for (int i = 0; i < n; i++) { var v = c.Result[i]; unit &= Near(Math.Sqrt(v.NX * v.NX + v.NY * v.NY + v.NZ * v.NZ), 1, 1e-9); }
            Check(n == 4 && unit, "clipped triangle -> quad with unit normals");
        }

        // --- item bbox filter
        {
            var set = new SectionSet();
            set.Planes.Add(new ClipPlane(0, 0, 1, 0.5));
            bool outside;
            var act = set.ActivePlanesFor(0, 0, 0, 1, 1, 1, out outside);
            Check(!outside && act.Length == 1, "bbox crossing plane: plane active");
            act = set.ActivePlanesFor(0, 0, 0, 1, 1, 0.4, out outside);
            Check(!outside && act.Length == 0, "bbox fully inside: no clipping needed");
            act = set.ActivePlanesFor(0, 0, 0.6, 1, 1, 1, out outside);
            Check(outside, "bbox fully outside: item skipped");
        }

        // --- group pruning: IsBoxFullyOutside (must never prune a box that overlaps or encloses the section)
        {
            // section box x 0..10, y 0..10, z 0..10 as 6 planes (via the JSON parser, like the real thing)
            var sec = SectionParser.Parse("{\"OrientedBox\":{\"Box\":[[0,0,0],[10,10,10]],\"Rotation\":[0,0,0]},\"Enabled\":true}", false);
            Check(sec.Planes.Count == 6, "prune setup: section box = 6 planes");
            Check(!sec.IsBoxFullyOutside(2, 2, 2, 5, 5, 5, 0.01), "prune: group fully inside the section is not skipped");
            Check(!sec.IsBoxFullyOutside(-500, -500, -500, 500, 500, 500, 0.01), "prune: group MUCH BIGGER than the section box (encloses it) is not skipped");
            Check(!sec.IsBoxFullyOutside(-100, 4, 4, 100, 5, 5, 0.01), "prune: long thin group crossing the box with no corner inside is not skipped");
            Check(!sec.IsBoxFullyOutside(8, 8, 8, 20, 20, 20, 0.01), "prune: group overlapping a corner is not skipped");
            Check(sec.IsBoxFullyOutside(20, 0, 0, 30, 10, 10, 0.01), "prune: group entirely beside the box (x>10) is skipped");
            Check(sec.IsBoxFullyOutside(0, 0, -30, 10, 10, -20, 0.01), "prune: group entirely below the box is skipped");
            Check(!sec.IsBoxFullyOutside(10.05, 0, 0, 20, 10, 10, 0.01), "prune: safety margin keeps a group that is only 0.05 outside a 9.95-wide box");
            Check(sec.IsBoxFullyOutside(11, 0, 0, 12, 10, 10, 0.01), "prune: margin does not stop a clearly outside group");

            // thin slice kept between two planes: z in [1.0,1.2]; a column 0..3 crosses it
            var slice = new SectionSet();
            slice.Planes.Add(new ClipPlane(0, 0, 1, 1.2));
            slice.Planes.Add(new ClipPlane(0, 0, -1, -1.0));
            Check(!slice.IsBoxFullyOutside(0, 0, 0, 1, 1, 3, 0.01), "prune: column 0..3 crossing a slice 1.0..1.2 is not skipped");
            Check(slice.IsBoxFullyOutside(0, 0, 1.5, 1, 1, 3, 0.01), "prune: group above the slice is skipped");

            // empty / inverted / NaN boxes are never pruned
            Check(!sec.IsBoxFullyOutside(5, 5, 5, -5, -5, -5, 0.01), "prune: inverted (empty) box -> unknown, not skipped");
            Check(!sec.IsBoxFullyOutside(double.NaN, 0, 0, 1, 1, 1, 0.01), "prune: NaN box -> unknown, not skipped");
            Check(!new SectionSet().IsBoxFullyOutside(100, 100, 100, 200, 200, 200, 0.01), "prune: no section -> never skipped");

            // consistency with clipping: anything the pruner skips must produce zero triangles when clipped
            var rnd = new Random(7);
            int skipped = 0, bad = 0;
            var clip = new SectionClipper();
            for (int i = 0; i < 20000; i++)
            {
                double cx = rnd.NextDouble() * 60 - 25, cy = rnd.NextDouble() * 60 - 25, cz = rnd.NextDouble() * 60 - 25;
                double sx = rnd.NextDouble() * 20 + 0.01, sy = rnd.NextDouble() * 20 + 0.01, sz = rnd.NextDouble() * 20 + 0.01;
                if (!sec.IsBoxFullyOutside(cx, cy, cz, cx + sx, cy + sy, cz + sz, 0.01)) continue;
                skipped++;
                // any triangle inside that box must be clipped away completely
                for (int k = 0; k < 3; k++)
                {
                    Vtx a = V(cx + rnd.NextDouble() * sx, cy + rnd.NextDouble() * sy, cz + rnd.NextDouble() * sz, 0, 0, 1);
                    Vtx b = V(cx + rnd.NextDouble() * sx, cy + rnd.NextDouble() * sy, cz + rnd.NextDouble() * sz, 0, 0, 1);
                    Vtx c = V(cx + rnd.NextDouble() * sx, cy + rnd.NextDouble() * sy, cz + rnd.NextDouble() * sz, 0, 0, 1);
                    if (clip.Clip(a, b, c, sec.Planes.ToArray()) != 0) bad++;
                }
            }
            Check(skipped > 1000 && bad == 0, "prune: random boxes - " + skipped + " skipped, " + bad + " would have produced geometry (must be 0)");
        }

        // --- six section PLANES enclosing a volume: why a wrong side leaves NOTHING (not "the other half")
        {
            string six = "{\"Enabled\":true,\"Planes\":[" +
                "{\"Enabled\":true,\"Normal\":[1,0,0],\"Distance\":1},{\"Enabled\":true,\"Normal\":[-1,0,0],\"Distance\":0}," +
                "{\"Enabled\":true,\"Normal\":[0,1,0],\"Distance\":1},{\"Enabled\":true,\"Normal\":[0,-1,0],\"Distance\":0}," +
                "{\"Enabled\":true,\"Normal\":[0,0,1],\"Distance\":1},{\"Enabled\":true,\"Normal\":[0,0,-1],\"Distance\":0}]}";
            var set = SectionParser.Parse(six, false);
            Check(set.Planes.Count == 6 && set.FromPlanes, "planes: 6 planes parsed, marked as plane mode");

            // a big flat sheet at z=0.5 crossing the enclosed unit volume
            var sheet = new List<Vtx[]>();
            Vtx s1 = V(-5, -5, 0.5, 0, 0, 1), s2 = V(5, -5, 0.5, 0, 0, 1), s3 = V(5, 5, 0.5, 0, 0, 1), s4 = V(-5, 5, 0.5, 0, 0, 1);
            sheet.Add(new[] { s1, s2, s3 }); sheet.Add(new[] { s1, s3, s4 });

            double ar; int tr, cu, rm; double ms2;
            ClipAll(sheet, set.Planes.ToArray(), out ar, out tr, out ms2, out cu, out rm);
            Check(Near(ar, 1.0, 1e-9), "planes: assumed side keeps the 1x1 part inside the volume (area " + ar + ")");

            var flipped = set.Flipped();
            ClipAll(sheet, flipped.Planes.ToArray(), out ar, out tr, out ms2, out cu, out rm);
            Check(tr == 0, "planes: opposite side of ALL six planes keeps nothing at all (tris=" + tr + ") - not 'the outside'");

            // one single plane: the opposite side keeps the other half
            var one = new SectionSet(); one.Planes.Add(new ClipPlane(0, 0, 1, 0.5));
            ClipAll(cube, one.Planes.ToArray(), out ar, out tr, out ms2, out cu, out rm);
            double a1 = ar;
            ClipAll(cube, one.Flipped().Planes.ToArray(), out ar, out tr, out ms2, out cu, out rm);
            Check(Near(a1, 3.0, 1e-9) && Near(ar, 3.0, 1e-9), "planes: one plane flipped keeps the other half");
            Check(set.Describe().Contains("plane 6") && set.Flipped().Summary.Contains("opposite"), "planes: Describe/Flipped helpers work");

            // a section box must NOT be marked as plane mode (it is never auto-flipped)
            var bx = SectionParser.Parse("{\"OrientedBox\":{\"Box\":[[0,0,0],[1,1,1]],\"Rotation\":[0,0,0]},\"Enabled\":true}", false);
            Check(bx.HasPlanes && !bx.FromPlanes, "box: 6 planes but not plane mode");
        }

        // --- unit table / export unit scaling
        {
            Check(Near(UnitTable.Scale("Meters", "Millimeters"), 1000.0, 1e-9), "units: model m -> export mm = x1000");
            Check(Near(UnitTable.Scale("Centimeters", "Meters"), 0.01, 1e-12), "units: model cm -> export m = x0.01");
            Check(Near(UnitTable.Scale("Inches", "Millimeters"), 25.4, 1e-9), "units: model inch -> export mm = x25.4");
            Check(Near(UnitTable.Scale("Feet", "Inches"), 12.0, 1e-9), "units: model ft -> export inch = x12");
            Check(Near(UnitTable.Scale("Meters", "Meters"), 1.0, 1e-12), "units: same unit = x1");
            Check(Near(UnitTable.Scale("Meters", ""), 1.0, 1e-12) && Near(UnitTable.Scale("Centimeters", ""), 1.0, 1e-12), "units: empty export unit = no scaling");
            Check(UnitTable.Names.Length == 11 && UnitTable.IsKnown("Microinches") && !UnitTable.IsKnown("Parsecs"), "units: 11 known units");
            bool allPositive = true; foreach (var n in UnitTable.Names) allPositive &= UnitTable.MetersPerUnit(n) > 0;
            Check(allPositive, "units: every listed unit has a size");
        }

        // --- settings file (NavisworksExportToOBJ_UserDefaults)
        {
            string dir = Path.Combine(Path.GetTempPath(), "objexp_test_" + Guid.NewGuid().ToString("N"));
            string tmp = Path.Combine(dir, "NavisworksExportToOBJ_UserDefaults");

            var d = new ExportSettings();
            Check(!d.ConvertZToY && d.ExportUnit == "" && d.AccuracyDecimals == 4 && d.IncludeSectioning && d.IncludeModelColors
                  && d.FasterGeometryVerification && d.ExportNormals && d.RemoveDuplicateGeometry
                  && !d.UseNavisworksEnumeration && !d.WriteSectionDiagnostics && !d.FlipSectionSide,
                  "settings: defaults match the tested setup (flip section exclusion side is OFF = standard)");
            Check(!d.WriteProgressLog && !d.DetailedSummary, "settings: progress log and detailed summary are off by default");
            Check(ExportSettings.Load(tmp).AccuracyDecimals == 4 && ExportSettings.Load(tmp).Problems.Count == 0, "settings: missing file -> defaults, no complaints");

            var c = new ExportSettings();
            c.ConvertZToY = true; c.ExportUnit = "Millimeters"; c.AccuracyDecimals = -1; c.IncludeSectioning = false; c.IncludeModelColors = false;
            c.DetailedSummary = true; c.FasterGeometryVerification = false; c.ExportNormals = false; c.RemoveDuplicateGeometry = false;
            c.UseNavisworksEnumeration = true; c.WriteProgressLog = true; c.WriteSectionDiagnostics = true; c.FlipSectionSide = false;
            c.Save(tmp);
            var r = ExportSettings.Load(tmp);
            Check(r.ConvertZToY && r.ExportUnit == "Millimeters" && r.AccuracyDecimals == -1 && !r.IncludeSectioning && !r.IncludeModelColors
                  && r.DetailedSummary && !r.FasterGeometryVerification && !r.ExportNormals && !r.RemoveDuplicateGeometry
                  && r.UseNavisworksEnumeration && r.WriteProgressLog && r.WriteSectionDiagnostics && !r.FlipSectionSide
                  && r.Problems.Count == 0, "settings: every value survives save + load, no complaints");

            bool allOk = true;
            foreach (int dec in ExportSettings.AccuracyChoices)
            { var x = new ExportSettings(); x.AccuracyDecimals = dec; x.Save(tmp); allOk &= ExportSettings.Load(tmp).AccuracyDecimals == dec; }
            foreach (string u in UnitTable.Names)
            { var x = new ExportSettings(); x.ExportUnit = u; x.Save(tmp); allOk &= ExportSettings.Load(tmp).ExportUnit == u; }
            Check(allOk, "settings: all 7 accuracy choices and all 11 units survive save + load");

            // the file itself: only the lines, nothing else
            new ExportSettings().Save(tmp);
            byte[] raw = File.ReadAllBytes(tmp);
            string text = System.Text.Encoding.ASCII.GetString(raw);
            bool ascii = true; foreach (byte bt in raw) ascii &= bt < 128;
            bool crlfOnly = text.Replace("\r\n", "").IndexOf('\n') < 0 && text.IndexOf("\r\n") > 0;
            Check(ascii && crlfOnly, "settings file: plain ASCII, Windows (CRLF) line endings, no BOM");

            string[] expected =
            {
                "Convert Z-axis to Y-axis: false", "Export units: Same as model", "Export accuracy: 0.0001", "Including sectioning export: true",
                "Include model colors in export: true",
                "Faster geometry verification: true", "Export vertex normals: true", "Remove duplicate geometry: true",
                "Use Navisworks enumeration: false", "Write progress log: false", "Write section diagnostics on empty exports: false",
                "Flip section exclusion side: false", "Detailed export summary: false"
            };
            string[] got = text.Split(new[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries);
            bool same = got.Length == expected.Length;
            for (int i = 0; same && i < expected.Length; i++) same &= got[i] == expected[i];
            Check(same, "settings file: exactly 13 'Name: value' lines, in dialog order" + (same ? "" : " - got: " + string.Join(" / ", got)));
            Check(!text.Contains("#") && !text.Contains("[") && text.Split('\n').Length == 14, "settings file: no comments, no headings, no blank lines");

            // an edit in Notepad: odd spacing/case, yes/off/1, decimal comma, '=' instead of ':', comments
            File.WriteAllText(tmp,
                "# my edits\r\n[General]\r\n" +
                "  convert z-axis   to y-axis =  YES\r\n" +
                "EXPORT UNITS: millimeters\r\n" +
                "Export accuracy: 0,001\r\n" +
                "Including sectioning export = off\r\n" +
                "; another comment\r\n" +
                "Detailed export summary: 1\r\n" +
                "Write section diagnostics on empty exports: True\r\n");
            var ed = ExportSettings.Load(tmp);
            Check(ed.ConvertZToY && ed.ExportUnit == "Millimeters" && ed.AccuracyDecimals == 3 && !ed.IncludeSectioning
                  && ed.DetailedSummary && ed.WriteSectionDiagnostics && ed.Problems.Count == 0,
                  "settings: Notepad edits (case, spacing, yes/off/1, decimal comma, ':' or '=', comments) are understood");
            Check(ed.ExportNormals && !ed.FlipSectionSide, "settings: lines that are missing keep their defaults");

            File.WriteAllText(tmp, "Export units: Same as model\r\nExport accuracy: All decimals\r\n");
            var alt = ExportSettings.Load(tmp);
            Check(alt.ExportUnit == "" && alt.AccuracyDecimals == -1 && alt.Problems.Count == 0, "settings: 'Same as model' and 'All decimals' are read");

            File.WriteAllText(tmp,
                "Export accuracy: 0.05\r\nExport units: Parsecs\r\nConvert Z-axis to Y-axis: maybe\r\n" +
                "Colour of the sky: blue\r\nthis line has no separator\r\nExport vertex normals: false\r\n");
            var bad = ExportSettings.Load(tmp);
            Check(bad.AccuracyDecimals == 4 && bad.ExportUnit == "" && !bad.ConvertZToY && !bad.ExportNormals,
                  "settings: invalid values keep defaults, the valid line is still applied");
            Check(bad.Problems.Count == 5, "settings: 5 problems reported (got " + bad.Problems.Count + ")");
            Check(bad.Problems[0].StartsWith("Line 1") && bad.Problems[1].StartsWith("Line 2") && bad.Problems[2].StartsWith("Line 3"),
                  "settings: problems say which line is wrong");

            // first use: the file is created with the defaults
            string fresh = Path.Combine(dir, "fresh", "NavisworksExportToOBJ_UserDefaults");
            var made = ExportSettings.LoadOrCreate(fresh);
            Check(File.Exists(fresh) && made.AccuracyDecimals == 4 && made.Problems.Count == 0, "settings: first use creates the file with the defaults");
            File.WriteAllText(fresh, "Export units: Feet\r\n");
            Check(ExportSettings.LoadOrCreate(fresh).ExportUnit == "Feet", "settings: an existing file is read, not overwritten");

            Check(ExportSettings.UserDefaultsPath.EndsWith(Path.Combine("Autodesk", "ApplicationPlugins", "NavisworksExportToOBJ_UserDefaults")),
                  "settings: file location is <AppData>/Autodesk/ApplicationPlugins/NavisworksExportToOBJ_UserDefaults");

            // ---- the flip setting: the standard state is OFF
            {
                var def = new ExportSettings();
                Check(!def.FlipSectionSide && def.SectionPlanesFlippedForParser, "flip: standard = checkbox off, and the parser is told to flip (same export behaviour as before)");
                var on = new ExportSettings(); on.FlipSectionSide = true;
                Check(!on.SectionPlanesFlippedForParser, "flip: checkbox on = the parser is NOT flipped (the wrong side, as before when it was off)");

                // the planes that come out are exactly the ones the old default produced
                string planes = "{\"Enabled\":true,\"Planes\":[{\"Enabled\":true,\"Normal\":[0,0,1],\"Distance\":2},{\"Enabled\":true,\"Normal\":[1,0,0],\"Distance\":-3}]}";
                var nowDefault = SectionParser.Parse(planes, def.SectionPlanesFlippedForParser);
                var oldDefault = SectionParser.Parse(planes, true);      // the old default was "flip = true"
                bool planesSame = nowDefault.Planes.Count == oldDefault.Planes.Count;
                for (int i = 0; planesSame && i < nowDefault.Planes.Count; i++)
                    planesSame &= nowDefault.Planes[i].NZ == oldDefault.Planes[i].NZ && nowDefault.Planes[i].NX == oldDefault.Planes[i].NX && nowDefault.Planes[i].D == oldDefault.Planes[i].D;
                Check(planesSame, "flip: the default now yields exactly the planes the old default (flip = true) yielded");
                var nowOn = SectionParser.Parse(planes, on.SectionPlanesFlippedForParser);
                var oldOff = SectionParser.Parse(planes, false);
                Check(nowOn.Planes[0].NZ == oldOff.Planes[0].NZ && nowOn.Planes[0].D == oldOff.Planes[0].D, "flip: checkbox on yields what the old 'off' state yielded");

                string f = Path.Combine(dir, "flip", "NavisworksExportToOBJ_UserDefaults");
                Directory.CreateDirectory(Path.GetDirectoryName(f));

                // settings saved with the new dialog: both states survive a save + load
                var sv = new ExportSettings(); sv.FlipSectionSide = true; sv.Save(f);
                bool onOk = ExportSettings.Load(f).FlipSectionSide;
                sv.FlipSectionSide = false; sv.Save(f);
                Check(onOk && !ExportSettings.Load(f).FlipSectionSide, "flip: ON and OFF both survive save + load");
            }

            try { Directory.Delete(dir, true); } catch { }

            Check(ExportSettings.AccuracyText(1) == "0.1" && ExportSettings.AccuracyText(2) == "0.01" && ExportSettings.AccuracyText(3) == "0.001"
                  && ExportSettings.AccuracyText(4) == "0.0001" && ExportSettings.AccuracyText(5) == "0.00001" && ExportSettings.AccuracyText(6) == "0.000001"
                  && ExportSettings.AccuracyText(-1) == "All decimals", "settings: accuracy labels");
        }

        // --- export accuracy: each choice rounds as it says
        {
            Func<int, string> firstVertex = dec =>
            {
                var sw = new StringWriter();
                var w = new ObjMeshWriter(sw, dec, false, false);
                w.BeginObject("o", "m");
                w.AddTriangle(V(0.123456789, 1.5, -0.0000004, 0, 0, 1), V(10, 0, 0, 0, 0, 1), V(0, 10, 0, 0, 0, 1));
                foreach (var line in sw.ToString().Split('\n')) if (line.StartsWith("v ")) return line.Trim();
                return "";
            };
            Check(firstVertex(1) == "v 0.1 1.5 0", "accuracy 0.1: " + firstVertex(1));
            Check(firstVertex(2) == "v 0.12 1.5 0", "accuracy 0.01: " + firstVertex(2));
            Check(firstVertex(3) == "v 0.123 1.5 0", "accuracy 0.001: " + firstVertex(3));
            Check(firstVertex(4) == "v 0.1235 1.5 0", "accuracy 0.0001: " + firstVertex(4));
            Check(firstVertex(5) == "v 0.12346 1.5 0", "accuracy 0.00001: " + firstVertex(5));
            Check(firstVertex(6) == "v 0.123457 1.5 0", "accuracy 0.000001 (-0.0000004 rounds to 0): " + firstVertex(6));
            Check(firstVertex(-1) == "v 0.123456789 1.5 -0.0000004", "all decimals keeps everything, plain notation: " + firstVertex(-1));

            // merging depends on the accuracy
            Func<int, int> vertsFor = dec =>
            {
                var w = new ObjMeshWriter(new StringWriter(), dec, false, false);
                w.BeginObject("o", "m");
                w.AddTriangle(V(0, 0, 0, 0, 0, 1), V(10, 0, 0, 0, 0, 1), V(0, 10, 0, 0, 0, 1));
                w.AddTriangle(V(0.04, 0, 0, 0, 0, 1), V(10, 0, 0, 0, 0, 1), V(0, 10.04, 0, 0, 0, 1)); // 0.04 away from the first
                return w.VertexCount;
            };
            Check(vertsFor(1) == 3, "accuracy 0.1 merges points 0.04 apart (verts=" + vertsFor(1) + ")");
            Check(vertsFor(3) == 5, "accuracy 0.001 keeps points 0.04 apart (verts=" + vertsFor(3) + ")");
            Check(vertsFor(-1) == 5, "all decimals keeps them too (verts=" + vertsFor(-1) + ")");

            // exact mode: only bit-identical points merge, -0 and 0 are the same point
            var ex = new ObjMeshWriter(new StringWriter(), -1, true, true);
            ex.BeginObject("o", "m");
            ex.AddTriangle(V(0, 0, 0, 0, 0, 1), V(1, 0, 0, 0, 0, 1), V(0, 1, 0, 0, 0, 1));
            ex.AddTriangle(V(-0.0, 0, 0, 0, 0, 1), V(1, -0.0, 0, 0, 0, 1), V(0, 1, 0, 0, 0, 1));
            Check(ex.TrianglesWritten == 1 && ex.DuplicateTriangles == 1, "all decimals: identical triangle (with -0) still detected as duplicate");
            var ex2 = new ObjMeshWriter(new StringWriter(), -1, false, false);
            ex2.BeginObject("o", "m");
            ex2.AddTriangle(V(0, 0, 0, 0, 0, 1), V(1e-9, 0, 0, 0, 0, 1), V(0, 1e-9, 0, 0, 0, 1));
            Check(ex2.TrianglesWritten == 1, "all decimals: a genuinely tiny (non-zero) triangle is kept");
        }

        // --- rotated section box (rotation around Z). The JSON is a real export from Navisworks: a box turned
        //     about 30 degrees CLOCKWISE (seen from above), which Navisworks stored as "Rotation":[0,0,-30.68]
        {
            string real = "{\"Type\":\"ClipPlaneSet\",\"Version\":1,\"OrientedBox\":{\"Type\":\"OrientedBox3D\",\"Version\":1," +
                "\"Box\":[[47.675267885230369,76.729784886460038,36.7500017406419],[61.784995117007384,117.38756807741447,51.100002430728637]]," +
                "\"Rotation\":[0,0,-30.67681592274355]},\"Enabled\":true}";
            Func<double, double, double, Vtx> V3 = (x, y, z) => V(x, y, z, 0, 0, 1);
            var rb = SectionParser.Parse(real, false);
            Check(rb.Warning == null && rb.Planes.Count == 6 && !rb.FromPlanes, "rotated box (real sample): read as 6 planes, box mode, no warning");
            Check(rb.Summary == "section box, rotated -30.68 degrees around Z", "rotated box: the summary says what was applied (" + rb.Summary + ")");

            double th = -30.67681592274355 * Math.PI / 180, cs = Math.Cos(th), sn = Math.Sin(th);
            double[] cen = { (47.675267885230369 + 61.784995117007384) / 2, (76.729784886460038 + 117.38756807741447) / 2, (36.7500017406419 + 51.100002430728637) / 2 };
            double[] hf = { (61.784995117007384 - 47.675267885230369) / 2, (117.38756807741447 - 76.729784886460038) / 2, (51.100002430728637 - 36.7500017406419) / 2 };
            Func<double, double, double, bool> inside = (x, y, z) =>
            {
                double dx = x - cen[0], dy = y - cen[1], dz = z - cen[2];
                return Math.Abs(cs * dx + sn * dy) <= hf[0] && Math.Abs(-sn * dx + cs * dy) <= hf[1] && Math.Abs(dz) <= hf[2];
            };
            var planes = rb.Planes.ToArray();
            var cl = new SectionClipper();

            // random points around the box: a tiny triangle survives the clipping exactly when the point is inside the TURNED box
            var rnd = new Random(5); int mism = 0, nin = 0;
            for (int k = 0; k < 30000; k++)
            {
                double x = cen[0] + rnd.NextDouble() * 70 - 35, y = cen[1] + rnd.NextDouble() * 70 - 35, z = cen[2] + rnd.NextDouble() * 30 - 15;
                bool exp = inside(x, y, z); if (exp) nin++;
                bool got = cl.Clip(V3(x, y, z), V3(x + 1e-4, y, z), V3(x, y + 1e-4, z), planes) >= 3 && !cl.Modified;
                if (exp != got) mism++;
            }
            Check(nin > 500 && mism == 0, "rotated box: " + nin + " of 30000 random points inside, mismatches with the true turned box = " + mism);

            // the facts visible in the screenshot: the long (local Y) axis points up-and-right, about 30.7 degrees from north towards east
            double ex = -sn, ey = cs;   // world direction of the box's local Y axis
            Check(ex > 0 && ey > 0 && Math.Abs(Math.Atan2(ex, ey) * 180 / Math.PI - 30.68) < 0.01, "rotated box: long axis points north-east, 30.7 degrees from north");
            Func<double, double, bool> ptOk = (ux, uy) => cl.Clip(V3(cen[0] + ux, cen[1] + uy, cen[2]), V3(cen[0] + ux + 1e-4, cen[1] + uy, cen[2]), V3(cen[0] + ux, cen[1] + uy + 1e-4, cen[2]), planes) >= 3 && !cl.Modified;
            Check(ptOk(ex * 18, ey * 18), "rotated box: a point 18 along the north-east long axis is inside");
            Check(!ptOk(-ex * 18, ey * 18), "rotated box: the mirror-image direction (turned the WRONG way) is outside");
            Check(!ptOk(ex * 24, ey * 24), "rotated box: 24 along the axis (half length is 20.3) is outside");

            // all eight corners of the turned box lie on its boundary (no plane puts them outside)
            double worst = double.MinValue;
            foreach (int sx in new[] { -1, 1 }) foreach (int sy in new[] { -1, 1 }) foreach (int sz in new[] { -1, 1 })
            {
                double lx = sx * hf[0], ly = sy * hf[1];
                double wx = cen[0] + cs * lx - sn * ly, wy = cen[1] + sn * lx + cs * ly, wz = cen[2] + sz * hf[2];
                foreach (var pl in planes) worst = Math.Max(worst, pl.Side(wx, wy, wz));
            }
            Check(worst < 1e-9, "rotated box: all 8 corners lie on or inside the six planes (worst " + worst.ToString("0.0E+0") + ")");

            // the alternative pivot (turning around the world origin) is a genuinely different region - kept switchable
            var about0 = SectionParser.Parse(real, false, true);
            double ox = cs * cen[0] - sn * cen[1], oy = sn * cen[0] + cs * cen[1];
            Func<SectionSet, double, double, bool> inSet = (set, x, y) => cl.Clip(V3(x, y, cen[2]), V3(x + 1e-4, y, cen[2]), V3(x, y + 1e-4, cen[2]), set.Planes.ToArray()) >= 3 && !cl.Modified;
            Check(inSet(rb, cen[0], cen[1]) && !inSet(about0, cen[0], cen[1]) && inSet(about0, ox, oy) && !inSet(rb, ox, oy),
                  "pivot option: centre-pivot and origin-pivot are different regions (default = box centre)");

            // sign and direction with a simple box: 4 x 2, long along local X, turned +45 / -45 degrees
            Func<string, SectionSet> simple = rot => SectionParser.Parse("{\"OrientedBox\":{\"Box\":[[-2,-1,-1],[2,1,1]],\"Rotation\":" + rot + "},\"Enabled\":true}", false);
            var p45 = simple("[0,0,45]"); var m45 = simple("[0,0,-45]");
            Func<SectionSet, double, double, bool> inS0 = (set, x, y) => cl.Clip(V3(x, y, 0), V3(x + 1e-4, y, 0), V3(x, y + 1e-4, 0), set.Planes.ToArray()) >= 3 && !cl.Modified;
            Check(inS0(p45, 1.2, 1.2) && !inS0(p45, 1.2, -1.2), "+45 degrees turns the long axis counter-clockwise (towards north-east)");
            Check(inS0(m45, 1.2, -1.2) && !inS0(m45, 1.2, 1.2), "-45 degrees turns it clockwise (towards south-east)");
            Check(simple("[0,0,0]").Summary == "section box" && simple("[0,0,0]").Planes.Count == 6, "an unrotated box is unchanged");
            var p180 = simple("[0,0,180]");
            Check(inS0(p180, 1.9, 0.9) && inS0(p180, -1.9, -0.9) && !inS0(p180, 2.1, 0), "180 degrees gives the same region as the unrotated box");

            // a box with no "Rotation" entry at all is simply unrotated; an unreadable one is not guessed
            Check(SectionParser.Parse("{\"OrientedBox\":{\"Box\":[[0,0,0],[1,1,1]]},\"Enabled\":true}", false).Planes.Count == 6,
                  "a box without any \"Rotation\" entry is read as unrotated");
            // rotation stored in a form that is not three angles is still refused with a warning (not guessed)
            foreach (string rot in new[] { "[0,0,10,5]", "[0,0,0.7071,0.7071]", "[1,2]", "[\"a\",\"b\",\"c\"]" })
            {
                var t = simple(rot);
                Check(t.Warning != null && !t.HasPlanes, "unknown rotation form " + rot + ": warning, no planes (not guessed)");
            }

            // pruning with the rotated box: nothing that really overlaps may be skipped
            int wrong = 0, skipped = 0; var r2 = new Random(9);
            for (int k = 0; k < 20000; k++)
            {
                double bx = cen[0] + r2.NextDouble() * 80 - 40, by = cen[1] + r2.NextDouble() * 80 - 40, bz = cen[2] + r2.NextDouble() * 30 - 15;
                double sx = r2.NextDouble() * 15 + .1, sy = r2.NextDouble() * 15 + .1, sz = r2.NextDouble() * 5 + .1;
                if (!rb.IsBoxFullyOutside(bx, by, bz, bx + sx, by + sy, bz + sz, 0.01)) continue;
                skipped++;
                for (int m = 0; m < 80; m++) if (inside(bx + r2.NextDouble() * sx, by + r2.NextDouble() * sy, bz + r2.NextDouble() * sz)) { wrong++; break; }
            }
            Check(skipped > 1000 && wrong == 0, "pruning with the rotated box: " + skipped + " skipped, wrongly skipped (really overlapping) = " + wrong);
        }

        // --- box rotated about all three axes. Real export: JSON below; the gizmo arrows in the Top / Front / Right
        //     screenshots were measured and fitted to give the box's own axes in world coordinates
        {
            string real3 = "{\"Type\":\"ClipPlaneSet\",\"Version\":1,\"OrientedBox\":{\"Type\":\"OrientedBox3D\",\"Version\":1," +
                "\"Box\":[[47.675267885230369,76.729784886460052,32.821222723041586],[61.784995117007384,117.38756807741449,55.028781448328971]]," +
                "\"Rotation\":[25.763344846650476,-42.8607210690481,-8.78433422496639]},\"Enabled\":true}";
            Func<double, double, double, Vtx> V3 = (x, y, z) => V(x, y, z, 0, 0, 1);
            var s3 = SectionParser.Parse(real3, false);
            Check(s3.Warning == null && s3.Planes.Count == 6 && !s3.FromPlanes, "3-axis box (real sample): read as 6 planes, no warning");
            Check(s3.Summary == "section box, rotated X 25.76, Y -42.86, Z -8.78 degrees", "3-axis box: summary lists the three angles (" + s3.Summary + ")");

            double[] ang3 = { 25.763344846650476, -42.8607210690481, -8.78433422496639 };
            // box's own axes as measured from the gizmo in the three screenshots (unit vectors, world coordinates)
            double[][] measured = { new[] { 0.776, -0.387, 0.498 }, new[] { 0.119, 0.866, 0.486 }, new[] { -0.619, -0.318, 0.718 } };
            Func<double[,], double> meanErr = M =>
            {
                double sum = 0;
                for (int a = 0; a < 3; a++)
                {
                    double dot = M[0, a] * measured[a][0] + M[1, a] * measured[a][1] + M[2, a] * measured[a][2];
                    double nm = Math.Sqrt(measured[a][0] * measured[a][0] + measured[a][1] * measured[a][1] + measured[a][2] * measured[a][2]);
                    sum += Math.Acos(Math.Max(-1, Math.Min(1, dot / nm))) * 180 / Math.PI;
                }
                return sum / 3;
            };
            double eXYZ = meanErr(SectionParser.RotationMatrix(ang3, "XYZ"));
            Check(eXYZ < 6.5, "3-axis box: Rx.Ry.Rz reproduces the gizmo axes seen in the screenshots (mean error " + eXYZ.ToString("0.0") + " deg)");
            double eZYX = meanErr(SectionParser.RotationMatrix(ang3, "ZYX"));
            Check(eZYX > 12, "3-axis box: the other common convention Rz.Ry.Rx does NOT fit (mean error " + eZYX.ToString("0.0") + " deg)");
            Check(eXYZ <= meanErr(SectionParser.RotationMatrix(ang3, "XZY")) && eXYZ <= meanErr(SectionParser.RotationMatrix(ang3, "ZXY")),
                  "3-axis box: XYZ fits at least as well as the next-best orders XZY / ZXY");

            // membership: a tiny triangle survives the clipping exactly when the point is inside the TURNED box
            double[,] M3 = SectionParser.RotationMatrix(ang3, "XYZ");
            double[] c3 = { (47.675267885230369 + 61.784995117007384) / 2, (76.729784886460052 + 117.38756807741449) / 2, (32.821222723041586 + 55.028781448328971) / 2 };
            double[] h3 = { (61.784995117007384 - 47.675267885230369) / 2, (117.38756807741449 - 76.729784886460052) / 2, (55.028781448328971 - 32.821222723041586) / 2 };
            Func<double, double, double, bool> in3 = (x, y, z) =>
            {
                double dx = x - c3[0], dy = y - c3[1], dz = z - c3[2];
                for (int a = 0; a < 3; a++) if (Math.Abs(M3[0, a] * dx + M3[1, a] * dy + M3[2, a] * dz) > h3[a]) return false;
                return true;
            };
            var cl3 = new SectionClipper(); var pl3 = s3.Planes.ToArray(); var rn3 = new Random(21); int mis3 = 0, nin3 = 0;
            for (int k = 0; k < 40000; k++)
            {
                double x = c3[0] + rn3.NextDouble() * 80 - 40, y = c3[1] + rn3.NextDouble() * 80 - 40, z = c3[2] + rn3.NextDouble() * 60 - 30;
                bool exp = in3(x, y, z); if (exp) nin3++;
                bool got = cl3.Clip(V3(x, y, z), V3(x + 1e-4, y, z), V3(x, y + 1e-4, z), pl3) >= 3 && !cl3.Modified;
                if (exp != got) mis3++;
            }
            Check(nin3 > 500 && mis3 == 0, "3-axis box: " + nin3 + " of 40000 random points inside, mismatches with the turned box = " + mis3);

            // the box's own axes are orthonormal and the eight corners lie on the planes
            double ortho = 0;
            for (int a = 0; a < 3; a++) for (int b2 = a; b2 < 3; b2++)
            { double dot = M3[0, a] * M3[0, b2] + M3[1, a] * M3[1, b2] + M3[2, a] * M3[2, b2]; ortho = Math.Max(ortho, Math.Abs(dot - (a == b2 ? 1 : 0))); }
            double worst3 = double.MinValue;
            foreach (int sx in new[] { -1, 1 }) foreach (int sy in new[] { -1, 1 }) foreach (int sz in new[] { -1, 1 })
            {
                double lx = sx * h3[0], ly = sy * h3[1], lz = sz * h3[2];
                double wx = c3[0] + M3[0, 0] * lx + M3[0, 1] * ly + M3[0, 2] * lz, wy = c3[1] + M3[1, 0] * lx + M3[1, 1] * ly + M3[1, 2] * lz, wz = c3[2] + M3[2, 0] * lx + M3[2, 1] * ly + M3[2, 2] * lz;
                foreach (var pl in pl3) worst3 = Math.Max(worst3, pl.Side(wx, wy, wz));
            }
            Check(ortho < 1e-12 && worst3 < 1e-9, "3-axis box: axes orthonormal, all 8 corners on the six planes");

            // the order of the angles is a calibrated assumption: the alternatives are really different regions
            var sXZY = SectionParser.Parse(real3, false, false, "XZY");
            double dotn = s3.Planes[0].NX * sXZY.Planes[0].NX + s3.Planes[0].NY * sXZY.Planes[0].NY + s3.Planes[0].NZ * sXZY.Planes[0].NZ;
            Check(Math.Acos(Math.Max(-1, Math.Min(1, dotn))) * 180 / Math.PI > 2, "3-axis box: the XZY order would give visibly different planes (kept switchable)");
            Check(SectionParser.Parse(real3, false, false, "nonsense").Planes.Count == 6 && SectionParser.Parse(real3, false, false, "nonsense").Planes[0].NX == s3.Planes[0].NX,
                  "an invalid order falls back to the default (XYZ)");

            // right-handed signs, checked on a simple box with three different sizes (half sizes 3, 2, 1)
            Func<string, SectionSet> box321 = rot => SectionParser.Parse("{\"OrientedBox\":{\"Box\":[[-3,-2,-1],[3,2,1]],\"Rotation\":" + rot + "},\"Enabled\":true}", false);
            Func<SectionSet, double, double, double, bool> inB = (set, x, y, z) => cl3.Clip(V3(x, y, z), V3(x + 1e-4, y, z), V3(x, y + 1e-4, z), set.Planes.ToArray()) >= 3 && !cl3.Modified;
            var ax90 = box321("[90,0,0]");     // +90 about X: local Y -> world +Z, local Z -> world -Y
            Check(inB(ax90, 0, 0, 1.9) && !inB(ax90, 0, 1.9, 0) && inB(ax90, 0, 0.9, 0) && !inB(ax90, 0, 0, 2.1), "+90 degrees about X (right-handed): local Y becomes world Z");
            var ay90 = box321("[0,90,0]");     // +90 about Y: local X -> world -Z, local Z -> world +X
            Check(inB(ay90, 0, 0, 2.9) && !inB(ay90, 2.9, 0, 0) && inB(ay90, 0.9, 0, 0) && !inB(ay90, 0, 0, 3.1), "+90 degrees about Y (right-handed): local X becomes world -Z");
            var ax45 = box321("[45,0,0]");     // 45 about X: local Y -> (0, .707, .707)
            Check(inB(ax45, 0, 1.2, 1.2) && !inB(ax45, 0, 1.2, -1.2), "+45 degrees about X turns local Y towards +Z");
            var ay45 = box321("[0,45,0]");     // 45 about Y: local X -> (.707, 0, -.707)
            Check(inB(ay45, 1.8, 0, -1.8) && !inB(ay45, 1.8, 0, 1.8), "+45 degrees about Y turns local X towards -Z");

            // pruning with the 3-axis box: nothing that really overlaps may be skipped
            int wrong3 = 0, skipped3 = 0; var rp = new Random(33);
            for (int k = 0; k < 20000; k++)
            {
                double bx = c3[0] + rp.NextDouble() * 100 - 50, by = c3[1] + rp.NextDouble() * 100 - 50, bz = c3[2] + rp.NextDouble() * 70 - 35;
                double sx = rp.NextDouble() * 15 + .1, sy = rp.NextDouble() * 15 + .1, sz = rp.NextDouble() * 8 + .1;
                if (!s3.IsBoxFullyOutside(bx, by, bz, bx + sx, by + sy, bz + sz, 0.01)) continue;
                skipped3++;
                for (int m = 0; m < 100; m++) if (in3(bx + rp.NextDouble() * sx, by + rp.NextDouble() * sy, bz + rp.NextDouble() * sz)) { wrong3++; break; }
            }
            Check(skipped3 > 1000 && wrong3 == 0, "pruning with the 3-axis box: " + skipped3 + " skipped, wrongly skipped = " + wrong3);
        }

        // --- colors: with "no color" the writer must not emit any material line
        {
            Func<string, string, string> objFor = (mat, name) =>
            {
                var sw = new StringWriter();
                var w = new ObjMeshWriter(sw, 4, false, false);
                w.BeginObject(name, mat);
                w.AddTriangle(V(0, 0, 0, 0, 0, 1), V(1, 0, 0, 0, 0, 1), V(0, 1, 0, 0, 0, 1));
                return sw.ToString();
            };
            string withMat = objFor("mat_0", "part"), noMat = objFor(null, "part");
            Check(withMat.Contains("usemtl mat_0"), "colors on: the object uses its material");
            Check(!noMat.Contains("usemtl") && noMat.Contains("o part") && noMat.Contains("g part") && noMat.Contains("f 1 2 3"),
                  "colors off (no material): no usemtl line, but the object, group and face are all there");
            Check(withMat.Replace("usemtl mat_0\n", "") == noMat, "colors off: the geometry is byte-for-byte the same, only the usemtl line is missing");
        }

        // --- the angle formatting in the summary (two decimals)
        {
            Func<string, string> sum = rot => SectionParser.Parse("{\"OrientedBox\":{\"Box\":[[0,0,0],[1,1,1]],\"Rotation\":" + rot + "},\"Enabled\":true}", false).Summary;
            Check(sum("[0,0,0.02]") == "section box, rotated 0.02 degrees around Z", "a tiny rotation is visible in the summary: " + sum("[0,0,0.02]"));
            Check(sum("[0.05,-0.03,0.04]") == "section box, rotated X 0.05, Y -0.03, Z 0.04 degrees", "tiny three-axis rotation: " + sum("[0.05,-0.03,0.04]"));
            Check(sum("[0,0,0]") == "section box", "no rotation: plain 'section box'");
        }

        // --- writer: welding, duplicates, degenerates
        {
            var sw = new StringWriter();
            var w = new ObjMeshWriter(sw, 4, true, true);
            w.BeginObject("cubeA", "mat_0");
            foreach (var t in cube) w.AddTriangle(t[0], t[1], t[2]);
            Check(w.TrianglesWritten == 12, "writer: 12 triangles written");
            Check(w.VertexCount == 8, "writer: 8 shared vertices (got " + w.VertexCount + ") instead of 36");
            Check(w.NormalCount == 6, "writer: 6 shared normals (got " + w.NormalCount + ") instead of 36");

            w.BeginObject("cubeA_again", "mat_0");
            foreach (var t in cube) w.AddTriangle(t[0], t[1], t[2]);
            Check(w.TrianglesWritten == 12 && w.DuplicateTriangles == 12, "writer: identical 2nd copy dropped (dups=" + w.DuplicateTriangles + ")");
            string txt = sw.ToString();
            Check(!txt.Contains("cubeA_again"), "writer: header of an object with no new geometry is not written");

            // adjacent cube shares a face's vertices but is not a duplicate
            w.BeginObject("cubeB", "mat_0");
            foreach (var t in Cube(1, 0, 0, 1)) w.AddTriangle(t[0], t[1], t[2]);
            Check(w.TrianglesWritten == 24 && w.VertexCount == 12, "writer: neighbouring cube welds 4 shared corners (verts=" + w.VertexCount + ")");

            // degenerate
            w.BeginObject("deg", "m");
            w.AddTriangle(V(0, 0, 0, 0, 0, 1), V(0, 0, 0, 0, 0, 1), V(1, 0, 0, 0, 0, 1));
            w.AddTriangle(V(0, 0, 0, 0, 0, 1), V(1, 0, 0, 0, 0, 1), V(2, 0, 0, 0, 0, 1)); // collinear
            Check(w.DegenerateTriangles == 2 && w.TrianglesWritten == 24, "writer: zero-area triangles dropped");

            // sub-precision jitter collapses to the same vertex
            w.BeginObject("jitter", "m");
            int before = w.VertexCount;
            w.AddTriangle(V(0.00001, 0, 0, 0, 0, 1), V(1, 0.00001, 0, 0, 0, 1), V(0, 1, 0.00001, 0, 0, 1));
            Check(w.VertexCount == before, "writer: positions within 0.00005 weld to existing vertices");

            // face indices are valid
            int vMax = 0, nMax = 0, fMax = 0, fMaxN = 0;
            foreach (var line in txt.Split('\n'))
            {
                if (line.StartsWith("v ")) vMax++;
                else if (line.StartsWith("vn ")) nMax++;
                else if (line.StartsWith("f "))
                    foreach (var tok in line.Substring(2).Trim().Split(' '))
                    { var p = tok.Split(new[] { "//" }, StringSplitOptions.None); fMax = Math.Max(fMax, int.Parse(p[0])); fMaxN = Math.Max(fMaxN, int.Parse(p[1])); }
            }
            Check(fMax <= vMax && fMaxN <= nMax, "writer: all face indices refer to already-written v/vn lines");
            Check(!txt.Contains("-0\n") && !txt.Contains("E+") && !txt.Contains("e-"), "writer: no negative zero / exponent notation");
        }

        // --- writer without normals / without dedupe
        {
            var sw = new StringWriter();
            var w = new ObjMeshWriter(sw, 4, false, false);
            w.BeginObject("c", "m");
            foreach (var t in cube) w.AddTriangle(t[0], t[1], t[2]);
            foreach (var t in cube) w.AddTriangle(t[0], t[1], t[2]);
            string txt = sw.ToString();
            Check(!txt.Contains("vn ") && txt.Contains("f 1 ") && w.TrianglesWritten == 24, "writer: normals off, dedupe off behave as configured");
        }

        // --- coincident back-to-back faces are not duplicates (opposite winding)
        {
            var sw = new StringWriter();
            var w = new ObjMeshWriter(sw, 4, true, true);
            w.BeginObject("x", "m");
            Vtx a = V(0, 0, 0, 0, 0, 1), b = V(1, 0, 0, 0, 0, 1), c = V(0, 1, 0, 0, 0, 1);
            w.AddTriangle(a, b, c);
            w.AddTriangle(a, c, b);
            Check(w.TrianglesWritten == 2 && w.DuplicateTriangles == 0, "writer: reversed-winding twin kept");
            w.AddTriangle(b, c, a);
            Check(w.DuplicateTriangles == 1, "writer: cyclic re-ordering of same triangle detected as duplicate");
        }

        // --- parser
        {
            string planes = "{\"Type\":\"ClipPlaneSet\",\"Version\":1,\"Enabled\":true,\"Planes\":[" +
                "{\"Enabled\":true,\"Normal\":[0,0,2],\"Distance\":4}," +
                "{\"Enabled\":false,\"Normal\":[1,0,0],\"Distance\":10}," +
                "{\"Enabled\":true,\"Normal\":[1,0,0],\"Distance\":-3.5}]}";
            var s = SectionParser.Parse(planes, false);
            Check(s.Planes.Count == 2 && Near(s.Planes[0].NZ, 1, 1e-12) && Near(s.Planes[0].D, 2, 1e-12), "parser: planes normalised, disabled plane ignored");
            var f = SectionParser.Parse(planes, true);
            Check(Near(f.Planes[0].NZ, -1, 1e-12) && Near(f.Planes[0].D, -2, 1e-12), "parser: flip option negates plane");

            var off = SectionParser.Parse("{\"Enabled\":false,\"Planes\":[{\"Enabled\":true,\"Normal\":[0,0,1],\"Distance\":1}]}", false);
            Check(!off.HasPlanes, "parser: sectioning switched off => no planes");

            string box = "{\"Type\":\"ClipPlaneSet\",\"Version\":1,\"OrientedBox\":{\"Type\":\"OrientedBox3D\",\"Version\":1," +
                "\"Box\":[[1,2,3],[4,6,9]],\"Rotation\":[0,0,0]},\"Enabled\":true}";
            var b = SectionParser.Parse(box, false);
            Check(b.Planes.Count == 6 && b.Warning == null, "parser: axis-aligned box => 6 planes");
            double a0; int t0, c0, r0; double ms;
            var unit = Cube(0, 0, 0, 10); // spans 0..10
            ClipAll(unit, b.Planes.ToArray(), out a0, out t0, out ms, out c0, out r0);
            // box x1..4, y2..6, z3..9 : cube faces inside box region that remain: x=0 and x=10 faces are outside the box => removed;
            // remaining faces are only clipped parts of y=0,y=10,z=0,z=10 -> all outside box => nothing remains (cube surface doesn't enter box)
            Check(t0 == 0, "box clip: surface of a cube that fully encloses the box contributes nothing (no capping)");

            var rot = SectionParser.Parse("{\"OrientedBox\":{\"Box\":[[0,0,0],[1,1,1]],\"Rotation\":[0,0,0.7071,0.7071]},\"Enabled\":true}", false);
            Check(rot.Warning != null && !rot.HasPlanes, "parser: rotated box => warning, not silently wrong");

            Check(SectionParser.Parse("not json", false).Warning != null, "parser: garbage => warning");
            Check(!SectionParser.Parse("", false).HasPlanes, "parser: empty => none");
        }

        // --- size comparison: old (no weld, F4 positions, F5 normals per vertex) vs new
        {
            int N = 120; // UV sphere-ish grid
            var mesh = new List<Vtx[]>();
            Func<int, int, Vtx> P = (i, j) =>
            {
                double th = Math.PI * i / N, ph = 2 * Math.PI * j / N;
                double x = Math.Sin(th) * Math.Cos(ph), y = Math.Sin(th) * Math.Sin(ph), z = Math.Cos(th);
                return V(x * 5, y * 5, z * 5, x, y, z);
            };
            for (int i = 0; i < N; i++)
                for (int j = 0; j < N; j++)
                {
                    Vtx a = P(i, j), b = P(i + 1, j), c = P(i + 1, j + 1), d = P(i, j + 1);
                    mesh.Add(new[] { a, b, c }); mesh.Add(new[] { a, c, d });
                }

            var old = new StringWriter(); int idx = 1;
            foreach (var t in mesh)
            {
                int i1 = idx;
                foreach (var v in t)
                {
                    old.WriteLine(string.Format(CultureInfo.InvariantCulture, "v {0:F4} {1:F4} {2:F4}", v.X, v.Y, v.Z));
                    old.WriteLine(string.Format(CultureInfo.InvariantCulture, "vn {0:F5} {1:F5} {2:F5}", v.NX, v.NY, v.NZ));
                    idx++;
                }
                old.WriteLine(string.Format(CultureInfo.InvariantCulture, "f {0}//{0} {1}//{1} {2}//{2}", i1, i1 + 1, i1 + 2));
            }

            var nw = new StringWriter();
            var w = new ObjMeshWriter(nw, 4, true, true);
            w.BeginObject("s", "m");
            foreach (var t in mesh) w.AddTriangle(t[0], t[1], t[2]);

            var nn = new StringWriter();
            var w2 = new ObjMeshWriter(nn, 4, false, true);
            w2.BeginObject("s", "m");
            foreach (var t in mesh) w2.AddTriangle(t[0], t[1], t[2]);

            Console.WriteLine("INFO  sphere {0} tris: old format {1:N0} bytes | new (with normals) {2:N0} bytes ({3:P0}) | new (no normals) {4:N0} bytes ({5:P0})",
                mesh.Count, old.ToString().Length, nw.ToString().Length, nw.ToString().Length / (double)old.ToString().Length,
                nn.ToString().Length, nn.ToString().Length / (double)old.ToString().Length);
            Console.WriteLine("INFO  new: {0} tris written, {1} degenerate dropped (poles), {2} vertices, {3} normals", w.TrianglesWritten, w.DegenerateTriangles, w.VertexCount, w.NormalCount);
            Check(nw.ToString().Length < old.ToString().Length / 2, "size: new output less than half of old for a smooth mesh");
        }

        Console.WriteLine("\n--- setup program ---");
        fails += ObjExporterTests.SetupTests.Run();

        Console.WriteLine(fails == 0 ? "\nALL TESTS PASSED" : "\n" + fails + " TEST(S) FAILED");
        Environment.Exit(fails == 0 ? 0 : 1);
    }
}
