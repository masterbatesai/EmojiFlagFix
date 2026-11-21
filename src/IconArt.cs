// Draws the Emoji Flag Fix logo (a white waving flag with a smiley on a
// blue-violet tile) and writes it as a multi-size .ico plus a 256px .png.
// Used only by build.ps1.

using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;

public static class IconArt
{
    static RectangleF R(float x, float y, float w, float h, float u) { return new RectangleF(x * u, y * u, w * u, h * u); }

    static GraphicsPath RoundRect(RectangleF r, float rad)
    {
        var p = new GraphicsPath();
        float d = rad * 2;
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    static GraphicsPath FlagPath(float u, float dx, float dy)
    {
        var p = new GraphicsPath();
        Func<float, float, PointF> P = (x, y) => new PointF((x + dx) * u, (y + dy) * u);
        p.AddLine(P(82, 66), P(82, 66));
        p.AddBezier(P(82, 66), P(122, 44), P(160, 88), P(206, 62));
        p.AddLine(P(206, 62), P(206, 146));
        p.AddBezier(P(206, 146), P(160, 172), P(122, 128), P(82, 150));
        p.CloseFigure();
        return p;
    }

    public static Bitmap Draw(int size)
    {
        var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        float u = size / 256f;
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.Clear(Color.Transparent);

            // Tile
            var tile = R(8, 8, 240, 240, u);
            using (var path = RoundRect(tile, 56 * u))
            using (var bg = new LinearGradientBrush(tile, Color.FromArgb(0x3B, 0x82, 0xF6), Color.FromArgb(0x8B, 0x5C, 0xF6), 45f))
            {
                g.FillPath(bg, path);
                // soft top highlight
                var hi = R(8, 8, 240, 120, u);
                using (var hb = new LinearGradientBrush(hi, Color.FromArgb(60, 255, 255, 255), Color.FromArgb(0, 255, 255, 255), 90f))
                {
                    g.SetClip(path);
                    g.FillRectangle(hb, hi);
                    g.ResetClip();
                }
            }

            // Flag shadow
            using (var sp = FlagPath(u, 5, 8))
            using (var sb = new SolidBrush(Color.FromArgb(55, 20, 10, 60)))
                g.FillPath(sb, sp);

            // Flag cloth with wave shading
            using (var fp = FlagPath(u, 0, 0))
            {
                var fr = R(82, 40, 124, 140, u);
                using (var fb = new LinearGradientBrush(fr, Color.White, Color.White, 0f))
                {
                    var blend = new ColorBlend(5);
                    blend.Colors = new[] { Color.FromArgb(0xFF, 0xFF, 0xFF), Color.FromArgb(0xE4, 0xE7, 0xF2),
                                           Color.FromArgb(0xFF, 0xFF, 0xFF), Color.FromArgb(0xE4, 0xE7, 0xF2),
                                           Color.FromArgb(0xF7, 0xF8, 0xFC) };
                    blend.Positions = new[] { 0f, 0.3f, 0.55f, 0.82f, 1f };
                    fb.InterpolationColors = blend;
                    g.FillPath(fb, fp);
                }

                // Smiley on the flag
                float cx = 144, cy = 104, rad = 27;
                var face = R(cx - rad, cy - rad, rad * 2, rad * 2, u);
                using (var yb = new LinearGradientBrush(face, Color.FromArgb(0xFD, 0xE0, 0x47), Color.FromArgb(0xF5, 0x9E, 0x0B), 90f))
                    g.FillEllipse(yb, face);
                using (var dark = new SolidBrush(Color.FromArgb(0x5B, 0x34, 0x12)))
                {
                    g.FillEllipse(dark, R(cx - 12, cy - 11, 7, 10, u));
                    g.FillEllipse(dark, R(cx + 5, cy - 11, 7, 10, u));
                }
                if (size >= 24)
                {
                    using (var pen = new Pen(Color.FromArgb(0x5B, 0x34, 0x12), Math.Max(1f, 4.5f * u)))
                    {
                        pen.StartCap = LineCap.Round; pen.EndCap = LineCap.Round;
                        g.DrawArc(pen, R(cx - 14, cy - 10, 28, 24, u), 25, 130);
                    }
                }
            }

            // Pole + knob
            float poleW = size <= 24 ? 16 : 11;
            using (var pole = RoundRect(R(72, 56, poleW, 160, u), poleW / 2 * u))
            using (var pb = new SolidBrush(Color.White))
                g.FillPath(pb, pole);
            using (var kb = new SolidBrush(Color.FromArgb(0xFD, 0xE0, 0x47)))
                g.FillEllipse(kb, R(72 + poleW / 2 - 10, 40, 20, 20, u));
        }
        return bmp;
    }

    static byte[] Png(Bitmap b)
    {
        using (var ms = new MemoryStream()) { b.Save(ms, ImageFormat.Png); return ms.ToArray(); }
    }

    // Classic DIB icon image (BITMAPINFOHEADER + BGRA bottom-up + AND mask).
    static byte[] Dib(Bitmap b)
    {
        int s = b.Width;
        using (var ms = new MemoryStream())
        using (var w = new BinaryWriter(ms))
        {
            w.Write(40); w.Write(s); w.Write(s * 2); w.Write((short)1); w.Write((short)32);
            w.Write(0); w.Write(0); w.Write(0); w.Write(0); w.Write(0); w.Write(0);
            for (int y = s - 1; y >= 0; y--)
                for (int x = 0; x < s; x++)
                {
                    Color c = b.GetPixel(x, y);
                    w.Write(c.B); w.Write(c.G); w.Write(c.R); w.Write(c.A);
                }
            int maskRow = ((s + 31) / 32) * 4;
            w.Write(new byte[maskRow * s]); // alpha channel is used instead
            return ms.ToArray();
        }
    }

    public static void WriteIco(string path, int[] sizes)
    {
        var images = new byte[sizes.Length][];
        for (int i = 0; i < sizes.Length; i++)
            using (var bmp = Draw(sizes[i]))
                images[i] = sizes[i] >= 256 ? Png(bmp) : Dib(bmp);

        using (var fs = File.Create(path))
        using (var w = new BinaryWriter(fs))
        {
            w.Write((short)0); w.Write((short)1); w.Write((short)sizes.Length);
            int offset = 6 + 16 * sizes.Length;
            for (int i = 0; i < sizes.Length; i++)
            {
                w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
                w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
                w.Write((byte)0); w.Write((byte)0);
                w.Write((short)1); w.Write((short)32);
                w.Write(images[i].Length); w.Write(offset);
                offset += images[i].Length;
            }
            foreach (var img in images) w.Write(img);
        }
    }

    public static void WritePng(string path, int size)
    {
        using (var bmp = Draw(size)) bmp.Save(path, ImageFormat.Png);
    }
}
