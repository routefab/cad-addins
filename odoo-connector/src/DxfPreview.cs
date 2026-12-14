// A DXF drawing as a picture, read and drawn on this computer: lines, arcs, circles, polylines, ellipses and splines of
// the ENTITIES section. Enough to look at a flat pattern without opening a CAD program; blocks, texts and dimensions
// are left out.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;

namespace RouteFab.Connector
{
    public static class DxfPreview
    {
        public sealed class Drawing
        {
            /// <summary>Every entity as a run of points, in drawing units.</summary>
            public List<PointF[]> Paths = new List<PointF[]>();
            public float MinX = float.MaxValue, MinY = float.MaxValue, MaxX = float.MinValue, MaxY = float.MinValue;
            /// <summary>Entities that were drawn, and entities of kinds this reader leaves out.</summary>
            public int Drawn, Skipped;
            public bool Empty { get { return Paths.Count == 0; } }
            public float Width { get { return Empty ? 0 : MaxX - MinX; } }
            public float Height { get { return Empty ? 0 : MaxY - MinY; } }
            internal void Add(List<PointF> points)
            {
                if (points.Count < 2) return;
                foreach (var p in points)
                {
                    if (p.X < MinX) MinX = p.X; if (p.X > MaxX) MaxX = p.X;
                    if (p.Y < MinY) MinY = p.Y; if (p.Y > MaxY) MaxY = p.Y;
                }
                Paths.Add(points.ToArray());
                Drawn++;
            }
        }

        sealed class Pair { public int Code; public string Value; }

        static double Num(string s)
        {
            double v;
            return double.TryParse((s ?? "").Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out v) ? v : 0;
        }
        static List<double> All(List<Pair> e, int code)
        {
            var list = new List<double>();
            foreach (var p in e) if (p.Code == code) list.Add(Num(p.Value));
            return list;
        }
        static double One(List<Pair> e, int code, double fallback = 0)
        {
            foreach (var p in e) if (p.Code == code) return Num(p.Value);
            return fallback;
        }

        /// <summary>Reads the drawing. A file that is not a DXF gives an empty drawing, not an error.</summary>
        public static Drawing Read(string path)
        {
            var d = new Drawing();
            var pairs = new List<Pair>();
            using (var r = new StreamReader(path))
            {
                string code;
                while ((code = r.ReadLine()) != null)
                {
                    string value = r.ReadLine();
                    if (value == null) break;
                    int c;
                    if (!int.TryParse(code.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out c)) continue;
                    pairs.Add(new Pair { Code = c, Value = value.Trim() });
                }
            }
            // the ENTITIES section only: blocks hold the same shapes a second time in files of some programs
            int at = 0;
            bool inside = false;
            for (; at < pairs.Count; at++)
            {
                if (pairs[at].Code == 0 && pairs[at].Value == "SECTION" && at + 1 < pairs.Count && pairs[at + 1].Code == 2)
                {
                    if (pairs[at + 1].Value == "ENTITIES") { inside = true; at += 2; break; }
                }
            }
            if (!inside) return d;
            List<PointF> polyline = null;       // a POLYLINE gathers its VERTEX entities until SEQEND
            bool polyClosed = false;
            var bulges = new List<double>();
            while (at < pairs.Count)
            {
                if (pairs[at].Code != 0) { at++; continue; }
                string kind = pairs[at].Value;
                if (kind == "ENDSEC" || kind == "EOF") break;
                var e = new List<Pair>();
                at++;
                while (at < pairs.Count && pairs[at].Code != 0) { e.Add(pairs[at]); at++; }
                if (kind == "LINE") d.Add(new List<PointF> { P(One(e, 10), One(e, 20)), P(One(e, 11), One(e, 21)) });
                else if (kind == "CIRCLE") d.Add(Arc(One(e, 10), One(e, 20), One(e, 40), 0, 2 * Math.PI));
                else if (kind == "ARC")
                {
                    double a0 = One(e, 50) * Math.PI / 180, a1 = One(e, 51) * Math.PI / 180;
                    while (a1 <= a0) a1 += 2 * Math.PI;
                    d.Add(Arc(One(e, 10), One(e, 20), One(e, 40), a0, a1));
                }
                else if (kind == "LWPOLYLINE") d.Add(Bulged(Points(e), BulgesOf(e), ((int)One(e, 70) & 1) == 1));
                else if (kind == "POLYLINE") { polyline = new List<PointF>(); bulges = new List<double>(); polyClosed = ((int)One(e, 70) & 1) == 1; }
                else if (kind == "VERTEX" && polyline != null) { polyline.Add(P(One(e, 10), One(e, 20))); bulges.Add(One(e, 42)); }
                else if (kind == "SEQEND" && polyline != null) { d.Add(Bulged(polyline, bulges, polyClosed)); polyline = null; }
                else if (kind == "ELLIPSE") d.Add(Ellipse(e));
                else if (kind == "SPLINE") d.Add(Spline(e));
                else if (kind != "VERTEX" && kind != "SEQEND") d.Skipped++;
            }
            return d;
        }

        static PointF P(double x, double y) { return new PointF((float)x, (float)y); }

        static List<PointF> Arc(double cx, double cy, double r, double a0, double a1)
        {
            var list = new List<PointF>();
            if (r <= 0) return list;
            int steps = Math.Max(8, (int)Math.Ceiling((a1 - a0) / (Math.PI / 36)));
            for (int i = 0; i <= steps; i++)
            {
                double a = a0 + (a1 - a0) * i / steps;
                list.Add(P(cx + r * Math.Cos(a), cy + r * Math.Sin(a)));
            }
            return list;
        }

        /// <summary>The vertices of an LWPOLYLINE: a 10 starts a vertex, the 20 after it ends it.</summary>
        static List<PointF> Points(List<Pair> e)
        {
            var list = new List<PointF>();
            double x = 0;
            bool has = false;
            foreach (var p in e)
            {
                if (p.Code == 10) { x = Num(p.Value); has = true; }
                else if (p.Code == 20 && has) { list.Add(P(x, Num(p.Value))); has = false; }
            }
            return list;
        }
        /// <summary>The bulge of every vertex of an LWPOLYLINE (0 where none is written).</summary>
        static List<double> BulgesOf(List<Pair> e)
        {
            var list = new List<double>();
            bool open = false;
            foreach (var p in e)
            {
                if (p.Code == 10) { if (open) list.Add(0); open = true; }
                else if (p.Code == 42 && open) { list.Add(Num(p.Value)); open = false; }
            }
            if (open) list.Add(0);
            return list;
        }
        /// <summary>A polyline whose segments may be arcs: the bulge is the tangent of a quarter of the arc's angle.</summary>
        static List<PointF> Bulged(List<PointF> v, List<double> bulge, bool closed)
        {
            var list = new List<PointF>();
            int n = v.Count;
            if (n < 2) return list;
            int segments = closed ? n : n - 1;
            list.Add(v[0]);
            for (int i = 0; i < segments; i++)
            {
                PointF a = v[i], b = v[(i + 1) % n];
                double bu = i < bulge.Count ? bulge[i] : 0;
                if (Math.Abs(bu) > 1e-9)
                {
                    double dx = b.X - a.X, dy = b.Y - a.Y, chord = Math.Sqrt(dx * dx + dy * dy);
                    if (chord > 1e-9)
                    {
                        double angle = 4 * Math.Atan(bu), radius = chord / (2 * Math.Sin(angle / 2));
                        double mid = Math.Atan2(dy, dx) + (Math.PI / 2 - angle / 2);
                        double cx = a.X + radius * Math.Cos(mid), cy = a.Y + radius * Math.Sin(mid);
                        double start = Math.Atan2(a.Y - cy, a.X - cx);
                        int steps = Math.Max(4, (int)Math.Ceiling(Math.Abs(angle) / (Math.PI / 36)));
                        for (int k = 1; k < steps; k++)
                        {
                            double t = start + angle * k / steps;
                            list.Add(P(cx + Math.Abs(radius) * Math.Cos(t), cy + Math.Abs(radius) * Math.Sin(t)));
                        }
                    }
                }
                list.Add(b);
            }
            return list;
        }

        static List<PointF> Ellipse(List<Pair> e)
        {
            double cx = One(e, 10), cy = One(e, 20), mx = One(e, 11), my = One(e, 21), ratio = One(e, 40, 1);
            double t0 = One(e, 41, 0), t1 = One(e, 42, 2 * Math.PI);
            while (t1 <= t0) t1 += 2 * Math.PI;
            double major = Math.Sqrt(mx * mx + my * my), turn = Math.Atan2(my, mx), minor = major * ratio;
            var list = new List<PointF>();
            if (major <= 0) return list;
            int steps = Math.Max(12, (int)Math.Ceiling((t1 - t0) / (Math.PI / 36)));
            for (int i = 0; i <= steps; i++)
            {
                double t = t0 + (t1 - t0) * i / steps, x = major * Math.Cos(t), y = minor * Math.Sin(t);
                list.Add(P(cx + x * Math.Cos(turn) - y * Math.Sin(turn), cy + x * Math.Sin(turn) + y * Math.Cos(turn)));
            }
            return list;
        }

        /// <summary>A spline by its control points and knots (de Boor); without knots - through its fit or control points.</summary>
        static List<PointF> Spline(List<Pair> e)
        {
            int degree = (int)One(e, 71, 3);
            var knots = All(e, 40);
            var ctrl = Points(e);
            var fit = new List<PointF>();
            double fx = 0;
            bool has = false;
            foreach (var p in e)
            {
                if (p.Code == 11) { fx = Num(p.Value); has = true; }
                else if (p.Code == 21 && has) { fit.Add(P(fx, Num(p.Value))); has = false; }
            }
            int n = ctrl.Count;
            if (n < 2 || degree < 1 || knots.Count != n + degree + 1) return fit.Count >= 2 ? fit : ctrl;
            var weights = All(e, 41);
            bool weighted = weights.Count == n;
            double u0 = knots[degree], u1 = knots[n];
            var list = new List<PointF>();
            int steps = Math.Max(16, n * 8);
            for (int s = 0; s <= steps; s++)
            {
                double u = s == steps ? u1 : u0 + (u1 - u0) * s / steps;
                int k = degree;
                while (k < n - 1 && u >= knots[k + 1]) k++;
                var x = new double[degree + 1]; var y = new double[degree + 1]; var w = new double[degree + 1];
                for (int j = 0; j <= degree; j++)
                {
                    int i = k - degree + j;
                    w[j] = weighted ? weights[i] : 1;
                    x[j] = ctrl[i].X * w[j]; y[j] = ctrl[i].Y * w[j];
                }
                for (int r = 1; r <= degree; r++)
                    for (int j = degree; j >= r; j--)
                    {
                        int i = k - degree + j;
                        double den = knots[i + degree - r + 1] - knots[i];
                        double a = den == 0 ? 0 : (u - knots[i]) / den;
                        x[j] = (1 - a) * x[j - 1] + a * x[j]; y[j] = (1 - a) * y[j - 1] + a * y[j]; w[j] = (1 - a) * w[j - 1] + a * w[j];
                    }
                double ww = w[degree] == 0 ? 1 : w[degree];
                list.Add(P(x[degree] / ww, y[degree] / ww));
            }
            return list;
        }

        /// <summary>The drawing fitted into a picture of that size, Y up as in the drawing.</summary>
        public static Bitmap Render(Drawing d, int width, int height, Color back, Color ink)
        {
            width = Math.Max(8, width); height = Math.Max(8, height);
            var b = new Bitmap(width, height);
            using (var g = Graphics.FromImage(b))
            {
                g.Clear(back);
                if (d == null || d.Empty) return b;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                float margin = Math.Min(width, height) * 0.06f + 4;
                float w = Math.Max(d.Width, 1e-6f), h = Math.Max(d.Height, 1e-6f);
                float scale = Math.Min((width - 2 * margin) / w, (height - 2 * margin) / h);
                float ox = (width - w * scale) / 2 - d.MinX * scale, oy = (height + h * scale) / 2 + d.MinY * scale;
                using (var pen = new Pen(ink, 1.3f) { LineJoin = LineJoin.Round })
                    foreach (var path in d.Paths)
                    {
                        var pts = new PointF[path.Length];
                        for (int i = 0; i < path.Length; i++) pts[i] = new PointF(ox + path[i].X * scale, oy - path[i].Y * scale);
                        g.DrawLines(pen, pts);
                    }
            }
            return b;
        }
    }
}
