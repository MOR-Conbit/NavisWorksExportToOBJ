// Pure geometry / file-writing logic. Deliberately has NO Navisworks dependency so it
// can be unit-tested outside Navisworks.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace ObjExporterPlugin
{
    // ------------------------------------------------------------------ geometry types

    /// <summary>A vertex: position + normal (doubles).</summary>
    internal struct Vtx
    {
        public double X, Y, Z, NX, NY, NZ;

        public static Vtx Lerp(Vtx a, Vtx b, double t)
        {
            Vtx r;
            r.X = a.X + (b.X - a.X) * t;
            r.Y = a.Y + (b.Y - a.Y) * t;
            r.Z = a.Z + (b.Z - a.Z) * t;
            r.NX = a.NX + (b.NX - a.NX) * t;
            r.NY = a.NY + (b.NY - a.NY) * t;
            r.NZ = a.NZ + (b.NZ - a.NZ) * t;
            double len = Math.Sqrt(r.NX * r.NX + r.NY * r.NY + r.NZ * r.NZ);
            if (len > 1e-12) { r.NX /= len; r.NY /= len; r.NZ /= len; }
            return r;
        }
    }

    /// <summary>
    /// Half-space. A point p is KEPT when  n.p - d &lt;= 0  (i.e. the normal points toward
    /// the side that is cut away).
    /// </summary>
    internal struct ClipPlane
    {
        public double NX, NY, NZ, D;

        public ClipPlane(double nx, double ny, double nz, double d)
        {
            NX = nx; NY = ny; NZ = nz; D = d;
        }

        public double Side(double x, double y, double z)
        {
            return NX * x + NY * y + NZ * z - D;
        }

        public ClipPlane Flipped()
        {
            return new ClipPlane(-NX, -NY, -NZ, -D);
        }
    }

    // ------------------------------------------------------------------ clipping

    /// <summary>Clips triangles against a set of half-spaces (Sutherland-Hodgman).</summary>
    internal sealed class SectionClipper
    {
        private const double Eps = 1e-7;
        private readonly Vtx[] _a = new Vtx[64];
        private readonly Vtx[] _b = new Vtx[64];

        /// <summary>Polygon produced by the last Clip call (first N entries valid).</summary>
        public Vtx[] Result { get; private set; }

        /// <summary>True if the last Clip call changed the triangle in any way.</summary>
        public bool Modified { get; private set; }

        /// <returns>Number of polygon vertices (0 = triangle fully removed, 3+ = convex polygon).</returns>
        public int Clip(Vtx v1, Vtx v2, Vtx v3, ClipPlane[] planes)
        {
            Vtx[] src = _a, dst = _b;
            src[0] = v1; src[1] = v2; src[2] = v3;
            int n = 3;
            Modified = false;

            for (int p = 0; p < planes.Length && n >= 3; p++)
            {
                ClipPlane pl = planes[p];
                int m = 0;
                for (int i = 0; i < n; i++)
                {
                    Vtx a = src[i];
                    Vtx b = src[i + 1 == n ? 0 : i + 1];
                    double da = pl.Side(a.X, a.Y, a.Z);
                    double db = pl.Side(b.X, b.Y, b.Z);
                    bool ain = da <= Eps, bin = db <= Eps;
                    if (!ain) Modified = true;
                    if (ain) dst[m++] = a;
                    if (ain != bin)
                    {
                        double t = da / (da - db);
                        if (t < 0) t = 0; else if (t > 1) t = 1;
                        dst[m++] = Vtx.Lerp(a, b, t);
                    }
                }
                Vtx[] tmp = src; src = dst; dst = tmp;
                n = m;
            }

            Result = src;
            if (n < 3) { Modified = true; return 0; }
            return n;
        }
    }

    // ------------------------------------------------------------------ sectioning state

    /// <summary>The section planes that are active in the current Navisworks viewpoint.</summary>
    internal sealed class SectionSet
    {
        private static readonly ClipPlane[] NoPlanes = new ClipPlane[0];
        private const double Tol = 1e-6;

        public readonly List<ClipPlane> Planes = new List<ClipPlane>();
        public string Summary = "No sectioning active";
        /// <summary>True when the planes came from the section PLANES list (their kept side is a convention
        /// that may be inverted); false for a section box, whose inside is unambiguous.</summary>
        public bool FromPlanes;
        /// <summary>Non-null when a section exists that could not be interpreted.</summary>
        public string Warning;

        public bool HasPlanes { get { return Planes.Count > 0; } }

        /// <summary>The same planes, keeping the opposite side of each.</summary>
        public SectionSet Flipped()
        {
            var f = new SectionSet();
            foreach (ClipPlane p in Planes) f.Planes.Add(p.Flipped());
            f.FromPlanes = FromPlanes;
            f.Summary = Summary + " (opposite side)";
            return f;
        }

        /// <summary>Human-readable plane list (for diagnostics).</summary>
        public string Describe()
        {
            var sb = new StringBuilder();
            int i = 0;
            foreach (ClipPlane p in Planes)
            {
                if (++i > 8) { sb.AppendLine("  ..."); break; }
                sb.AppendLine("  plane " + i + ": normal (" + F(p.NX) + ", " + F(p.NY) + ", " + F(p.NZ) +
                              ")  d = " + F(p.D) + "   keeps n.p <= d");
            }
            return sb.ToString();
        }

        private static string F(double v) { return v.ToString("0.###", CultureInfo.InvariantCulture); }

        /// <summary>
        /// True if the box lies completely on the cut-away side of at least ONE plane (with a safety
        /// margin of padFraction x the box's largest extent), i.e. nothing inside it can survive the
        /// section. A box that merely overlaps or encloses the section is never "outside".
        /// Unknown/empty/inverted boxes return false (= do not prune).
        /// </summary>
        public bool IsBoxFullyOutside(double minX, double minY, double minZ,
                                      double maxX, double maxY, double maxZ, double padFraction)
        {
            if (Planes.Count == 0) return false;
            if (!(minX <= maxX && minY <= maxY && minZ <= maxZ)) return false;

            double ext = Math.Max(maxX - minX, Math.Max(maxY - minY, maxZ - minZ));
            double pad = Tol + padFraction * ext;
            foreach (ClipPlane p in Planes)
            {
                double lo = p.NX * (p.NX > 0 ? minX : maxX)
                          + p.NY * (p.NY > 0 ? minY : maxY)
                          + p.NZ * (p.NZ > 0 ? minZ : maxZ);
                if (lo - p.D > pad) return true;
            }
            return false;
        }

        /// <summary>
        /// Works out which planes actually cut an axis-aligned bounding box (world space).
        /// Planes that the box is completely inside are dropped; if the box is completely
        /// outside any plane the whole item can be skipped.
        /// </summary>
        public ClipPlane[] ActivePlanesFor(double minX, double minY, double minZ,
                                           double maxX, double maxY, double maxZ,
                                           out bool fullyOutside)
        {
            fullyOutside = false;
            if (Planes.Count == 0) return NoPlanes;

            var active = new List<ClipPlane>(Planes.Count);
            foreach (ClipPlane p in Planes)
            {
                double lo = p.NX * (p.NX > 0 ? minX : maxX)
                          + p.NY * (p.NY > 0 ? minY : maxY)
                          + p.NZ * (p.NZ > 0 ? minZ : maxZ);
                double hi = p.NX * (p.NX > 0 ? maxX : minX)
                          + p.NY * (p.NY > 0 ? maxY : minY)
                          + p.NZ * (p.NZ > 0 ? maxZ : minZ);

                if (lo - p.D > Tol) { fullyOutside = true; return NoPlanes; }
                if (hi - p.D < -Tol) continue; // box fully inside this plane: no clipping needed
                active.Add(p);
            }
            return active.ToArray();
        }
    }

    /// <summary>
    /// Reads Navisworks' clipping-plane JSON (View.GetClippingPlanes()). The format is
    /// undocumented; this follows what has been observed:
    ///   { "Enabled": true, "Planes": [ { "Enabled": true, "Normal": [x,y,z], "Distance": d }, ... ],
    ///     "OrientedBox": { "Box": [[minx,miny,minz],[maxx,maxy,maxz]], "Rotation": ... } }
    /// </summary>
    internal static class SectionParser
    {
        /// <param name="eulerOrder">
        /// How the three angles of "Rotation":[rx, ry, rz] combine: "XYZ" (default) means R = Rx(rx) . Ry(ry) . Rz(rz).
        /// Derived from a real box rotated about all three axes and verified: the export of that box matched the
        /// Navisworks view when imported into Inventor. Kept as a parameter so the tests can show the alternatives.
        /// </param>
        /// <param name="rotateBoxAboutOrigin">
        /// Where a rotated section box turns. false (default): around its own centre - verified: the export of a
        /// real rotated box matched the Navisworks view. true: around the world origin (not what Navisworks does;
        /// only kept to show the difference in the tests).
        /// </param>
        public static SectionSet Parse(string json, bool flipPlaneSide, bool rotateBoxAboutOrigin = false, string eulerOrder = null)
        {
            var set = new SectionSet();
            if (string.IsNullOrWhiteSpace(json)) return set;

            IDictionary<string, object> root;
            try
            {
                var ser = new JavaScriptSerializer();
                ser.MaxJsonLength = int.MaxValue;
                root = ser.DeserializeObject(json) as IDictionary<string, object>;
            }
            catch (Exception ex)
            {
                set.Warning = "The section data could not be read (" + ex.Message + ").";
                return set;
            }
            if (root == null) return set;

            if (!ReadBool(root, "Enabled", true))
            {
                set.Summary = "Sectioning is switched off in the current viewpoint";
                return set;
            }

            // --- Planes mode
            IEnumerable planes = Get(root, "Planes") as IEnumerable;
            if (planes != null && !(planes is string))
            {
                foreach (object o in planes)
                {
                    var pd = o as IDictionary<string, object>;
                    if (pd == null || !ReadBool(pd, "Enabled", true)) continue;

                    double[] n = ReadNumbers(Get(pd, "Normal"));
                    if (n == null || n.Length < 3) continue;
                    double d = ReadDouble(pd, "Distance", 0);

                    double len = Math.Sqrt(n[0] * n[0] + n[1] * n[1] + n[2] * n[2]);
                    if (len < 1e-12) continue;
                    var cp = new ClipPlane(n[0] / len, n[1] / len, n[2] / len, d / len);
                    set.Planes.Add(flipPlaneSide ? cp.Flipped() : cp);
                }
                if (set.Planes.Count > 0)
                {
                    set.Summary = set.Planes.Count + " section plane(s)";
                    set.FromPlanes = true;
                    return set;
                }
            }

            // --- Box mode
            var ob = Get(root, "OrientedBox") as IDictionary<string, object>;
            if (ob != null)
            {
                var box = Get(ob, "Box") as IEnumerable;
                double[] mn = null, mx = null;
                if (box != null && !(box is string))
                {
                    int i = 0;
                    foreach (object corner in box)
                    {
                        double[] v = ReadNumbers(corner);
                        if (i == 0) mn = v; else if (i == 1) mx = v;
                        i++;
                    }
                }
                if (mn != null && mx != null && mn.Length >= 3 && mx.Length >= 3)
                {
                    // Observed: "Rotation":[rx, ry, rz] = angles in DEGREES, right-handed (a box turned 30 degrees
                    // clockwise seen from above gave [0, 0, -30.68]). The box turns around its own centre.
                    object rotation = Get(ob, "Rotation");
                    double[] angles = null;
                    if (!IsIdentityRotation(rotation))
                    {
                        angles = ReadNumbers(rotation);
                        if (angles == null || angles.Length != 3)
                        {
                            set.Warning = "The rotation of the section box is stored in a form that is not understood yet.";
                            return set;
                        }
                    }
                    AddBoxPlanes(set, mn, mx, angles, rotateBoxAboutOrigin, eulerOrder ?? DefaultEulerOrder);
                    set.Summary = DescribeRotation(angles);
                    return set;
                }
            }

            set.Summary = "Sectioning is on, but no active planes or box were found";
            return set;
        }

        public const string DefaultEulerOrder = "XYZ";

        private static string DescribeRotation(double[] a)
        {
            if (a == null || (a[0] == 0 && a[1] == 0 && a[2] == 0)) return "section box";
            if (Math.Abs(a[0]) < 1e-6 && Math.Abs(a[1]) < 1e-6)
                return string.Format(CultureInfo.InvariantCulture, "section box, rotated {0:0.00} degrees around Z", a[2]);
            return string.Format(CultureInfo.InvariantCulture,
                "section box, rotated X {0:0.00}, Y {1:0.00}, Z {2:0.00} degrees", a[0], a[1], a[2]);
        }

        /// <summary>
        /// Rotation matrix for the three angles (degrees, right-handed) combined in the given order, e.g. "XYZ" =
        /// Rx.Ry.Rz. Its COLUMNS are the box's own X, Y and Z axes in world coordinates.
        /// </summary>
        internal static double[,] RotationMatrix(double[] anglesDeg, string order)
        {
            double[,] m = { { 1, 0, 0 }, { 0, 1, 0 }, { 0, 0, 1 } };
            if (anglesDeg == null) return m;
            if (order == null || order.Length != 3 || order.IndexOf('X') < 0 || order.IndexOf('Y') < 0 || order.IndexOf('Z') < 0)
                order = DefaultEulerOrder;

            foreach (char axis in order)
            {
                double t = anglesDeg[axis == 'X' ? 0 : axis == 'Y' ? 1 : 2] * Math.PI / 180.0;
                double c = Math.Cos(t), s = Math.Sin(t);
                double[,] r;
                if (axis == 'X') r = new double[,] { { 1, 0, 0 }, { 0, c, -s }, { 0, s, c } };
                else if (axis == 'Y') r = new double[,] { { c, 0, s }, { 0, 1, 0 }, { -s, 0, c } };
                else r = new double[,] { { c, -s, 0 }, { s, c, 0 }, { 0, 0, 1 } };

                var p = new double[3, 3];
                for (int i = 0; i < 3; i++)
                    for (int j = 0; j < 3; j++)
                        p[i, j] = m[i, 0] * r[0, j] + m[i, 1] * r[1, j] + m[i, 2] * r[2, j];
                m = p;
            }
            return m;
        }

        /// <summary>
        /// The six planes of a box [mn, mx], turned by the given angles. Each plane keeps the inside of the box.
        /// </summary>
        private static void AddBoxPlanes(SectionSet set, double[] mn, double[] mx, double[] anglesDeg, bool aboutOrigin, string order)
        {
            double[] lo = new double[3], hi = new double[3], half = new double[3], centre = new double[3];
            for (int i = 0; i < 3; i++)
            {
                lo[i] = Math.Min(mn[i], mx[i]);
                hi[i] = Math.Max(mn[i], mx[i]);
                half[i] = (hi[i] - lo[i]) / 2;
                centre[i] = (hi[i] + lo[i]) / 2;
            }

            double[,] m = RotationMatrix(anglesDeg, order);

            // where the box sits: it turns around its own centre, or (option) the whole box swings around the world origin
            double[] pos = (double[])centre.Clone();
            if (aboutOrigin)
                for (int i = 0; i < 3; i++) pos[i] = m[i, 0] * centre[0] + m[i, 1] * centre[1] + m[i, 2] * centre[2];

            for (int a = 0; a < 3; a++)
            {
                double nx = m[0, a], ny = m[1, a], nz = m[2, a];       // the box's own axis a, in world coordinates
                double d = nx * pos[0] + ny * pos[1] + nz * pos[2];
                set.Planes.Add(new ClipPlane(nx, ny, nz, d + half[a]));        // keep n.p <= d + half
                set.Planes.Add(new ClipPlane(-nx, -ny, -nz, -(d - half[a])));  // keep n.p >= d - half
            }
        }

        private static bool IsIdentityRotation(object rot)
        {
            if (rot == null) return true;
            var rotDict = rot as IDictionary<string, object>;
            double[] v = ReadNumbers(rotDict != null ? (object)new List<object>(rotDict.Values) : rot);
            if (v == null || v.Length == 0) return false;   // not readable: unknown - must NOT be taken as "no rotation"
            if (v.Length == 3) return Math.Abs(v[0]) < 1e-9 && Math.Abs(v[1]) < 1e-9 && Math.Abs(v[2]) < 1e-9;
            if (v.Length == 4)
            {
                // quaternion in either xyzw or wxyz order: one component +-1, the rest 0
                int ones = 0, zeros = 0;
                foreach (double c in v)
                {
                    if (Math.Abs(Math.Abs(c) - 1) < 1e-9) ones++;
                    else if (Math.Abs(c) < 1e-9) zeros++;
                }
                return ones == 1 && zeros == 3;
            }
            return false; // unknown representation: be safe, don't guess
        }

        private static object Get(IDictionary<string, object> d, string key)
        {
            foreach (KeyValuePair<string, object> kv in d)
                if (string.Equals(kv.Key, key, StringComparison.OrdinalIgnoreCase)) return kv.Value;
            return null;
        }

        private static bool ReadBool(IDictionary<string, object> d, string key, bool dflt)
        {
            object o = Get(d, key);
            if (o is bool) return (bool)o;
            return dflt;
        }

        private static double ReadDouble(IDictionary<string, object> d, string key, double dflt)
        {
            object o = Get(d, key);
            if (o == null) return dflt;
            try { return Convert.ToDouble(o, CultureInfo.InvariantCulture); } catch { return dflt; }
        }

        private static double[] ReadNumbers(object o)
        {
            var e = o as IEnumerable;
            if (e == null || o is string) return null;
            var list = new List<double>();
            foreach (object x in e)
            {
                try { list.Add(Convert.ToDouble(x, CultureInfo.InvariantCulture)); }
                catch { return null; }
            }
            return list.ToArray();
        }
    }

    // ------------------------------------------------------------------ OBJ writer

    /// <summary>
    /// Writes an OBJ with shared (welded) vertices and normals, drops degenerate and exact
    /// duplicate triangles, and only emits an object header when the object has geometry.
    /// </summary>
    internal sealed class ObjMeshWriter : IDisposable
    {
        private struct PosKey : IEquatable<PosKey>
        {
            public long X, Y, Z;
            public bool Equals(PosKey o) { return X == o.X && Y == o.Y && Z == o.Z; }
            public override bool Equals(object obj) { return obj is PosKey && Equals((PosKey)obj); }
            public override int GetHashCode()
            {
                unchecked
                {
                    long h = X * 73856093L ^ Y * 19349663L ^ Z * 83492791L;
                    return (int)(h ^ (h >> 32));
                }
            }
        }

        private struct TriKey : IEquatable<TriKey>
        {
            public int A, B, C;
            public bool Equals(TriKey o) { return A == o.A && B == o.B && C == o.C; }
            public override bool Equals(object obj) { return obj is TriKey && Equals((TriKey)obj); }
            public override int GetHashCode()
            {
                unchecked { return (A * 397 ^ B) * 397 ^ C; }
            }
        }

        private readonly TextWriter _w;
        private readonly bool _writeNormals;
        private readonly double _posScale;
        private readonly string _posFormat;
        private readonly bool _exact;        // "all decimals": no rounding, vertices merge only when identical
        private readonly double _minArea2;
        private const double NrmScale = 1000.0;
        private readonly Dictionary<PosKey, int> _verts = new Dictionary<PosKey, int>(1 << 16);
        private readonly Dictionary<long, int> _normals = new Dictionary<long, int>(1 << 12);
        private readonly HashSet<TriKey> _tris;
        private readonly StringBuilder _sb = new StringBuilder(128);
        private string _pendingName, _pendingMaterial;
        private bool _headerWritten;
        private int _nextVertex = 1, _nextNormal = 1;

        public int TrianglesWritten { get; private set; }
        public int DuplicateTriangles { get; private set; }
        public int DegenerateTriangles { get; private set; }
        public int VertexCount { get { return _nextVertex - 1; } }
        public int NormalCount { get { return _nextNormal - 1; } }

        public ObjMeshWriter(TextWriter writer, int positionDecimals, bool writeNormals, bool removeDuplicateTriangles)
        {
            _w = writer;
            _writeNormals = writeNormals;
            _exact = positionDecimals < 0;
            _posScale = _exact ? 1.0 : Math.Pow(10, positionDecimals);
            _posFormat = positionDecimals > 0 ? "0." + new string('#', positionDecimals) : "0";
            _minArea2 = _exact ? 0.0 : 1e-12;
            if (removeDuplicateTriangles) _tris = new HashSet<TriKey>();
        }

        public ObjMeshWriter(string path, int positionDecimals, bool writeNormals, bool removeDuplicateTriangles)
            : this(new StreamWriter(path, false, new UTF8Encoding(false), 1 << 20), positionDecimals, writeNormals, removeDuplicateTriangles)
        {
        }

        public void WriteLine(string s) { _w.WriteLine(s); }

        /// <summary>Starts a new object; the o/g/usemtl lines are only written if a triangle follows.</summary>
        public void BeginObject(string name, string material)
        {
            _pendingName = name;
            _pendingMaterial = material;
            _headerWritten = false;
        }

        /// <summary>Adds a triangle whose coordinates are already in output units / orientation.</summary>
        public void AddTriangle(Vtx a, Vtx b, Vtx c)
        {
            PosKey ka, kb, kc;
            if (!Quantize(a, out ka) || !Quantize(b, out kb) || !Quantize(c, out kc)) { DegenerateTriangles++; return; }

            if (ka.Equals(kb) || kb.Equals(kc) || ka.Equals(kc) || IsZeroArea(a, b, c))
            {
                DegenerateTriangles++;
                return;
            }

            int ia, ib, ic;
            bool ea = _verts.TryGetValue(ka, out ia);
            bool eb = _verts.TryGetValue(kb, out ib);
            bool ec = _verts.TryGetValue(kc, out ic);

            bool allKnown = ea && eb && ec;
            if (allKnown && _tris != null && !_tris.Add(Canonical(ia, ib, ic)))
            {
                DuplicateTriangles++;
                return;
            }

            EnsureHeader();

            if (!ea) ia = AddVertex(ka);
            if (!eb) ib = AddVertex(kb);
            if (!ec) ic = AddVertex(kc);
            if (!allKnown && _tris != null) _tris.Add(Canonical(ia, ib, ic));

            _sb.Length = 0;
            _sb.Append("f ");
            if (_writeNormals)
            {
                int na = NormalIndex(a), nb = NormalIndex(b), nc = NormalIndex(c);
                _sb.Append(ia).Append("//").Append(na).Append(' ')
                   .Append(ib).Append("//").Append(nb).Append(' ')
                   .Append(ic).Append("//").Append(nc);
            }
            else
            {
                _sb.Append(ia).Append(' ').Append(ib).Append(' ').Append(ic);
            }
            _w.WriteLine(_sb.ToString());
            TrianglesWritten++;
        }

        private void EnsureHeader()
        {
            if (_headerWritten || _pendingName == null) return;
            _w.WriteLine("o " + _pendingName);
            _w.WriteLine("g " + _pendingName);
            if (_pendingMaterial != null) _w.WriteLine("usemtl " + _pendingMaterial);
            _headerWritten = true;
        }

        private bool Quantize(Vtx v, out PosKey k)
        {
            k = new PosKey();
            if (double.IsNaN(v.X) || double.IsNaN(v.Y) || double.IsNaN(v.Z)) return false;
            if (Math.Abs(v.X) > 1e12 || Math.Abs(v.Y) > 1e12 || Math.Abs(v.Z) > 1e12) return false;
            if (_exact)
            {
                // identical doubles only; -0.0 and 0.0 are the same point
                k.X = BitConverter.DoubleToInt64Bits(v.X == 0.0 ? 0.0 : v.X);
                k.Y = BitConverter.DoubleToInt64Bits(v.Y == 0.0 ? 0.0 : v.Y);
                k.Z = BitConverter.DoubleToInt64Bits(v.Z == 0.0 ? 0.0 : v.Z);
                return true;
            }
            k.X = (long)Math.Floor(v.X * _posScale + 0.5);
            k.Y = (long)Math.Floor(v.Y * _posScale + 0.5);
            k.Z = (long)Math.Floor(v.Z * _posScale + 0.5);
            return true;
        }

        private int AddVertex(PosKey k)
        {
            _verts[k] = _nextVertex;
            _sb.Length = 0;
            _sb.Append("v ")
               .Append(FmtPos(k.X)).Append(' ')
               .Append(FmtPos(k.Y)).Append(' ')
               .Append(FmtPos(k.Z));
            _w.WriteLine(_sb.ToString());
            return _nextVertex++;
        }

        private int NormalIndex(Vtx v)
        {
            long qx = (long)Math.Floor(v.NX * NrmScale + 0.5);
            long qy = (long)Math.Floor(v.NY * NrmScale + 0.5);
            long qz = (long)Math.Floor(v.NZ * NrmScale + 0.5);
            long key = ((qx + 1500) * 3001 + (qy + 1500)) * 3001 + (qz + 1500);
            int idx;
            if (_normals.TryGetValue(key, out idx)) return idx;

            _normals[key] = _nextNormal;
            _w.WriteLine("vn " + Fmt(qx, NrmScale, "0.###") + " " + Fmt(qy, NrmScale, "0.###") + " " + Fmt(qz, NrmScale, "0.###"));
            return _nextNormal++;
        }

        private string FmtPos(long q)
        {
            if (_exact) return BitConverter.Int64BitsToDouble(q).ToString("0.###############", CultureInfo.InvariantCulture); // plain decimals, no exponent
            return Fmt(q, _posScale, _posFormat);
        }

        private bool IsZeroArea(Vtx a, Vtx b, Vtx c)
        {
            double a2 = Area2(a, b, c);
            return a2 < _minArea2 || a2 == 0.0;
        }

        private static string Fmt(long q, double scale, string format)
        {
            return (q / scale).ToString(format, CultureInfo.InvariantCulture);
        }

        private static double Area2(Vtx a, Vtx b, Vtx c)
        {
            double ux = b.X - a.X, uy = b.Y - a.Y, uz = b.Z - a.Z;
            double vx = c.X - a.X, vy = c.Y - a.Y, vz = c.Z - a.Z;
            double cx = uy * vz - uz * vy, cy = uz * vx - ux * vz, cz = ux * vy - uy * vx;
            return Math.Sqrt(cx * cx + cy * cy + cz * cz);
        }

        // Rotate so the smallest index is first; winding is preserved, so a back-to-back
        // pair of coincident faces is NOT treated as a duplicate.
        private static TriKey Canonical(int a, int b, int c)
        {
            TriKey k;
            if (a <= b && a <= c) { k.A = a; k.B = b; k.C = c; }
            else if (b <= a && b <= c) { k.A = b; k.B = c; k.C = a; }
            else { k.A = c; k.B = a; k.C = b; }
            return k;
        }

        public void Dispose()
        {
            _w.Flush();
            _w.Dispose();
        }
    }
}
