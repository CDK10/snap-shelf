using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace SnapShelf;

/// <summary>
/// Saves captures at 2×. A screen capture has exactly as many pixels as the screen had, so text turns soft as soon as
/// another app enlarges or recompresses it. Enlarging it ourselves (colour fringes off, bicubic, sharpen) keeps the
/// edges clean. It adds no real detail. 2× files are tagged with their own dpi, which is how the rest of the app
/// recognises them.
/// </summary>
static class Upscale
{
    /// <summary>Half the size on paper / in Word, like the original. Not 192: ordinary captures get that on a 200 % screen.</summary>
    public const float Dpi = 191f;
    const long MaxSourcePixels = 10_000_000;   // a 4K screen is 8.3 MP; longer scrolling captures stay at 1×
    const int MaxSourceSide = 16_000;
    const int Amount = 200;                    // sharpening strength, %

    public static bool Fits(Size s) =>
        (long)s.Width * s.Height <= MaxSourcePixels && Math.Max(s.Width, s.Height) <= MaxSourceSide;

    /// <summary>2 for an image we saved at 2×, otherwise 1.</summary>
    public static int ScaleOf(Image img) => Math.Abs(img.HorizontalResolution - Dpi) < 0.5f ? 2 : 1;

    public static Bitmap Twice(Bitmap capture)
    {
        int w = capture.Width, h = capture.Height;
        using var src = capture.Clone(new Rectangle(0, 0, w, h), PixelFormat.Format24bppRgb);
        var px = Read(src, out int stride);
        px = Defringe(Defringe(px, w, h, stride), w, h, stride);   // the second pass settles thin strokes
        Write(src, px, stride);

        var big = new Bitmap(w * 2, h * 2, PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(big))
        using (var ia = new ImageAttributes())
        {
            ia.SetWrapMode(WrapMode.TileFlipXY);   // no pale line along the edges
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.DrawImage(src, new Rectangle(0, 0, big.Width, big.Height), 0, 0, w, h, GraphicsUnit.Pixel, ia);
        }
        var soft = Read(big, out int bigStride);
        Write(big, Sharpen(soft, bigStride, px, stride, w, h), bigStride);
        big.SetResolution(Dpi, Dpi);
        return big;
    }

    static byte[] Read(Bitmap b, out int stride)
    {
        var d = b.LockBits(new Rectangle(0, 0, b.Width, b.Height), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
        try
        {
            stride = d.Stride;
            var p = new byte[stride * b.Height];
            Marshal.Copy(d.Scan0, p, 0, p.Length);
            return p;
        }
        finally { b.UnlockBits(d); }
    }

    static void Write(Bitmap b, byte[] p, int stride)
    {
        var d = b.LockBits(new Rectangle(0, 0, b.Width, b.Height), ImageLockMode.WriteOnly, PixelFormat.Format24bppRgb);
        try { for (int y = 0; y < b.Height; y++) Marshal.Copy(p, y * stride, d.Scan0 + y * d.Stride, b.Width * 3); }
        finally { b.UnlockBits(d); }
    }

    static int Luma(byte[] p, int i) => (p[i + 2] * 299 + p[i + 1] * 587 + p[i] * 114) / 1000;

    /// <summary>
    /// ClearType draws text with red / blue edges that only look right at the screen's own size; enlarged they show as
    /// colour noise. A normal soft edge is a mix of the colours on its two sides, so give text edges that colour
    /// (brightness stays, nothing gets softer). Coloured lines, buttons and icons already fit the rule or are skipped.
    /// </summary>
    static byte[] Defringe(byte[] p, int w, int h, int stride)
    {
        var q = (byte[])p.Clone();
        Parallel.For(0, h, y =>
        {
            for (int x = 2; x < w - 2; x++)
            {
                int i = y * stride + x * 3;
                int red = p[i + 2] - p[i + 1], blue = p[i] - p[i + 1];
                int l = i - 3, r = i + 3;
                if (p[l] == p[i] && p[l + 1] == p[i + 1] && p[l + 2] == p[i + 2] &&
                    p[r] == p[i] && p[r + 1] == p[i + 1] && p[r + 2] == p[i + 2]) continue;   // flat area

                int luma = Luma(p, i), best = int.MaxValue, newRed = red, newBlue = blue;
                // Edge: brightness lies between the two sides. Take the pair of sides (1 or 2 px away) closest in colour.
                for (int a = 1; a <= 2; a++)
                    for (int b = 1; b <= 2; b++)
                    {
                        l = i - a * 3; r = i + b * 3;
                        int yl = Luma(p, l), yr = Luma(p, r);
                        if (Math.Abs(yr - yl) < 12 || (luma - yl) * (yr - luma) <= 0) continue;
                        int rl = p[l + 2] - p[l + 1], rr = p[r + 2] - p[r + 1], bl = p[l] - p[l + 1], br = p[r] - p[r + 1];
                        int diff = Math.Abs(rl - rr) + Math.Abs(bl - br);
                        if (diff >= best) continue;
                        best = diff;
                        newRed = rl + (rr - rl) * (luma - yl) / (yr - yl);
                        newBlue = bl + (br - bl) * (luma - yl) / (yr - yl);
                    }
                // Thin stroke: no brighter / darker side to mix, but the colour swings both ways around it.
                if (best == int.MaxValue)
                {
                    newRed = Settle(p, i, 2);
                    newBlue = Settle(p, i, 0);
                }
                if (newRed == red && newBlue == blue) continue;
                int g = (luma * 1000 - newRed * 299 - newBlue * 114) / 1000;
                q[i] = (byte)Math.Clamp(g + newBlue, 0, 255);
                q[i + 1] = (byte)Math.Clamp(g, 0, 255);
                q[i + 2] = (byte)Math.Clamp(g + newRed, 0, 255);
            }
        });
        return q;
    }

    /// <summary>Colour difference (red or blue minus green) at i, averaged if its neighbours lie on both sides of the local colour.</summary>
    static int Settle(byte[] p, int i, int channel)
    {
        const int swing = 8;
        int C(int k) => p[i + k * 3 + channel] - p[i + k * 3 + 1];
        int a = C(-2), b = C(-1), m = C(0), d = C(1), e = C(2);
        int lo = Math.Min(Math.Min(Math.Min(a, b), Math.Min(d, e)), m), hi = Math.Max(Math.Max(Math.Max(a, b), Math.Max(d, e)), m);
        if (Math.Abs(a - e) > swing * 3) return m;   // different colours left and right: the side of a button, not a stroke
        int side = (a + e) / 2;   // the colour beside the stroke
        return hi - side > swing && side - lo > swing ? (a + 2 * b + 2 * m + 2 * d + e) / 8 : m;
    }

    /// <summary>Unsharp mask, limited to the range of the original pixels around each point so nothing gets a light or dark halo.</summary>
    static byte[] Sharpen(byte[] p, int st, byte[] src, int srcStride, int w, int h)
    {
        var q = new byte[p.Length];
        int bw = w * 2, bh = h * 2;
        Parallel.For(0, bh, y =>
        {
            int up = y > 0 ? -st : 0, dn = y < bh - 1 ? st : 0;
            int s0 = Math.Max(0, (y - 1) >> 1) * srcStride, s1 = Math.Min(h - 1, (y + 1) >> 1) * srcStride;
            for (int x = 0; x < bw; x++)
            {
                int le = x > 0 ? -3 : 0, ri = x < bw - 1 ? 3 : 0;
                int x0 = Math.Max(0, (x - 1) >> 1) * 3, x1 = Math.Min(w - 1, (x + 1) >> 1) * 3;
                for (int c = 0; c < 3; c++)
                {
                    int i = y * st + x * 3 + c;
                    int a = src[s0 + x0 + c], b = src[s0 + x1 + c], d = src[s1 + x0 + c], e = src[s1 + x1 + c];
                    if (a == b && a == d && a == e) { q[i] = (byte)a; continue; }
                    int v = p[i];
                    int blur = v * 4 + 2 * (p[i + up] + p[i + dn] + p[i + le] + p[i + ri])
                             + p[i + up + le] + p[i + up + ri] + p[i + dn + le] + p[i + dn + ri];   // × 16
                    v += (v * 16 - blur) * Amount / 1600;
                    q[i] = (byte)Math.Clamp(v, Math.Min(Math.Min(a, b), Math.Min(d, e)), Math.Max(Math.Max(a, b), Math.Max(d, e)));
                }
            }
        });
        return q;
    }
}
