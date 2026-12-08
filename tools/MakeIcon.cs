// Builds the vPhoto icon from res\icon-source.png (rounded blue tile on a white background):
// keys the white background out (soft edge), crops to the tile with a small margin and writes
// res\vPhoto.ico (PNG frames) and res\icon.png (256 px).
// Build + run: tools\make-icon.bat
using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

static class MakeIcon
{
    [STAThread]
    static void Main(string[] a)
    {
        string res = a[0];
        BitmapSource src = Cutout(Path.Combine(res, "icon-source.png"));
        int[] sizes = { 16, 20, 24, 32, 40, 48, 64, 256 };
        List<byte[]> frames = new List<byte[]>();
        foreach (int s in sizes) frames.Add(s >= 256 ? Png(Scale(src, s)) : Dib(Scale(src, s)));
        File.WriteAllBytes(Path.Combine(res, "icon.png"), frames[frames.Count - 1]);
        using (BinaryWriter w = new BinaryWriter(File.Create(Path.Combine(res, "vPhoto.ico"))))
        {
            w.Write((short)0); w.Write((short)1); w.Write((short)sizes.Length);
            int off = 6 + 16 * sizes.Length;
            for (int i = 0; i < sizes.Length; i++)
            {
                w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i])); w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
                w.Write((byte)0); w.Write((byte)0); w.Write((short)1); w.Write((short)32);
                w.Write(frames[i].Length); w.Write(off);
                off += frames[i].Length;
            }
            foreach (byte[] f in frames) w.Write(f);
        }
    }

    // White background -> transparent. The background is flood-filled from the border over near-white
    // pixels; pixels in it (and a 3 px band around it) get alpha from how far they are from white.
    static BitmapSource Cutout(string path)
    {
        BitmapSource b = new FormatConvertedBitmap(BitmapFrame.Create(new Uri(Path.GetFullPath(path))), PixelFormats.Bgra32, null, 0);
        int w = b.PixelWidth, h = b.PixelHeight;
        byte[] p = new byte[w * h * 4];
        b.CopyPixels(p, w * 4, 0);
        bool[] bg = new bool[w * h];
        Stack<int> st = new Stack<int>();
        for (int x = 0; x < w; x++) { st.Push(x); st.Push((h - 1) * w + x); }
        for (int y = 0; y < h; y++) { st.Push(y * w); st.Push(y * w + w - 1); }
        while (st.Count > 0)
        {
            int i = st.Pop();
            if (bg[i] || p[i * 4 + 2] < 200) continue;   // red channel: white 255, blue tile ~50
            bg[i] = true;
            int x = i % w, y = i / w;
            if (x > 0) st.Push(i - 1); if (x < w - 1) st.Push(i + 1);
            if (y > 0) st.Push(i - w); if (y < h - 1) st.Push(i + w);
        }
        const int band = 3;
        int x0 = w, y0 = h, x1 = -1, y1 = -1;
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int i = y * w + x;
                bool near = false;
                for (int dy = -band; dy <= band && !near; dy++)
                    for (int dx = -band; dx <= band && !near; dx++)
                    {
                        int xx = x + dx, yy = y + dy;
                        if (xx >= 0 && yy >= 0 && xx < w && yy < h && bg[yy * w + xx]) near = true;
                    }
                int o = i * 4;
                if (near)
                {
                    // unmix: pixel = al * tile + (1 - al) * white; the tile's darkest channel is near 40-60
                    int m = Math.Min(p[o], Math.Min(p[o + 1], p[o + 2]));
                    double al = Math.Max(0, Math.Min(1, (255 - m) / (255.0 - 50)));
                    if (al < 0.02) { p[o] = p[o + 1] = p[o + 2] = p[o + 3] = 0; continue; }
                    for (int c = 0; c < 3; c++)
                        p[o + c] = (byte)Math.Max(0, Math.Min(255, Math.Round((p[o + c] - (1 - al) * 255) / al)));
                    p[o + 3] = (byte)Math.Round(al * 255);
                }
                if (p[o + 3] > 8) { if (x < x0) x0 = x; if (x > x1) x1 = x; if (y < y0) y0 = y; if (y > y1) y1 = y; }
            }
        // square crop around the tile with ~4.5% margin on each side
        int side = Math.Max(x1 - x0 + 1, y1 - y0 + 1);
        int full = (int)Math.Round(side / 0.91);
        int cx = (x0 + x1 + 1) / 2, cy = (y0 + y1 + 1) / 2;
        byte[] q = new byte[full * full * 4];
        for (int y = 0; y < full; y++)
            for (int x = 0; x < full; x++)
            {
                int sx = cx - full / 2 + x, sy = cy - full / 2 + y;
                if (sx < 0 || sy < 0 || sx >= w || sy >= h) continue;
                Array.Copy(p, (sy * w + sx) * 4, q, (y * full + x) * 4, 4);
            }
        return BitmapSource.Create(full, full, 96, 96, PixelFormats.Bgra32, null, q, full * 4);
    }

    // Area-average downscale (premultiplied), exact for any ratio.
    static BitmapSource Scale(BitmapSource s, int n)
    {
        int w = s.PixelWidth;
        byte[] p = new byte[w * w * 4];
        s.CopyPixels(p, w * 4, 0);
        byte[] q = new byte[n * n * 4];
        double r = (double)w / n;
        for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
            {
                double sx0 = x * r, sx1 = sx0 + r, sy0 = y * r, sy1 = sy0 + r;
                double B = 0, G = 0, R = 0, A = 0, W = 0;
                for (int yy = (int)sy0; yy < Math.Min(w, (int)Math.Ceiling(sy1)); yy++)
                {
                    double fy = Math.Min(sy1, yy + 1) - Math.Max(sy0, yy);
                    for (int xx = (int)sx0; xx < Math.Min(w, (int)Math.Ceiling(sx1)); xx++)
                    {
                        double f = fy * (Math.Min(sx1, xx + 1) - Math.Max(sx0, xx));
                        int o = (yy * w + xx) * 4;
                        double al = p[o + 3] / 255.0 * f;
                        B += p[o] * al; G += p[o + 1] * al; R += p[o + 2] * al; A += al; W += f;
                    }
                }
                int d = (y * n + x) * 4;
                if (A > 0) { q[d] = (byte)Math.Round(B / A); q[d + 1] = (byte)Math.Round(G / A); q[d + 2] = (byte)Math.Round(R / A); }
                q[d + 3] = (byte)Math.Round(255 * A / W);
            }
        return BitmapSource.Create(n, n, 96, 96, PixelFormats.Bgra32, null, q, n * 4);
    }

    // 32-bit BMP icon frame (small sizes: .NET Icon decodes PNG frames as noise).
    static byte[] Dib(BitmapSource b)
    {
        int n = b.PixelWidth;
        byte[] px = new byte[n * n * 4];
        b.CopyPixels(px, n * 4, 0);
        int maskRow = ((n + 31) / 32) * 4;
        using (MemoryStream ms = new MemoryStream())
        using (BinaryWriter w = new BinaryWriter(ms))
        {
            w.Write(40); w.Write(n); w.Write(n * 2); w.Write((short)1); w.Write((short)32);
            w.Write(0); w.Write(n * n * 4 + maskRow * n); w.Write(0); w.Write(0); w.Write(0); w.Write(0);
            for (int y = n - 1; y >= 0; y--) w.Write(px, y * n * 4, n * 4);
            w.Write(new byte[maskRow * n]);
            w.Flush();
            return ms.ToArray();
        }
    }

    static byte[] Png(BitmapSource b)
    {
        PngBitmapEncoder e = new PngBitmapEncoder();
        e.Frames.Add(BitmapFrame.Create(b));
        using (MemoryStream ms = new MemoryStream()) { e.Save(ms); return ms.ToArray(); }
    }
}
