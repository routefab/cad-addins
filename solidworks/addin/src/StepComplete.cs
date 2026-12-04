// Puts the hidden components of a SolidWorks assembly back into its STEP file.
//
// SolidWorks leaves a hidden component out of the STEP export, although it is a real part of the product. The add-in
// knows the place of every component, hidden ones too (its transform). When the same part is in the STEP file at
// least once - a visible instance of the same fastener - its solid is already there, and a hidden instance is only
// one more "usage" of that product at another place. This adds those usages, written the way SolidWorks writes them.
//
// What is checked before anything is added: the places the data gives for the VISIBLE components must be the places
// the STEP file has for them. Only then are the places of the hidden ones trusted.
//
// This is the C# twin of pdm/step-complete.mjs (the Node tool). Both must write the very same file, so that whichever
// has put a STEP into the vault, the other finds nothing to change: pdm/test/step-complete.test.mjs compares them.
// A change here is a change there.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace RouteFab.SolidWorks
{
    public sealed class StepCompleted
    {
        public string Text = "";
        public int Added, Hidden, Checked;
        public List<string> Missing = new List<string>();
        /// <summary>"rows" | "columns" - which way round SolidWorks gave the rotation; "" when nothing was decided.</summary>
        public string Convention = "";
        public string Note = "";
    }

    public static class StepComplete
    {
        sealed class Ent { public long Id; public string Body = "", Type = ""; public List<long> Refs = new List<long>(); }
        /// <summary>A frame in its parent: origin O and the axes X, Y, Z as vectors of the parent.</summary>
        sealed class Pose { public double[] O, X, Y, Z; }
        sealed class Product { public string Name = ""; public long Def, Rep; public int UsedIn; }
        sealed class Usage { public string Parent = "", Child = ""; public Pose Pose; public long ChildOrigin; }
        sealed class Model
        {
            public List<Ent> All = new List<Ent>();
            public Dictionary<long, Ent> Entities = new Dictionary<long, Ent>();
            public Dictionary<long, List<Ent>> Users = new Dictionary<long, List<Ent>>();
            public List<Product> Products = new List<Product>();
            public List<Usage> Usages = new List<Usage>();
        }

        static readonly Regex Str = new Regex(@"'(?:[^']|'')*'");
        static readonly Regex Number = new Regex(@"-?\d+\.?\d*(?:[eE][-+]?\d+)?");
        static readonly Regex Ref = new Regex(@"#(\d+)");
        static readonly Regex Head = new Regex(@"^#(\d+)\s*=\s*");
        static readonly Regex TypeName = new Regex(@"^[A-Za-z0-9_]+");
        static readonly Regex ProductName = new Regex(@"^PRODUCT\s*\(\s*'((?:[^']|'')*)'", RegexOptions.IgnoreCase);
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        static string Decode(string s)
        {
            s = Regex.Replace(s, @"\\X2\\([0-9A-F]+)\\X0\\", m =>
            {
                string hex = m.Groups[1].Value;
                var sb = new StringBuilder();
                for (int k = 0; k + 4 <= hex.Length; k += 4) sb.Append((char)Convert.ToInt32(hex.Substring(k, 4), 16));
                return sb.ToString();
            });
            s = Regex.Replace(s, @"\\X\\([0-9A-F]{2})", m => ((char)Convert.ToInt32(m.Groups[1].Value, 16)).ToString());
            return s.Replace("''", "'");
        }

        // ---- vectors and poses ----
        static double Dot(double[] a, double[] b) { return a[0] * b[0] + a[1] * b[1] + a[2] * b[2]; }
        static double[] Cross(double[] a, double[] b) { return new[] { a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0] }; }
        static double[] Sub(double[] a, double[] b) { return new[] { a[0] - b[0], a[1] - b[1], a[2] - b[2] }; }
        static double[] Apply(Pose p, double[] v)
        {
            return new[]
            {
                p.O[0] + p.X[0] * v[0] + p.Y[0] * v[1] + p.Z[0] * v[2],
                p.O[1] + p.X[1] * v[0] + p.Y[1] * v[1] + p.Z[1] * v[2],
                p.O[2] + p.X[2] * v[0] + p.Y[2] * v[1] + p.Z[2] * v[2],
            };
        }
        static double[] Rotate(Pose p, double[] v) { return Sub(Apply(p, v), p.O); }
        static readonly Pose Identity = new Pose { O = new double[] { 0, 0, 0 }, X = new double[] { 1, 0, 0 }, Y = new double[] { 0, 1, 0 }, Z = new double[] { 0, 0, 1 } };

        /// <summary>inverse(a) then b: the frame b as seen from the frame a (both given in one common parent).</summary>
        static Pose Relative(Pose a, Pose b)
        {
            Func<double[], double[]> into = v => new[] { Dot(a.X, v), Dot(a.Y, v), Dot(a.Z, v) };
            return new Pose { O = into(Sub(b.O, a.O)), X = into(b.X), Y = into(b.Y), Z = into(b.Z) };
        }
        /// <summary>a then inverse(b): where a child sits when its frame b is laid onto the frame a of the parent.</summary>
        static Pose Onto(Pose a, Pose b)
        {
            Func<double[], double[]> axis = v => Rotate(a, new[] { Dot(b.X, v), Dot(b.Y, v), Dot(b.Z, v) });
            var pose = new Pose { O = new double[] { 0, 0, 0 }, X = axis(new double[] { 1, 0, 0 }), Y = axis(new double[] { 0, 1, 0 }), Z = axis(new double[] { 0, 0, 1 }) };
            var shift = Rotate(pose, b.O);
            pose.O = Sub(a.O, shift);
            return pose;
        }
        static bool Near(double[] u, double[] v, double tol) { return Math.Abs(u[0] - v[0]) <= tol && Math.Abs(u[1] - v[1]) <= tol && Math.Abs(u[2] - v[2]) <= tol; }
        static bool SamePose(Pose a, Pose b) { return Near(a.O, b.O, 0.01) && Near(a.X, b.X, 1e-5) && Near(a.Z, b.Z, 1e-5); }

        static bool IsNumber(object v) { return v is int || v is long || v is double || v is decimal || v is float; }
        /// <summary>The SolidWorks transform of a component (16 numbers: rotation, translation in metres) as a pose in millimetres.</summary>
        static Pose PoseOfTransform(object transform, string convention)
        {
            var raw = transform as object[];
            if (raw == null || raw.Length < 12 || raw.Any(v => !IsNumber(v))) return null;
            var t = raw.Select(v => Convert.ToDouble(v, Inv)).ToArray();
            var o = new[] { t[9] * 1000, t[10] * 1000, t[11] * 1000 };
            return convention == "rows"
                ? new Pose { O = o, X = new[] { t[0], t[1], t[2] }, Y = new[] { t[3], t[4], t[5] }, Z = new[] { t[6], t[7], t[8] } }
                : new Pose { O = o, X = new[] { t[0], t[3], t[6] }, Y = new[] { t[1], t[4], t[7] }, Z = new[] { t[2], t[5], t[8] } };
        }

        // ---- the STEP file ----
        static Model Parse(string text)
        {
            var start = Regex.Match(text, @"\bDATA\s*;");
            if (!start.Success) throw new FormatException("not a STEP file (no DATA section)");
            var m = new Model();
            int i = text.IndexOf(';', start.Index) + 1, n = text.Length;
            while (i < n)
            {
                // one statement: up to the next ";" that is not inside a quoted string
                int j = i;
                bool quoted = false;
                for (; j < n; j++)
                {
                    char c = text[j];
                    if (c == '\'') quoted = !quoted;
                    else if (c == ';' && !quoted) break;
                }
                string stmt = text.Substring(i, j - i).Trim();
                i = j + 1;
                if (stmt.Length == 0) continue;
                if (string.Equals(stmt, "ENDSEC", StringComparison.OrdinalIgnoreCase)) break;
                var head = Head.Match(stmt);
                if (!head.Success) continue;
                var e = new Ent { Id = long.Parse(head.Groups[1].Value, Inv), Body = stmt.Substring(head.Length) };
                e.Type = e.Body.Length > 0 && e.Body[0] == '(' ? "(" : TypeName.Match(e.Body).Value.ToUpperInvariant();
                foreach (Match r in Ref.Matches(Str.Replace(e.Body, "''"))) e.Refs.Add(long.Parse(r.Groups[1].Value, Inv));
                if (m.Entities.ContainsKey(e.Id)) m.All[m.All.FindIndex(x => x.Id == e.Id)] = e; else m.All.Add(e);
                m.Entities[e.Id] = e;
            }
            foreach (var e in m.All)
                foreach (long r in e.Refs)
                {
                    List<Ent> l;
                    if (!m.Users.TryGetValue(r, out l)) m.Users[r] = l = new List<Ent>();
                    l.Add(e);
                }
            return m;
        }
        static IEnumerable<Ent> UsersOf(Model m, long id, Func<string, bool> type)
        {
            List<Ent> l;
            return m.Users.TryGetValue(id, out l) ? l.Where(e => type(e.Type)) : Enumerable.Empty<Ent>();
        }
        static Ent Get(Model m, long id) { Ent e; return m.Entities.TryGetValue(id, out e) ? e : null; }
        static double[] Vec(Model m, long id, double[] fallback)
        {
            var e = Get(m, id);
            if (e == null) return fallback;
            var all = Number.Matches(Str.Replace(e.Body, ""));
            if (all.Count < 3) return fallback;
            var v = new double[3];
            for (int k = 0; k < 3; k++) v[k] = double.Parse(all[all.Count - 3 + k].Value, NumberStyles.Float, Inv);
            return v;
        }
        static Pose Placement(Model m, long id)
        {
            var e = Get(m, id);
            if (e == null || e.Type != "AXIS2_PLACEMENT_3D") return null;
            var args = new Regex(@"^[^(]*\(\s*''\s*,").Replace(Str.Replace(e.Body, "''"), "", 1).Split(',').Select(s => Regex.Replace(s, @"\)\s*$", "").Trim()).ToArray();
            Func<int, long> reference = k => k < args.Length && Regex.IsMatch(args[k], @"^#\d+$") ? long.Parse(args[k].Substring(1), Inv) : 0;
            var z = reference(1) != 0 ? Vec(m, reference(1), new double[] { 0, 0, 1 }) : new double[] { 0, 0, 1 };
            var x = reference(2) != 0 ? Vec(m, reference(2), new double[] { 1, 0, 0 }) : new double[] { 1, 0, 0 };
            var y = Cross(z, x);
            x = Cross(y, z);
            return new Pose { O = Vec(m, reference(0), new double[] { 0, 0, 0 }), X = x, Y = y, Z = z };
        }
        static HashSet<long> ItemsOf(Model m, long rep) { var e = Get(m, rep); return e == null ? new HashSet<long>() : new HashSet<long>(e.Refs); }

        static Model Read(string text)
        {
            var m = Parse(text);
            var byDef = new Dictionary<long, Product>();
            foreach (var e in m.All)
            {
                if (e.Type != "PRODUCT") continue;
                var name = ProductName.Match(e.Body);
                var defs = UsersOf(m, e.Id, t => t.StartsWith("PRODUCT_DEFINITION_FORMATION", StringComparison.Ordinal))
                    .SelectMany(f => UsersOf(m, f.Id, t => t == "PRODUCT_DEFINITION")).ToList();
                var p = new Product { Name = Decode(name.Success ? name.Groups[1].Value : ""), Def = defs.Count > 0 ? defs[0].Id : 0 };
                if (p.Def != 0)
                {
                    foreach (var pds in UsersOf(m, p.Def, t => t == "PRODUCT_DEFINITION_SHAPE"))
                        foreach (var sdr in UsersOf(m, pds.Id, t => t == "SHAPE_DEFINITION_REPRESENTATION"))
                            if (p.Rep == 0 && sdr.Refs.Count > 1) p.Rep = sdr.Refs[1];
                    foreach (var d in defs) byDef[d.Id] = p;
                }
                m.Products.Add(p);
            }
            foreach (var e in m.All)
            {
                if (e.Type != "NEXT_ASSEMBLY_USAGE_OCCURRENCE" || e.Refs.Count < 2) continue;
                Product parent, child;
                if (!byDef.TryGetValue(e.Refs[0], out parent) || !byDef.TryGetValue(e.Refs[1], out child)) continue;
                child.UsedIn += 1;
                Pose pose = null;
                long childOrigin = 0;
                foreach (var pds in UsersOf(m, e.Id, t => t == "PRODUCT_DEFINITION_SHAPE"))
                    foreach (var cdsr in UsersOf(m, pds.Id, t => t == "CONTEXT_DEPENDENT_SHAPE_REPRESENTATION"))
                    {
                        var rr = cdsr.Refs.Any(r => r != pds.Id) ? Get(m, cdsr.Refs.First(r => r != pds.Id)) : null;
                        Ent idt = null;
                        if (rr != null)
                            foreach (long r in rr.Refs) { var x = Get(m, r); if (x != null && x.Type == "ITEM_DEFINED_TRANSFORMATION") { idt = x; break; } }
                        if (idt == null || idt.Refs.Count < 2) continue;
                        var inParent = ItemsOf(m, parent.Rep);
                        long a = idt.Refs[0], b = idt.Refs[1];
                        long atParent = a, atChild = b;
                        if (inParent.Contains(b) && !inParent.Contains(a)) { atParent = b; atChild = a; }
                        Pose pp = Placement(m, atParent), pc = Placement(m, atChild);
                        if (pp != null && pc != null) { pose = Onto(pp, pc); childOrigin = atChild; }
                    }
                m.Usages.Add(new Usage { Parent = parent.Name, Child = child.Name, Pose = pose, ChildOrigin = childOrigin });
            }
            return m;
        }

        // ---- writing numbers the way the Node tool does: String(Number(v.toFixed(10))), with a decimal point ----
        internal static string Real(double v)
        {
            if (double.IsNaN(v) || double.IsInfinity(v) || Math.Abs(v) >= 1e15) return v.ToString("R", Inv);
            // 17 digits name the number exactly enough; decimal then rounds to 10 places without a second rounding
            decimal d = Math.Round(decimal.Parse(v.ToString("G17", Inv), NumberStyles.Float, Inv), 10, MidpointRounding.AwayFromZero);
            if (d == 0) return "0.";
            string sign = d < 0 ? "-" : "";
            decimal abs = Math.Abs(d);
            if (abs < 0.000001m)
            {
                // below a millionth a number is written with an exponent: 1.2E-7, 1.E-7
                string digits = abs.ToString("0.0000000000", Inv).Substring(2);   // the ten places
                int lead = 0;
                while (digits[lead] == '0') lead++;
                string mant = digits.Substring(lead).TrimEnd('0');
                return sign + mant[0] + "." + mant.Substring(1) + "E-" + (lead + 1).ToString(Inv);
            }
            string s = abs.ToString("0.##########", Inv);
            return sign + s + (s.Contains(".") ? "" : ".");
        }
        static string Triple(double[] v) { return "( " + Real(v[0]) + ", " + Real(v[1]) + ", " + Real(v[2]) + " )"; }

        sealed class Add { public string Parent, Child; public Pose Pose; }

        /// <summary>Adds usages of products that are in the file already.</summary>
        static string AddOccurrences(string text, Model m, List<Add> list, List<string> skipped, out int added)
        {
            added = 0;
            var byName = new Dictionary<string, Product>();
            foreach (var p in m.Products) byName[p.Name] = p;
            long next = (m.All.Count == 0 ? 0 : Math.Max(0, m.All.Max(e => e.Id))) + 1;
            int usage = m.Usages.Count;
            var lines = new List<string>();
            var intoRep = new List<KeyValuePair<long, List<long>>>();   // shape representation id -> placement ids to add to its items
            Func<long, List<long>> into = rep =>
            {
                foreach (var kv in intoRep) if (kv.Key == rep) return kv.Value;
                var l = new List<long>();
                intoRep.Add(new KeyValuePair<long, List<long>>(rep, l));
                return l;
            };
            foreach (var add in list)
            {
                Product parent, child;
                byName.TryGetValue(add.Parent ?? "", out parent);
                byName.TryGetValue(add.Child ?? "", out child);
                if (parent == null || parent.Def == 0 || parent.Rep == 0) { skipped.Add(add.Child); continue; }
                if (child == null || child.Def == 0 || child.Rep == 0) { skipped.Add(add.Child); continue; }
                var shape = Get(m, parent.Rep);
                if (shape == null || shape.Type != "SHAPE_REPRESENTATION") { skipped.Add(add.Child); continue; }
                if (m.Usages.Any(u => u.Parent == add.Parent && u.Child == add.Child && u.Pose != null && SamePose(u.Pose, add.Pose))) continue;   // already there
                // the child's own origin: the one its other usages lean on, else a placement among its shape items
                long origin = 0;
                var known = m.Usages.FirstOrDefault(u => u.Child == add.Child && u.ChildOrigin != 0);
                if (known != null) origin = known.ChildOrigin;
                if (origin == 0)
                {
                    var childShape = Get(m, child.Rep);
                    var seen = new HashSet<long>();
                    if (childShape != null)
                        foreach (long id in childShape.Refs)
                        {
                            if (!seen.Add(id)) continue;
                            var p = Placement(m, id);
                            if (p != null && SamePose(p, Identity)) { origin = id; break; }
                        }
                }
                if (origin == 0)
                {
                    origin = next + 3;
                    lines.Add("#" + next + " = CARTESIAN_POINT ( 'NONE', " + Triple(new double[] { 0, 0, 0 }) + " ) ;");
                    lines.Add("#" + (next + 1) + " = DIRECTION ( 'NONE', " + Triple(new double[] { 0, 0, 1 }) + " ) ;");
                    lines.Add("#" + (next + 2) + " = DIRECTION ( 'NONE', " + Triple(new double[] { 1, 0, 0 }) + " ) ;");
                    lines.Add("#" + origin + " = AXIS2_PLACEMENT_3D ( 'NONE', #" + next + ", #" + (next + 1) + ", #" + (next + 2) + " ) ;");
                    next += 4;
                    into(child.Rep).Add(origin);
                    m.Usages.Add(new Usage { Parent = "", Child = add.Child, Pose = null, ChildOrigin = origin });
                }
                long pt = next, dz = next + 1, dx = next + 2, pl = next + 3, idt = next + 4, rr = next + 5, nauo = next + 6, pds = next + 7, cdsr = next + 8;
                next += 9;
                usage += 1;
                lines.Add("#" + pt + " = CARTESIAN_POINT ( 'NONE', " + Triple(add.Pose.O) + " ) ;");
                lines.Add("#" + dz + " = DIRECTION ( 'NONE', " + Triple(add.Pose.Z) + " ) ;");
                lines.Add("#" + dx + " = DIRECTION ( 'NONE', " + Triple(add.Pose.X) + " ) ;");
                lines.Add("#" + pl + " = AXIS2_PLACEMENT_3D ( 'NONE', #" + pt + ", #" + dz + ", #" + dx + " ) ;");
                lines.Add("#" + idt + " = ITEM_DEFINED_TRANSFORMATION ( 'NONE', 'NONE', #" + pl + ", #" + origin + " ) ;");
                lines.Add("#" + rr + " = ( REPRESENTATION_RELATIONSHIP ('NONE','NONE', #" + parent.Rep + ", #" + child.Rep + " ) REPRESENTATION_RELATIONSHIP_WITH_TRANSFORMATION ( #" + idt + " )SHAPE_REPRESENTATION_RELATIONSHIP( ) );");
                lines.Add("#" + nauo + " = NEXT_ASSEMBLY_USAGE_OCCURRENCE ( 'NAUO" + usage + "', ' ', ' ', #" + parent.Def + ", #" + child.Def + ", $ ) ;");
                lines.Add("#" + pds + " = PRODUCT_DEFINITION_SHAPE ( 'NONE', 'NONE', #" + nauo + " ) ;");
                lines.Add("#" + cdsr + " = CONTEXT_DEPENDENT_SHAPE_REPRESENTATION ( #" + rr + ", #" + pds + " ) ;");
                into(parent.Rep).Add(pl);
                m.Usages.Add(new Usage { Parent = add.Parent, Child = add.Child, Pose = add.Pose, ChildOrigin = origin });
                added += 1;
            }
            if (lines.Count == 0) return text;
            string result = text;
            foreach (var kv in intoRep)
            {
                var head = new Regex(@"(#" + kv.Key + @"\s*=\s*SHAPE_REPRESENTATION\s*\(\s*'(?:[^']|'')*'\s*,\s*\()");
                if (!head.IsMatch(result)) throw new FormatException("the shape representation #" + kv.Key + " could not be extended");
                string ids = string.Join(", ", kv.Value.Select(id => "#" + id));
                result = head.Replace(result, x => x.Value + " " + ids + ",", 1);
            }
            int end = result.LastIndexOf("ENDSEC", StringComparison.Ordinal);
            return result.Substring(0, end) + string.Join("\n", lines) + "\n" + result.Substring(end);
        }

        // ---- the components of the add-in's data ----
        static Dictionary<string, object> Obj(object o) { return o as Dictionary<string, object>; }
        static object Val(Dictionary<string, object> c, string key) { object v; return c != null && c.TryGetValue(key, out v) ? v : null; }
        static string Text(Dictionary<string, object> c, string key) { return Val(c, key) as string; }
        static bool True(Dictionary<string, object> c, string key) { var v = Val(c, key); return v is bool && (bool)v; }
        /// <summary>suppression === 0: the component is suppressed.</summary>
        static bool Suppressed(Dictionary<string, object> c) { var v = Val(c, "suppression"); return IsNumber(v) && Convert.ToDouble(v, Inv) == 0; }
        static bool Visible(Dictionary<string, object> c) { return !True(c, "hidden") && !Suppressed(c) && !True(c, "envelope"); }
        static string BaseOf(string path)
        {
            string name = (path ?? "").Split('\\', '/').Last();
            return Regex.Replace(name, @"\.[A-Za-z0-9]+$", "");
        }

        /// <summary>Completes an assembly STEP with the hidden components of the add-in's data.</summary>
        /// <param name="components">the "components" of the data (name, path, configuration, parent, hidden, transform)</param>
        /// <param name="root">for the STEP of a sub-assembly: the name of the component that is that sub-assembly; "" = the product itself</param>
        public static StepCompleted FromComponents(string text, object[] components, string root = "")
        {
            root = root ?? "";
            var result = new StepCompleted { Text = text };
            var all = (components ?? new object[0]).Select(Obj).Where(c => c != null && Text(c, "name") != null).ToList();
            string prefix = root != "" ? root + "/" : "";
            var mine = all.Where(c => prefix == "" || Text(c, "name").StartsWith(prefix, StringComparison.Ordinal)).ToList();
            var hidden = mine.Where(c => True(c, "hidden") && !Suppressed(c) && !True(c, "envelope")).ToList();
            if (hidden.Count == 0) { result.Note = "no hidden components"; return result; }
            result.Hidden = hidden.Count;
            if (!mine.Any(c => Val(c, "transform") is object[])) { result.Note = "the data has no component places (sent by an older add-in): send the assembly again"; return result; }
            var m = Read(text);
            var top = m.Products.FirstOrDefault(p => p.UsedIn == 0 && m.Usages.Any(u => u.Parent == p.Name)) ?? m.Products.FirstOrDefault(p => p.UsedIn == 0);
            if (top == null) { result.Note = "the STEP file has no top product"; return result; }
            var lower = new Dictionary<string, string>();
            foreach (var p in m.Products) lower[p.Name.ToLowerInvariant()] = p.Name;
            Func<Dictionary<string, object>, string> productOf = c =>
            {
                string name;
                string stem = BaseOf(Text(c, "path"));
                if (lower.TryGetValue((stem + "_" + (Text(c, "configuration") ?? "")).ToLowerInvariant(), out name)) return name;
                return lower.TryGetValue(stem.ToLowerInvariant(), out name) ? name : "";
            };
            var byName = new Dictionary<string, Dictionary<string, object>>();
            foreach (var c in all) byName[Text(c, "name")] = c;
            Dictionary<string, object> rootComp = null;
            if (root != "") byName.TryGetValue(root, out rootComp);
            Func<Dictionary<string, object>, Dictionary<string, object>> parentOf = c =>
            {
                string parent = Text(c, "parent");
                Dictionary<string, object> p;
                return !string.IsNullOrEmpty(parent) && parent != root && byName.TryGetValue(parent, out p) ? p : null;
            };
            Func<Dictionary<string, object>, string> parentProduct = c => { var p = parentOf(c); return p != null ? productOf(p) : top.Name; };
            Func<Dictionary<string, object>, string, Pose> poseIn = (c, convention) =>
            {
                var own = PoseOfTransform(Val(c, "transform"), convention);
                var p = parentOf(c) ?? rootComp;
                if (own == null) return null;
                if (p == null) return own;
                var basePose = PoseOfTransform(Val(p, "transform"), convention);
                return basePose != null ? Relative(basePose, own) : null;
            };
            // Which way round SolidWorks gives the rotation is decided by the file itself: the visible components must
            // land where the STEP has them.
            var seen = mine.Where(c => Visible(c) && productOf(c) != "" && parentProduct(c) != "" && (parentOf(c) == null || Visible(parentOf(c)))).ToList();
            string best = "";
            int bestHits = -1;
            foreach (string convention in new[] { "rows", "columns" })
            {
                int hits = 0;
                foreach (var c in seen)
                {
                    var pose = poseIn(c, convention);
                    string parent = parentProduct(c), child = productOf(c);
                    if (pose != null && m.Usages.Any(u => u.Parent == parent && u.Child == child && u.Pose != null && SamePose(u.Pose, pose))) hits += 1;
                }
                if (hits > bestHits) { best = convention; bestHits = hits; }
            }
            result.Checked = seen.Count;
            if (seen.Count == 0 || bestHits < seen.Count)
            {
                result.Note = "the places in the data do not match the STEP file (" + Math.Max(bestHits, 0) + " of " + seen.Count + " visible components found where the data says): nothing was added";
                return result;
            }
            var list = new List<Add>();
            foreach (var c in hidden)
            {
                var above = parentOf(c);
                if (above != null && True(above, "hidden")) continue;   // comes with its hidden sub-assembly
                string child = productOf(c), parent = parentProduct(c);
                var pose = poseIn(c, best);
                if (child == "" || parent == "" || pose == null) { result.Missing.Add(Text(c, "name")); continue; }
                list.Add(new Add { Parent = parent, Child = child, Pose = pose });
            }
            var skipped = new List<string>();
            int added;
            result.Text = AddOccurrences(text, m, list, skipped, out added);
            result.Added = added;
            result.Missing.AddRange(skipped);
            result.Convention = best;
            return result;
        }
    }
}
