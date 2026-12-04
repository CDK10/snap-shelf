using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace SnapShelf;

/// <summary>
/// Joins frames of the same screen area, taken while the user scrolls down, into one tall image.
/// Each new frame is matched against the previous one by per-row hashes to find how far it scrolled.
/// Rows that never move at the top / bottom (sticky header, footer, toolbars) appear only once.
/// </summary>
sealed class ScrollStitcher : IDisposable
{
    public const int MaxHeight = 30_000;
    public enum Step { Same, Moved, Lost, Full }

    readonly int w, h, skipRight;
    readonly Bitmap first;                 // first frame: header + its content
    readonly List<Bitmap> strips = new();  // new rows that scrolled in, in order
    Bitmap prev;                           // last matched frame (also supplies the footer)
    ulong[] prevHash;
    bool[] prevEdge;
    int top = -1, bottom = -1;             // fixed header / footer rows, locked at the first scroll

    public int Height { get; private set; }
    public int Frames => strips.Count + 1;

    /// <param name="skipRight">Columns at the right edge ignored when matching (the scrollbar thumb moves).</param>
    public ScrollStitcher(Bitmap firstFrame, int skipRight)
    {
        w = firstFrame.Width;
        h = firstFrame.Height;
        this.skipRight = Math.Clamp(skipRight, 0, w / 4);
        first = Clone(firstFrame, new Rectangle(0, 0, w, h));
        prev = Clone(firstFrame, new Rectangle(0, 0, w, h));
        (prevHash, prevEdge) = Rows(prev);
        Height = h;
    }

    /// <summary>Feed the next frame (same size as the first). Takes ownership of <paramref name="cur"/>.</summary>
    public Step Add(Bitmap cur)
    {
        if (cur.Width != w || cur.Height != h) { cur.Dispose(); return Step.Lost; }
        var (hash, edge) = Rows(cur);
        if (hash.AsSpan().SequenceEqual(prevHash)) { cur.Dispose(); return Step.Same; }

        int t = top, b = bottom;
        if (t < 0)
        {
            t = 0;
            while (t < h && hash[t] == prevHash[t]) t++;
            b = 0;
            while (b < h - t && hash[h - 1 - b] == prevHash[h - 1 - b]) b++;
            t = Math.Min(t, h / 3);
            b = Math.Min(b, h / 3);
        }
        int m = h - t - b;   // rows that scroll
        if (m < 12) { cur.Dispose(); return Step.Lost; }

        int dy = BestShift(hash, edge, t, m);
        if (dy < 0) { cur.Dispose(); return Step.Lost; }
        if (dy == 0) { cur.Dispose(); return Step.Same; }   // something changed in place (hover, caret) — not a scroll

        top = t; bottom = b;
        strips.Add(Clone(cur, new Rectangle(0, h - b - dy, w, dy)));
        Height += dy;
        prev.Dispose();
        prev = cur;
        prevHash = hash;
        prevEdge = edge;
        return Height >= MaxHeight ? Step.Full : Step.Moved;
    }

    /// <summary>
    /// How many rows the content moved up between prev and cur (0 = not at all), or -1 when no shift fits
    /// (scrolled further than one frame, or scrolled up).
    /// </summary>
    int BestShift(ulong[] cur, bool[] curEdge, int t, int m)
    {
        // Only rows with content count (a row that differs from the one above it). Blank margins and
        // repeated rows match at any shift, so they would make a wrong shift look good.
        var edges = new int[m + 1];   // edges[i] = content rows among cur[t .. t+i)
        for (int i = 0; i < m; i++) edges[i + 1] = edges[i] + (curEdge[t + i] ? 1 : 0);

        int minOverlap = Math.Max(8, m / 6);
        int best = -1;
        double bestScore = 0.75;   // at least 75 % of the overlapping content rows must be identical
        for (int dy = 0; dy <= m - minOverlap; dy++)
        {
            int n = m - dy, total = edges[n];
            if (total < 8) continue;   // too little content in the overlap to tell
            int need = (int)Math.Ceiling(bestScore * total), match = 0;
            for (int i = 0; i < n; i++)
            {
                if (!curEdge[t + i]) continue;
                if (prevHash[t + dy + i] == cur[t + i]) match++;
                else if (match + (edges[n] - edges[i + 1]) < need) break;   // can't beat the best any more
            }
            double score = (double)match / total;
            if (score > bestScore + 1e-9) { bestScore = score; best = dy; }
        }
        return best;
    }

    /// <summary>The stitched image: header + first frame's content + every scrolled-in strip + footer.</summary>
    public Bitmap Compose()
    {
        int b = Math.Max(0, bottom);
        var res = new Bitmap(w, Height, PixelFormat.Format24bppRgb);
        using var g = Graphics.FromImage(res);
        int y = 0;
        int head = strips.Count == 0 ? h : h - b;
        g.DrawImage(first, new Rectangle(0, 0, w, head), new Rectangle(0, 0, w, head), GraphicsUnit.Pixel);
        y += head;
        foreach (var s in strips)
        {
            g.DrawImage(s, new Rectangle(0, y, w, s.Height), new Rectangle(0, 0, w, s.Height), GraphicsUnit.Pixel);
            y += s.Height;
        }
        if (strips.Count > 0 && b > 0)
            g.DrawImage(prev, new Rectangle(0, y, w, b), new Rectangle(0, h - b, w, b), GraphicsUnit.Pixel);
        return res;
    }

    static Bitmap Clone(Bitmap src, Rectangle r)
    {
        var b = new Bitmap(r.Width, r.Height, PixelFormat.Format24bppRgb);
        using var g = Graphics.FromImage(b);
        g.DrawImage(src, new Rectangle(0, 0, r.Width, r.Height), r, GraphicsUnit.Pixel);
        return b;
    }

    /// <summary>Per-row hash (ignoring the right-edge columns) and whether the row differs from the one above.</summary>
    (ulong[] Hash, bool[] Edge) Rows(Bitmap bmp)
    {
        var d = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
        try
        {
            var hash = new ulong[h];
            var edge = new bool[h];
            var row = new int[w];
            int cw = Math.Max(1, w - skipRight);
            for (int y = 0; y < h; y++)
            {
                Marshal.Copy(d.Scan0 + y * d.Stride, row, 0, w);
                ulong x = 14695981039346656037UL;
                for (int i = 0; i < cw; i++) x = (x ^ (uint)(row[i] & 0xFFFFFF)) * 1099511628211UL;
                hash[y] = x;
                edge[y] = y == 0 || x != hash[y - 1];
            }
            return (hash, edge);
        }
        finally { bmp.UnlockBits(d); }
    }

    public void Dispose()
    {
        first.Dispose();
        prev.Dispose();
        foreach (var s in strips) s.Dispose();
        strips.Clear();
    }
}
