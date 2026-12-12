// Adds COLRv0 ("flat colour") layers to a font that only has COLRv1 colour glyphs.
//
// Noto Color Emoji stores its emoji as COLRv1 and SVG. Apps that ask DirectWrite for
// plain COLR glyphs (GPUI apps such as Discord's Phoenix client and Zed, for example)
// find nothing and draw a blank, because the plain outlines are empty too. Microsoft's
// font has both versions, so this gives Noto the missing one.
//
// The COLRv1 and SVG data are left exactly as they are. COLRv0 can only stack
// single-colour shapes, so:
//   - a gradient becomes its average colour over the shape it fills
//   - the soft-light shading on waving flags is dropped
//   - neighbouring shapes of the same colour are merged, and invisible specks are
//     dropped, to stay inside the 65,535 limits for glyphs and layers
// Written for C# 5, like the rest of the app.

using System;
using System.Collections.Generic;
using System.IO;

namespace EmojiFlagFix
{
    public class FlatColor
    {
        struct Pt { public double X, Y; public bool On; }

        struct Mat // x' = A x + C y + E, y' = B x + D y + F
        {
            public double A, B, C, D, E, F;
            public static Mat Id { get { return new Mat { A = 1, D = 1 }; } }
            public bool IsIdentity
            {
                get
                {
                    return Math.Abs(A - 1) < 1e-6 && Math.Abs(D - 1) < 1e-6 && Math.Abs(B) < 1e-6 &&
                           Math.Abs(C) < 1e-6 && Math.Abs(E) < 1e-6 && Math.Abs(F) < 1e-6;
                }
            }
            // The result applies 'inner' first, then this.
            public Mat Times(Mat i)
            {
                return new Mat
                {
                    A = A * i.A + C * i.B, B = B * i.A + D * i.B,
                    C = A * i.C + C * i.D, D = B * i.C + D * i.D,
                    E = A * i.E + C * i.F + E, F = B * i.E + D * i.F + F
                };
            }
            public void Apply(double x, double y, out double ox, out double oy) { ox = A * x + C * y + E; oy = B * x + D * y + F; }
            public bool Invert(out Mat r)
            {
                double det = A * D - B * C; r = Id;
                if (Math.Abs(det) < 1e-12) return false;
                r = new Mat { A = D / det, B = -B / det, C = -C / det, D = A / det, E = (C * F - D * E) / det, F = (B * E - A * F) / det };
                return true;
            }
        }

        struct Rgba { public double R, G, B, A; } // 0..1, not premultiplied

        class Shape
        {
            public List<List<Pt>> Contours = new List<List<Pt>>();
            public int SourceGlyph = -1;  // set while the shape is an unchanged glyph of the font
            public uint Color;            // RRGGBBAA
            public double X0 = 1e9, Y0 = 1e9, X1 = -1e9, Y1 = -1e9, Area, Signed;
            public bool Opaque { get { return (Color & 0xFF) == 0xFF; } }
            public bool Touches(Shape o) { return X0 < o.X1 && o.X0 < X1 && Y0 < o.Y1 && o.Y0 < Y1; }
        }

        const int MaxGlyphs = 65535, MaxLayers = 65535;

        readonly SfntFont font;
        readonly Action<string> log;
        readonly byte[] colr, cpal, glyf, loca;
        readonly bool longLoca;
        readonly int numGlyphs;
        int layerList;

        FlatColor(SfntFont f, Action<string> logger)
        {
            font = f; log = logger;
            foreach (var t in new[] { "COLR", "CPAL", "glyf", "loca", "head", "maxp", "hhea", "hmtx" })
                if (!f.HasTable(t)) throw new InvalidDataException("The font has no '" + t + "' table.");
            colr = f.Tables["COLR"]; cpal = f.Tables["CPAL"]; glyf = f.Tables["glyf"]; loca = f.Tables["loca"];
            longLoca = U16(f.Tables["head"], 50) != 0;
            numGlyphs = U16(f.Tables["maxp"], 4);
        }

        // True when the font has COLRv1 glyphs but no COLRv0 ones.
        public static bool Needed(SfntFont f)
        {
            byte[] c;
            return f.Tables.TryGetValue("COLR", out c) && c.Length >= 34 && U16(c, 0) == 1 && U16(c, 2) == 0 && U32(c, 14) != 0
                && f.HasTable("glyf");
        }

        public static void Add(SfntFont f, Action<string> log)
        {
            if (!Needed(f)) throw new InvalidDataException("This font doesn't need COLRv0 layers (or isn't a COLRv1 TrueType font).");
            new FlatColor(f, log).Run();
        }

        // -------------------------------------------------------------- main --

        void Run()
        {
            layerList = (int)U32(colr, 18);
            int list = (int)U32(colr, 14);
            int count = (int)U32(colr, list);
            var bases = new SortedDictionary<int, List<Shape>>();
            int raw = 0;
            for (int i = 0; i < count; i++)
            {
                int gid = U16(colr, list + 4 + 6 * i);
                var shapes = new List<Shape>();
                Walk(list + (int)U32(colr, list + 6 + 6 * i), Mat.Id, 1.0, shapes);
                raw += shapes.Count;
                bases[gid] = shapes;
            }
            log("Read " + count + " emoji, " + raw + " shapes");

            // Raise the "too small to see" limit until everything fits.
            // Areas are in font units; at 1024 units per em a pixel of a 48 px emoji is about 450.
            double[] limits = { 4, 10, 20, 40, 70, 110, 160, 220, 300, 400 };
            foreach (double limit in limits)
            {
                var slim = new SortedDictionary<int, List<Shape>>();
                int layers = 0, added = 0;
                var seen = new Dictionary<string, bool>();
                foreach (var kv in bases)
                {
                    var l = Simplify(kv.Value, limit);
                    slim[kv.Key] = l;
                    layers += l.Count;
                    foreach (var s in l) if (s.SourceGlyph < 0) { string k = Key(s); if (!seen.ContainsKey(k)) { seen[k] = true; added++; } }
                }
                log(string.Format("Dropping shapes under {0} square units: {1} layers, {2} new glyphs", limit, layers, added));
                if (layers <= MaxLayers && numGlyphs + added <= MaxGlyphs) { Write(slim); return; }
            }
            throw new InvalidDataException("The emoji are too complex to fit in a COLRv0 table.");
        }

        List<Shape> Simplify(List<Shape> src, double limit)
        {
            // An emoji made of thousands of shapes gets a stricter limit than a simple one.
            double lim = limit * Math.Max(1, src.Count / 60.0);
            var res = new List<Shape>();
            foreach (var s in src)
            {
                if (s.Contours.Count == 0 || s.Area < lim || (s.Color & 0xFF) < 5) continue;
                // Join an earlier shape of the same colour if nothing in between covers this one.
                int into = -1;
                for (int i = res.Count - 1; i >= 0; i--)
                {
                    if (res[i].Color == s.Color && (s.Opaque || !res[i].Touches(s))) { into = i; break; }
                    if (res[i].Touches(s)) break;
                }
                if (into < 0) { res.Add(s); continue; }
                res[into] = Merge(res[into], s);
            }
            return res;
        }

        static Shape Merge(Shape a, Shape b)
        {
            var m = new Shape { Color = a.Color };
            m.Contours.AddRange(a.Contours);
            bool flip = (a.Signed < 0) != (b.Signed < 0); // opposite directions would cut holes where they overlap
            foreach (var c in b.Contours)
            {
                if (!flip) { m.Contours.Add(c); continue; }
                var r = new List<Pt>(c); r.Reverse(); m.Contours.Add(r);
            }
            m.X0 = Math.Min(a.X0, b.X0); m.Y0 = Math.Min(a.Y0, b.Y0); m.X1 = Math.Max(a.X1, b.X1); m.Y1 = Math.Max(a.Y1, b.Y1);
            m.Area = a.Area + b.Area;
            m.Signed = a.Signed + (flip ? -b.Signed : b.Signed);
            return m;
        }

        // ------------------------------------------------------- COLRv1 paint --

        void Walk(int o, Mat t, double alpha, List<Shape> res)
        {
            int f = colr[o];
            Mat m;
            if (f == 1) // PaintColrLayers
            {
                int n = colr[o + 1]; long first = U32(colr, o + 2);
                for (int i = 0; i < n; i++)
                    Walk(layerList + (int)U32(colr, layerList + 4 + 4 * (int)(first + i)), t, alpha, res);
            }
            else if (f == 10) // PaintGlyph
            {
                int gid = U16(colr, o + 4);
                var s = new Shape { Contours = Outline(gid, t, 0) };
                if (t.IsIdentity) s.SourceGlyph = gid;
                Measure(s);
                if (s.Contours.Count == 0) return;
                Rgba c = Fill(o + U24(colr, o + 1), t, s);
                c.A *= alpha;
                s.Color = Pack(c);
                res.Add(s);
            }
            else if (f == 32) // PaintComposite
            {
                int src = o + U24(colr, o + 1), mode = colr[o + 4], dst = o + U24(colr, o + 5);
                if (mode == 5 && colr[dst] == 2) // SRC_IN with a solid: group opacity
                    Walk(src, t, alpha * SolidAt(dst).A, res);
                else if (mode == 20) // SOFT_LIGHT: shading over the backdrop
                    Walk(dst, t, alpha, res);
                else if (mode == 3) { Walk(dst, t, alpha, res); Walk(src, t, alpha, res); }
                else throw new InvalidDataException("Unsupported blend mode " + mode + " in the COLR table.");
            }
            else if (Transform(o, f, out m)) Walk(o + U24(colr, o + 1), t.Times(m), alpha, res);
            else throw new InvalidDataException("Unsupported paint format " + f + " in the COLR table.");
        }

        bool Transform(int o, int f, out Mat m)
        {
            m = Mat.Id;
            switch (f)
            {
                case 12:
                    int p = o + U24(colr, o + 4);
                    m = new Mat { A = Fix(p), B = Fix(p + 4), C = Fix(p + 8), D = Fix(p + 12), E = Fix(p + 16), F = Fix(p + 20) };
                    return true;
                case 14: m.E = S16(colr, o + 4); m.F = S16(colr, o + 6); return true;
                case 16: m.A = F2(o + 4); m.D = F2(o + 6); return true;
                case 18: m.A = F2(o + 4); m.D = F2(o + 6); m = Around(m, o + 8); return true;
                case 20: m.A = m.D = F2(o + 4); return true;
                case 22: m.A = m.D = F2(o + 4); m = Around(m, o + 6); return true;
                case 24: m = Rotate(F2(o + 4)); return true;
                case 26: m = Around(Rotate(F2(o + 4)), o + 6); return true;
                case 28: m = Skew(F2(o + 4), F2(o + 6)); return true;
                case 30: m = Around(Skew(F2(o + 4), F2(o + 6)), o + 8); return true;
            }
            return false;
        }

        Mat Around(Mat m, int o)
        {
            double x = S16(colr, o), y = S16(colr, o + 2);
            var to = Mat.Id; to.E = x; to.F = y;
            var back = Mat.Id; back.E = -x; back.F = -y;
            return to.Times(m).Times(back);
        }
        static Mat Rotate(double half)
        {
            double a = half * Math.PI;
            return new Mat { A = Math.Cos(a), B = Math.Sin(a), C = -Math.Sin(a), D = Math.Cos(a) };
        }
        static Mat Skew(double x, double y)
        {
            return new Mat { A = 1, B = Math.Tan(y * Math.PI), C = -Math.Tan(x * Math.PI), D = 1 };
        }

        // ------------------------------------------------------------- fills --

        Rgba Fill(int o, Mat t, Shape s)
        {
            int f = colr[o];
            Mat m;
            if (f == 2) return SolidAt(o);
            if (Transform(o, f, out m)) return Fill(o + U24(colr, o + 1), t.Times(m), s);
            if (f != 4 && f != 6 && f != 8) throw new InvalidDataException("Unsupported fill format " + f + " in the COLR table.");

            int line = o + U24(colr, o + 1);
            int extend = colr[line], n = U16(colr, line + 1);
            var at = new double[n]; var col = new Rgba[n];
            for (int i = 0; i < n; i++)
            {
                int q = line + 3 + 6 * i;
                at[i] = F2(q); col[i] = Entry(U16(colr, q + 2), F2(q + 4));
            }
            SortStops(at, col);

            Mat inv;
            double r = 0, g = 0, b = 0, a = 0; int hits = 0;
            if (t.Invert(out inv))
                foreach (var p in Samples(s))
                {
                    double x, y, pos;
                    inv.Apply(p.X, p.Y, out x, out y);
                    if (!Position(o, f, x, y, out pos)) { hits++; continue; } // outside a cone: transparent
                    Rgba c = Ramp(at, col, extend, pos);
                    r += c.R * c.A; g += c.G * c.A; b += c.B * c.A; a += c.A; hits++;
                }
            if (hits == 0 || a <= 0) { var c = col[n / 2]; if (hits > 0) c.A = 0; return c; }
            return new Rgba { R = r / a, G = g / a, B = b / a, A = a / hits };
        }

        bool Position(int o, int f, double x, double y, out double pos)
        {
            pos = 0;
            double x0 = S16(colr, o + 4), y0 = S16(colr, o + 6);
            if (f == 4)
            {
                double x1 = S16(colr, o + 8), y1 = S16(colr, o + 10), x2 = S16(colr, o + 12), y2 = S16(colr, o + 14);
                // p3 is p1 projected onto the line through p0 perpendicular to p0-p2.
                double px = y2 - y0, py = -(x2 - x0), len = px * px + py * py;
                if (len < 1e-9) return false;
                double k = ((x1 - x0) * px + (y1 - y0) * py) / len;
                double dx = px * k, dy = py * k, d = dx * dx + dy * dy;
                if (d < 1e-9) return false;
                pos = ((x - x0) * dx + (y - y0) * dy) / d;
                return true;
            }
            if (f == 6)
            {
                double r0 = U16(colr, o + 8), x1 = S16(colr, o + 10), y1 = S16(colr, o + 12), r1 = U16(colr, o + 14);
                double cx = x1 - x0, cy = y1 - y0, dr = r1 - r0, qx = x - x0, qy = y - y0;
                double a = cx * cx + cy * cy - dr * dr, b = qx * cx + qy * cy + r0 * dr, c = qx * qx + qy * qy - r0 * r0;
                if (Math.Abs(a) < 1e-9)
                {
                    if (Math.Abs(b) < 1e-9) return false;
                    pos = c / (2 * b);
                    return r0 + pos * dr >= 0;
                }
                double disc = b * b - a * c;
                if (disc < 0) return false;
                double sq = Math.Sqrt(disc), t1 = (b + sq) / a, t2 = (b - sq) / a;
                double hi = Math.Max(t1, t2), lo = Math.Min(t1, t2);
                if (r0 + hi * dr >= 0) { pos = hi; return true; }
                if (r0 + lo * dr >= 0) { pos = lo; return true; }
                return false;
            }
            double start = F2(o + 8) * 180 + 180, end = F2(o + 10) * 180 + 180;
            double ang = Math.Atan2(y - y0, x - x0) * 180 / Math.PI; if (ang < 0) ang += 360;
            if (Math.Abs(end - start) < 1e-9) return false;
            pos = (ang - start) / (end - start);
            return true;
        }

        static Rgba Ramp(double[] at, Rgba[] c, int extend, double p)
        {
            int n = at.Length;
            double lo = at[0], hi = at[n - 1], w = hi - lo;
            if (w > 1e-9 && extend != 0)
            {
                double u = (p - lo) / w;
                if (extend == 1) u -= Math.Floor(u);
                else { u = Math.Abs(u % 2); if (u > 1) u = 2 - u; }
                p = lo + u * w;
            }
            if (p <= lo) return c[0];
            if (p >= hi) return c[n - 1];
            for (int i = 1; i < n; i++)
                if (p <= at[i])
                {
                    double d = at[i] - at[i - 1], k = d < 1e-9 ? 1 : (p - at[i - 1]) / d;
                    return new Rgba
                    {
                        R = c[i - 1].R + (c[i].R - c[i - 1].R) * k, G = c[i - 1].G + (c[i].G - c[i - 1].G) * k,
                        B = c[i - 1].B + (c[i].B - c[i - 1].B) * k, A = c[i - 1].A + (c[i].A - c[i - 1].A) * k
                    };
                }
            return c[n - 1];
        }

        static void SortStops(double[] at, Rgba[] c)
        {
            for (int i = 1; i < at.Length; i++) // insertion sort: stable, and there are only a few
                for (int j = i; j > 0 && at[j] < at[j - 1]; j--)
                {
                    double a = at[j]; at[j] = at[j - 1]; at[j - 1] = a;
                    Rgba x = c[j]; c[j] = c[j - 1]; c[j - 1] = x;
                }
        }

        Rgba SolidAt(int o) { return Entry(U16(colr, o + 1), F2(o + 3)); }

        Rgba Entry(int index, double alpha)
        {
            if (index == 0xFFFF) return new Rgba { A = alpha }; // "text colour"; black is the best fixed guess
            int p = (int)U32(cpal, 8) + 4 * (U16(cpal, 12) + index);
            return new Rgba { B = cpal[p] / 255.0, G = cpal[p + 1] / 255.0, R = cpal[p + 2] / 255.0, A = cpal[p + 3] / 255.0 * alpha };
        }

        static uint Pack(Rgba c)
        {
            return ((uint)Byte(c.R) << 24) | ((uint)Byte(c.G) << 16) | ((uint)Byte(c.B) << 8) | (uint)Byte(c.A);
        }
        static int Byte(double v) { return Math.Max(0, Math.Min(255, (int)Math.Round(v * 255))); }

        // ---------------------------------------------------------- outlines --

        List<List<Pt>> Outline(int gid, Mat t, int depth)
        {
            var res = new List<List<Pt>>();
            if (gid >= numGlyphs || depth > 8) return res;
            int s = LocaAt(gid), e = LocaAt(gid + 1);
            if (e <= s) return res;
            int nc = S16(glyf, s), p = s + 10;
            if (nc < 0)
            {
                int flags;
                do
                {
                    flags = U16(glyf, p); int g = U16(glyf, p + 2); p += 4;
                    if ((flags & 2) == 0) throw new InvalidDataException("Glyph " + gid + " uses point-matched components.");
                    var m = Mat.Id;
                    if ((flags & 1) != 0) { m.E = S16(glyf, p); m.F = S16(glyf, p + 2); p += 4; }
                    else { m.E = (sbyte)glyf[p]; m.F = (sbyte)glyf[p + 1]; p += 2; }
                    if ((flags & 8) != 0) { m.A = m.D = S16(glyf, p) / 16384.0; p += 2; }
                    else if ((flags & 0x40) != 0) { m.A = S16(glyf, p) / 16384.0; m.D = S16(glyf, p + 2) / 16384.0; p += 4; }
                    else if ((flags & 0x80) != 0)
                    {
                        m.A = S16(glyf, p) / 16384.0; m.B = S16(glyf, p + 2) / 16384.0;
                        m.C = S16(glyf, p + 4) / 16384.0; m.D = S16(glyf, p + 6) / 16384.0; p += 8;
                    }
                    res.AddRange(Outline(g, t.Times(m), depth + 1));
                } while ((flags & 0x20) != 0);
                return res;
            }

            var ends = new int[nc];
            for (int i = 0; i < nc; i++) { ends[i] = U16(glyf, p); p += 2; }
            p += 2 + U16(glyf, p);
            int n = nc == 0 ? 0 : ends[nc - 1] + 1;
            var fl = new byte[n];
            for (int i = 0; i < n; )
            {
                byte f = glyf[p++]; fl[i++] = f;
                if ((f & 8) != 0) for (int k = glyf[p++]; k > 0; k--) fl[i++] = f;
            }
            var xs = new int[n]; var ys = new int[n]; int v = 0;
            for (int i = 0; i < n; i++)
            {
                if ((fl[i] & 2) != 0) { int d = glyf[p++]; v += (fl[i] & 16) != 0 ? d : -d; }
                else if ((fl[i] & 16) == 0) { v += S16(glyf, p); p += 2; }
                xs[i] = v;
            }
            v = 0;
            for (int i = 0; i < n; i++)
            {
                if ((fl[i] & 4) != 0) { int d = glyf[p++]; v += (fl[i] & 32) != 0 ? d : -d; }
                else if ((fl[i] & 32) == 0) { v += S16(glyf, p); p += 2; }
                ys[i] = v;
            }
            int at = 0;
            foreach (int end in ends)
            {
                var c = new List<Pt>();
                for (; at <= end; at++)
                {
                    double x, y; t.Apply(xs[at], ys[at], out x, out y);
                    c.Add(new Pt { X = x, Y = y, On = (fl[at] & 1) != 0 });
                }
                if (c.Count > 1) res.Add(c);
            }
            return res;
        }

        int LocaAt(int g) { return longLoca ? (int)U32(loca, 4 * g) : 2 * U16(loca, 2 * g); }

        static List<Pt> Flatten(List<Pt> c)
        {
            var res = new List<Pt>(); int n = c.Count;
            Pt start = c[0];
            if (!start.On) start = c[n - 1].On ? c[n - 1] : Mid(c[0], c[n - 1]);
            Pt cur = start; res.Add(cur);
            bool have = false; Pt ctl = new Pt();
            for (int i = 0; i <= n; i++)
            {
                Pt q = i < n ? c[i] : start; if (i == n) q.On = true;
                if (q.On) { if (have) { Curve(res, cur, ctl, q); have = false; } else res.Add(q); cur = q; }
                else { if (have) { Pt m = Mid(ctl, q); Curve(res, cur, ctl, m); cur = m; } ctl = q; have = true; }
            }
            return res;
        }
        static Pt Mid(Pt a, Pt b) { return new Pt { X = (a.X + b.X) / 2, Y = (a.Y + b.Y) / 2, On = true }; }
        static void Curve(List<Pt> res, Pt a, Pt c, Pt b)
        {
            for (int i = 1; i <= 4; i++)
            {
                double t = i / 4.0, u = 1 - t;
                res.Add(new Pt { X = u * u * a.X + 2 * u * t * c.X + t * t * b.X, Y = u * u * a.Y + 2 * u * t * c.Y + t * t * b.Y, On = true });
            }
        }

        static void Measure(Shape s)
        {
            double sum = 0;
            foreach (var c in s.Contours)
            {
                var f = Flatten(c); Pt a = f[f.Count - 1];
                foreach (var b in f)
                {
                    sum += a.X * b.Y - b.X * a.Y; a = b;
                    if (b.X < s.X0) s.X0 = b.X; if (b.X > s.X1) s.X1 = b.X;
                    if (b.Y < s.Y0) s.Y0 = b.Y; if (b.Y > s.Y1) s.Y1 = b.Y;
                }
            }
            s.Signed = sum / 2; s.Area = Math.Abs(s.Signed);
        }

        // Points inside the shape, on a 24 x 24 grid over its box (non-zero fill rule).
        static List<Pt> Samples(Shape s)
        {
            const int N = 24;
            var res = new List<Pt>(); var flat = new List<List<Pt>>();
            foreach (var c in s.Contours) flat.Add(Flatten(c));
            for (int j = 0; j < N; j++)
            {
                double y = s.Y0 + (j + 0.5) * (s.Y1 - s.Y0) / N;
                var xs = new List<KeyValuePair<double, int>>();
                foreach (var c in flat)
                {
                    Pt a = c[c.Count - 1];
                    foreach (var b in c)
                    {
                        if ((a.Y <= y) != (b.Y <= y))
                            xs.Add(new KeyValuePair<double, int>(a.X + (y - a.Y) * (b.X - a.X) / (b.Y - a.Y), b.Y > a.Y ? 1 : -1));
                        a = b;
                    }
                }
                xs.Sort(delegate (KeyValuePair<double, int> a, KeyValuePair<double, int> b) { return a.Key.CompareTo(b.Key); });
                int w = 0, k = 0;
                for (int i = 0; i < N; i++)
                {
                    double x = s.X0 + (i + 0.5) * (s.X1 - s.X0) / N;
                    while (k < xs.Count && xs[k].Key <= x) w += xs[k++].Value;
                    if (w != 0) res.Add(new Pt { X = x, Y = y });
                }
            }
            if (res.Count == 0) res.Add(new Pt { X = (s.X0 + s.X1) / 2, Y = (s.Y0 + s.Y1) / 2 });
            return res;
        }

        // ------------------------------------------------------------ output --

        static string Key(Shape s) { return Convert.ToBase64String(Encode(s)); }

        static byte[] Encode(Shape s)
        {
            var ends = new List<int>(); var pts = new List<Pt>();
            foreach (var c in s.Contours)
            {
                foreach (var p in c) pts.Add(new Pt { X = Math.Round(p.X), Y = Math.Round(p.Y), On = p.On });
                ends.Add(pts.Count - 1);
            }
            int x0 = int.MaxValue, y0 = int.MaxValue, x1 = int.MinValue, y1 = int.MinValue;
            foreach (var p in pts)
            {
                x0 = Math.Min(x0, (int)p.X); x1 = Math.Max(x1, (int)p.X);
                y0 = Math.Min(y0, (int)p.Y); y1 = Math.Max(y1, (int)p.Y);
            }
            var o = new MemoryStream(); var xb = new MemoryStream(); var yb = new MemoryStream();
            P16(o, ends.Count); P16(o, x0); P16(o, y0); P16(o, x1); P16(o, y1);
            foreach (int e in ends) P16(o, e);
            P16(o, 0);
            int lx = 0, ly = 0, last = -1, rep = 0;
            var fl = new List<byte>();
            foreach (var p in pts)
            {
                int dx = (int)p.X - lx, dy = (int)p.Y - ly; lx = (int)p.X; ly = (int)p.Y;
                int f = p.On ? 1 : 0;
                if (dx == 0) f |= 16; else if (Math.Abs(dx) < 256) { f |= 2 | (dx > 0 ? 16 : 0); xb.WriteByte((byte)Math.Abs(dx)); } else P16(xb, dx);
                if (dy == 0) f |= 32; else if (Math.Abs(dy) < 256) { f |= 4 | (dy > 0 ? 32 : 0); yb.WriteByte((byte)Math.Abs(dy)); } else P16(yb, dy);
                if (f == last && rep < 255)
                {
                    if (rep == 0) { fl[fl.Count - 1] |= 8; fl.Add(1); } else fl[fl.Count - 1]++;
                    rep++;
                }
                else { fl.Add((byte)f); last = f; rep = 0; }
            }
            o.Write(fl.ToArray(), 0, fl.Count);
            xb.WriteTo(o); yb.WriteTo(o);
            while (o.Length % 4 != 0) o.WriteByte(0);
            return o.ToArray();
        }

        void Write(SortedDictionary<int, List<Shape>> bases)
        {
            var newGlyf = new MemoryStream(); newGlyf.Write(glyf, 0, glyf.Length);
            while (newGlyf.Length % 4 != 0) newGlyf.WriteByte(0);
            var newLoca = new MemoryStream();
            // Empty glyphs at the end move past the padding; otherwise the padding would become their (broken) outline.
            int oldEnd = LocaAt(numGlyphs);
            for (int i = 0; i < numGlyphs; i++) P32(newLoca, LocaAt(i) == oldEnd ? (uint)newGlyf.Length : (uint)LocaAt(i));
            var lsb = new List<int>(); var tsb = new List<int>();
            var ids = new Dictionary<string, int>();
            var colors = new Dictionary<uint, int>(); var extra = new List<uint>();
            int oldColors = U16(cpal, 2), maxPts = 0, maxCont = 0;
            var baseRec = new MemoryStream(); var layerRec = new MemoryStream();
            int layers = 0, nBase = 0;

            foreach (var kv in bases)
            {
                if (kv.Value.Count == 0) continue;
                P16(baseRec, kv.Key); P16(baseRec, layers); P16(baseRec, kv.Value.Count); nBase++;
                foreach (var s in kv.Value)
                {
                    int gid = s.SourceGlyph;
                    if (gid < 0)
                    {
                        byte[] g = Encode(s); string key = Convert.ToBase64String(g);
                        if (!ids.TryGetValue(key, out gid))
                        {
                            gid = numGlyphs + ids.Count; ids[key] = gid;
                            P32(newLoca, (uint)newGlyf.Length);
                            newGlyf.Write(g, 0, g.Length);
                            lsb.Add(S16(g, 2)); tsb.Add(S16(g, 8));
                            int pts = 0; foreach (var c in s.Contours) pts += c.Count;
                            maxPts = Math.Max(maxPts, pts); maxCont = Math.Max(maxCont, s.Contours.Count);
                        }
                    }
                    int ci;
                    if (!colors.TryGetValue(s.Color, out ci)) { ci = oldColors + extra.Count; colors[s.Color] = ci; extra.Add(s.Color); }
                    P16(layerRec, gid); P16(layerRec, ci); layers++;
                }
            }
            if (oldColors + extra.Count >= 0xFFFF) throw new InvalidDataException("Too many colours.");
            P32(newLoca, (uint)newGlyf.Length);
            int total = numGlyphs + ids.Count;

            font.Tables["glyf"] = newGlyf.ToArray();
            font.Tables["loca"] = newLoca.ToArray();
            var head = (byte[])font.Tables["head"].Clone(); W16(head, 50, 1); font.Tables["head"] = head;

            var maxp = (byte[])font.Tables["maxp"].Clone();
            W16(maxp, 4, total);
            if (maxp.Length >= 32) { W16(maxp, 6, Math.Max(U16(maxp, 6), maxPts)); W16(maxp, 8, Math.Max(U16(maxp, 8), maxCont)); }
            font.Tables["maxp"] = maxp;

            font.Tables["hmtx"] = AppendBearings(font.Tables["hmtx"], lsb);
            if (font.HasTable("vmtx") && font.HasTable("vhea")) font.Tables["vmtx"] = AppendBearings(font.Tables["vmtx"], tsb);

            // Palette: the old colours keep their numbers, the new ones follow. One palette only.
            var pal = new MemoryStream();
            int from = (int)U32(cpal, 8) + 4 * U16(cpal, 12);
            P16(pal, 0); P16(pal, oldColors + extra.Count); P16(pal, 1); P16(pal, oldColors + extra.Count); P32(pal, 14); P16(pal, 0);
            pal.Write(cpal, from, 4 * oldColors);
            foreach (uint c in extra)
            {
                pal.WriteByte((byte)(c >> 8)); pal.WriteByte((byte)(c >> 16)); pal.WriteByte((byte)(c >> 24)); pal.WriteByte((byte)c);
            }
            font.Tables["CPAL"] = pal.ToArray();

            // COLR: the COLRv1 part doesn't move; the COLRv0 records go at the end.
            var nc = new MemoryStream(); nc.Write(colr, 0, colr.Length);
            while (nc.Length % 4 != 0) nc.WriteByte(0);
            int b0 = (int)nc.Length; baseRec.WriteTo(nc);
            int l0 = (int)nc.Length; layerRec.WriteTo(nc);
            var res = nc.ToArray();
            W16(res, 2, nBase); W32(res, 4, (uint)b0); W32(res, 8, (uint)l0); W16(res, 12, layers);
            font.Tables["COLR"] = res;
            log(string.Format("Added flat versions of {0} emoji: {1} layers, {2} new glyphs ({3} in total), {4} new colours", nBase, layers, ids.Count, total, extra.Count));
        }

        // New glyphs go after the last full metric, so they share its advance and only need a bearing.
        static byte[] AppendBearings(byte[] t, List<int> b)
        {
            var m = new MemoryStream(); m.Write(t, 0, t.Length);
            foreach (int v in b) P16(m, v);
            return m.ToArray();
        }

        // ------------------------------------------------------------- bytes --

        double F2(int o) { return S16(colr, o) / 16384.0; }
        double Fix(int o) { return unchecked((int)U32(colr, o)) / 65536.0; }
        static int U16(byte[] b, int o) { return (b[o] << 8) | b[o + 1]; }
        static int S16(byte[] b, int o) { return unchecked((short)((b[o] << 8) | b[o + 1])); }
        static int U24(byte[] b, int o) { return (b[o] << 16) | (b[o + 1] << 8) | b[o + 2]; }
        static uint U32(byte[] b, int o) { return ((uint)b[o] << 24) | ((uint)b[o + 1] << 16) | ((uint)b[o + 2] << 8) | b[o + 3]; }
        static void W16(byte[] b, int o, int v) { b[o] = (byte)(v >> 8); b[o + 1] = (byte)v; }
        static void W32(byte[] b, int o, uint v) { b[o] = (byte)(v >> 24); b[o + 1] = (byte)(v >> 16); b[o + 2] = (byte)(v >> 8); b[o + 3] = (byte)v; }
        static void P16(Stream s, int v) { s.WriteByte((byte)(v >> 8)); s.WriteByte((byte)v); }
        static void P32(Stream s, uint v) { P16(s, (int)(v >> 16)); P16(s, (int)(v & 0xFFFF)); }
    }
}
