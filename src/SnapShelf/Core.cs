using System.Collections.Specialized;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

namespace SnapShelf;

/// <summary>User settings, stored next to the captures as settings.json.</summary>
sealed class Settings
{
    public bool WatchClipboard { get; set; } = true;   // also keep images copied by Win+Shift+S etc.
    public bool CopyOnCapture { get; set; } = true;    // our own captures go straight to the clipboard
    public bool EditAfterCapture { get; set; }         // open the mark-up editor right after Ctrl+Shift+S
    public bool Save2x { get; set; } = true;           // our own captures are saved enlarged 2× (Upscale)
    public bool RightSide { get; set; }
    public int? PosX { get; set; }                     // custom shelf position (top-left), null = docked at the edge
    public int? PosY { get; set; }
    public string OcrEngine { get; set; } = "auto";    // auto (Tesseract Thai+English if installed) | tesseract | windows
    public int[] LastRegion { get; set; }              // x, y, w, h of the last Ctrl+Shift+S area (screen px)
    public bool Collapsed { get; set; }
    public bool ShelfHidden { get; set; }
    public int KeepDays { get; set; } = 30;            // 0 = keep forever
    public int ShelfCount { get; set; } = 5;
    public Dictionary<string, string> Hotkeys { get; set; }   // action → "Ctrl+Shift+S", "" = off; missing = default (HotkeyMap)

    static string FilePath => Path.Combine(Store.AppDir, "settings.json");
    public static bool Exists => File.Exists(FilePath);

    public static Settings Load()
    {
        try { return JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new Settings(); }
        catch { return new Settings(); }
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Store.AppDir);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }
}

/// <summary>Portable layout: everything lives next to SnapShelf.exe —
/// settings.json + error.log beside the exe, captures in captures\yyyy-MM-dd\snap_yyyyMMdd_HHmmss_fff.png.
/// Falls back to %LOCALAPPDATA%\SnapShelf if the exe folder is read-only (e.g. Program Files).
/// (Not Pictures on purpose: it is often OneDrive-synced, and these are temporary captures.)</summary>
static class Store
{
    public static readonly string AppDir = PickAppDir();
    public static readonly string Root = Path.Combine(AppDir, "captures");

    static string PickAppDir()
    {
        var dir = AppContext.BaseDirectory.TrimEnd('\\');
        try
        {
            var probe = Path.Combine(dir, ".write-test");
            File.WriteAllText(probe, "");
            File.Delete(probe);
            return dir;
        }
        catch
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SnapShelf");
        }
    }

    public static event Action Changed;
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    // Captures are named Capture_01.png, Capture_02.png … numbered per day folder (captures\yyyy-MM-dd\).
    static readonly System.Text.RegularExpressions.Regex NameRx =
        new(@"^Capture_(\d+)\.png$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    static int Num(string path)
    {
        var m = NameRx.Match(Path.GetFileName(path));
        return m.Success && int.TryParse(m.Groups[1].Value, NumberStyles.None, Inv, out var n) ? n : -1;
    }

    static bool IsCapture(string path)
    {
        var name = Path.GetFileName(path);
        return NameRx.IsMatch(name) || name.StartsWith("snap_", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Newest first: newest day folder, then highest number.</summary>
    public static List<string> All()
    {
        if (!Directory.Exists(Root)) return new List<string>();
        return Directory.EnumerateFiles(Root, "*.png", SearchOption.AllDirectories)
            .Where(IsCapture)
            .OrderByDescending(p => Path.GetFileName(Path.GetDirectoryName(p)), StringComparer.Ordinal)
            .ThenByDescending(Num)
            .ThenByDescending(File.GetLastWriteTimeUtc)
            .ToList();
    }

    static string NextPath(string dir)
    {
        int n = Directory.EnumerateFiles(dir, "Capture_*.png").Select(Num).DefaultIfEmpty(0).Max() + 1;
        string path;
        while (File.Exists(path = Path.Combine(dir, $"Capture_{n:00}.png"))) n++;
        return path;
    }

    static readonly object saveLock = new();

    public static string Save(Image img)
    {
        var dir = Path.Combine(Root, DateTime.Now.ToString("yyyy-MM-dd", Inv));
        Directory.CreateDirectory(dir);
        string path;
        lock (saveLock)   // captures are saved from a worker thread, editor / combined images from the UI thread
        {
            path = NextPath(dir);
            img.Save(path, ImageFormat.Png);
        }
        Changed?.Invoke();
        return path;
    }

    /// <summary>Replace an existing capture's pixels (editor auto-save).</summary>
    public static void Overwrite(string path, Image img)
    {
        var tmp = path + ".tmp";
        img.Save(tmp, ImageFormat.Png);
        File.Move(tmp, path, true);
        Thumbs.Forget(path);
        Changed?.Invoke();
    }

    public static DateTime TimeOf(string path)
    {
        var name = Path.GetFileNameWithoutExtension(path);
        if (name.StartsWith("snap_") &&
            DateTime.TryParseExact(name[5..], "yyyyMMdd_HHmmss_fff", Inv, DateTimeStyles.None, out var t))
            return t;
        try { return File.GetLastWriteTime(path); } catch { return DateTime.MinValue; }
    }

    /// <summary>One-time rename of old snap_yyyyMMdd_HHmmss_fff.png files to Capture_NN.png (oldest = lowest number).</summary>
    public static void MigrateNames()
    {
        if (!Directory.Exists(Root)) return;
        foreach (var dir in Directory.EnumerateDirectories(Root))
        {
            var old = Directory.EnumerateFiles(dir, "snap_*.png").OrderBy(p => Path.GetFileName(p), StringComparer.Ordinal).ToList();
            foreach (var p in old)
            {
                try
                {
                    var when = TimeOf(p);
                    var dest = NextPath(dir);
                    File.Move(p, dest);
                    File.SetLastWriteTime(dest, when); // keep the capture time for grouping/sorting
                }
                catch (Exception ex) { Program.Log(ex); }
            }
        }
    }

    public static void Delete(IEnumerable<string> paths)
    {
        foreach (var p in paths.ToList())
        {
            try { File.Delete(p); } catch { }
            Thumbs.Forget(p);
            RemoveDirIfEmpty(Path.GetDirectoryName(p));
        }
        Changed?.Invoke();
    }

    /// <summary>Captures older than keepDays × 24 h (counted from when each was taken). 0 = keep forever.</summary>
    public static List<string> Expired(int keepDays)
    {
        if (keepDays <= 0 || !Directory.Exists(Root)) return new List<string>();
        var cutoff = DateTime.Now.AddDays(-keepDays);
        return All().Where(p => TimeOf(p) < cutoff).ToList();
    }

    /// <summary>Auto-delete: permanently removes expired captures. Returns how many went.</summary>
    public static int Cleanup(int keepDays)
    {
        var old = Expired(keepDays);
        int n = 0;
        foreach (var p in old)
        {
            try { File.Delete(p); n++; } catch { }
            Thumbs.Forget(p);
            RemoveDirIfEmpty(Path.GetDirectoryName(p));
        }
        if (n > 0) Changed?.Invoke();
        return n;
    }

    static void RemoveDirIfEmpty(string dir)
    {
        try
        {
            if (dir != null && !string.Equals(dir.TrimEnd('\\'), Root.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)
                && !Directory.EnumerateFileSystemEntries(dir).Any())
                Directory.Delete(dir);
        }
        catch { }
    }

    public static string Hash(Bitmap b)
    {
        var d = b.LockBits(new Rectangle(0, 0, b.Width, b.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            var bytes = new byte[Math.Abs(d.Stride) * d.Height];
            Marshal.Copy(d.Scan0, bytes, 0, bytes.Length);
            return Convert.ToHexString(SHA1.HashData(bytes));
        }
        finally { b.UnlockBits(d); }
    }
}

/// <summary>Thumbnail creation + a small cache for the shelf.</summary>
static class Thumbs
{
    static readonly Dictionary<string, Bitmap> cache = new(StringComparer.OrdinalIgnoreCase);

    public static Bitmap Get(string path, int w, int h)
    {
        var key = path + "|" + w + "x" + h;
        if (cache.TryGetValue(key, out var b)) return b;
        try { b = Make(path, w, h, false); }
        catch { return null; }
        cache[key] = b;
        return b;
    }

    /// <summary>Drop cached thumbnails for files no longer shown.</summary>
    public static void Keep(IEnumerable<string> paths)
    {
        var keep = new HashSet<string>(paths, StringComparer.OrdinalIgnoreCase);
        foreach (var key in cache.Keys.ToList())
            if (!keep.Contains(key[..key.LastIndexOf('|')])) { cache[key].Dispose(); cache.Remove(key); }
    }

    static readonly Dictionary<string, (Size Dim, long Bytes, int Scale)> info = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Pixel size, file size and 1× / 2× (cached; reads only the image header).</summary>
    public static (Size Dim, long Bytes, int Scale)? Info(string path)
    {
        if (info.TryGetValue(path, out var v)) return v;
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var img = Image.FromStream(fs, false, false);
            v = (img.Size, fs.Length, Upscale.ScaleOf(img));
            info[path] = v;
            return v;
        }
        catch { return null; }
    }

    public static void Forget(string path)
    {
        info.Remove(path);
        ForgetThumbs(path);
    }

    static void ForgetThumbs(string path) =>
        Keep(cache.Keys.Select(k => k[..k.LastIndexOf('|')]).Where(p => !string.Equals(p, path, StringComparison.OrdinalIgnoreCase)).ToList());

    /// <summary>Where a picture of this size sits inside a padded w×h thumbnail.</summary>
    public static Rectangle PaddedRect(Size src, int w, int h)
    {
        double sc = Math.Min(1.0, Math.Min((double)w / src.Width, (double)h / src.Height));
        int tw = Math.Max(1, (int)Math.Round(src.Width * sc)), th = Math.Max(1, (int)Math.Round(src.Height * sc));
        return new Rectangle((w - tw) / 2, (h - th) / 2, tw, th);
    }

    /// <param name="padded">true = exact w×h canvas with the image centred (for ImageList)</param>
    public static Bitmap Make(string path, int w, int h, bool padded)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var src = Image.FromStream(fs, false, false);
        var fit = PaddedRect(src.Size, w, h);
        int tw = fit.Width, th = fit.Height;

        var bmp = padded ? new Bitmap(w, h, PixelFormat.Format32bppArgb) : new Bitmap(tw, th, PixelFormat.Format32bppPArgb);
        using var g = Graphics.FromImage(bmp);
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.CompositingQuality = CompositingQuality.HighQuality;
        var dest = padded ? fit : new Rectangle(0, 0, tw, th);
        using var ia = new ImageAttributes();
        ia.SetWrapMode(WrapMode.TileFlipXY);
        g.DrawImage(src, dest, 0, 0, src.Width, src.Height, GraphicsUnit.Pixel, ia);
        if (padded)
            using (var pen = new Pen(Color.FromArgb(70, 0, 0, 0)))
                g.DrawRectangle(pen, dest.X, dest.Y, dest.Width - 1, dest.Height - 1);
        return bmp;
    }
}

/// <summary>Put several captures into one image (before / after).</summary>
static class Compose
{
    public static Bitmap Combine(IList<string> paths, bool sideBySide)
    {
        var imgs = new List<Bitmap>();
        var scales = new List<int>();
        try
        {
            foreach (var p in paths)
                using (var src = Image.FromStream(new MemoryStream(File.ReadAllBytes(p))))
                {
                    imgs.Add(new Bitmap(src));
                    scales.Add(Upscale.ScaleOf(src));
                }

            // 1× and 2× captures together: bring the 1× ones up, so the same thing has the same size in both
            int scale = scales.Max();
            for (int i = 0; i < imgs.Count; i++)
                if (scales[i] < scale && Upscale.Fits(imgs[i].Size))
                {
                    var small = imgs[i];
                    imgs[i] = Upscale.Twice(small);
                    small.Dispose();
                }

            int pad = 16 * scale, gap = 16 * scale;
            int n = imgs.Count;
            int w = sideBySide ? imgs.Sum(i => i.Width) + gap * (n - 1) + pad * 2 : imgs.Max(i => i.Width) + pad * 2;
            int h = sideBySide ? imgs.Max(i => i.Height) + pad * 2 : imgs.Sum(i => i.Height) + gap * (n - 1) + pad * 2;

            var outB = new Bitmap(w, h, PixelFormat.Format24bppRgb);
            using var g = Graphics.FromImage(outB);
            g.Clear(Color.FromArgb(236, 236, 240));
            using var border = new Pen(Color.FromArgb(190, 190, 198));
            int x = pad, y = pad;
            foreach (var img in imgs)
            {
                // centred across the other axis; drawn at native size (no DPI rescale)
                int dx = sideBySide ? x : pad + (w - pad * 2 - img.Width) / 2;
                int dy = sideBySide ? pad + (h - pad * 2 - img.Height) / 2 : y;
                g.DrawImage(img, dx, dy, img.Width, img.Height);
                g.DrawRectangle(border, dx - 1, dy - 1, img.Width + 1, img.Height + 1);
                if (sideBySide) x += img.Width + gap; else y += img.Height + gap;
            }
            if (scale == 2) outB.SetResolution(Upscale.Dpi, Upscale.Dpi);
            return outB;
        }
        finally { foreach (var i in imgs) i.Dispose(); }
    }
}

/// <summary>Clipboard + drag helpers.</summary>
static class Clip
{
    public static DateTime LastSelf = DateTime.MinValue;

    /// <summary>Copy one capture as an image (paste into chat, Word, Paint…).</summary>
    public static void CopyImage(string path)
    {
        var bytes = File.ReadAllBytes(path);
        var bmp = new Bitmap(Image.FromStream(new MemoryStream(bytes)));
        var data = new DataObject();
        data.SetData(DataFormats.Bitmap, true, bmp);
        data.SetData("PNG", false, new MemoryStream(bytes));
        LastSelf = DateTime.UtcNow;
        Clipboard.SetDataObject(data, true, 10, 100);
    }

    public static void CopyText(string text)
    {
        LastSelf = DateTime.UtcNow;
        Clipboard.SetDataObject(new DataObject(DataFormats.UnicodeText, text), true, 10, 100);
    }

    /// <summary>Copy an in-memory image (e.g. the editor's marked-up picture).</summary>
    public static void CopyBitmap(Bitmap src)
    {
        var png = new MemoryStream();
        src.Save(png, ImageFormat.Png);
        var data = new DataObject();
        data.SetData(DataFormats.Bitmap, true, new Bitmap(src));
        data.SetData("PNG", false, png);
        LastSelf = DateTime.UtcNow;
        Clipboard.SetDataObject(data, true, 10, 100);
    }

    /// <summary>Copy captures as files (paste into Explorer, LINE/Teams/Outlook as attachments).</summary>
    public static void CopyFiles(IEnumerable<string> paths)
    {
        LastSelf = DateTime.UtcNow;
        Clipboard.SetDataObject(FileData(paths), true, 10, 100);
    }

    public static DataObject FileData(IEnumerable<string> paths)
    {
        var sc = new StringCollection();
        sc.AddRange(paths.ToArray());
        var data = new DataObject();
        data.SetFileDropList(sc);
        data.SetData("Preferred DropEffect", new MemoryStream(BitConverter.GetBytes(1))); // 1 = copy
        return data;
    }

    public static bool OwnedByUs()
    {
        if ((DateTime.UtcNow - LastSelf).TotalMilliseconds < 1500) return true;
        var h = Native.GetClipboardOwner();
        if (h == IntPtr.Zero) return false;
        Native.GetWindowThreadProcessId(h, out uint pid);
        return pid == (uint)Environment.ProcessId;
    }
}

static class Native
{
    public const uint MOD_ALT = 1, MOD_CONTROL = 2, MOD_SHIFT = 4, MOD_WIN = 8, MOD_NOREPEAT = 0x4000;
    public const int WM_HOTKEY = 0x0312, WM_CLIPBOARDUPDATE = 0x031D, WM_DPICHANGED = 0x02E0;

    [DllImport("user32.dll", SetLastError = true)] public static extern bool RegisterHotKey(IntPtr hWnd, int id, uint mods, uint vk);
    [DllImport("user32.dll")] public static extern bool UnregisterHotKey(IntPtr hWnd, int id);
    [DllImport("user32.dll", SetLastError = true)] public static extern bool AddClipboardFormatListener(IntPtr hwnd);
    [DllImport("user32.dll")] public static extern bool RemoveClipboardFormatListener(IntPtr hwnd);
    [DllImport("user32.dll")] public static extern IntPtr GetClipboardOwner();
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("dwmapi.dll")] public static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int index);

    /// <summary>Put the window back in the always-on-top band if it has lost it (without moving / activating it).</summary>
    public static void KeepOnTop(IntPtr hwnd)
    {
        const int GWL_EXSTYLE = -20, WS_EX_TOPMOST = 0x8;
        const uint SWP_NOSIZE = 0x1, SWP_NOMOVE = 0x2, SWP_NOACTIVATE = 0x10, SWP_NOOWNERZORDER = 0x200;
        if ((GetWindowLong(hwnd, GWL_EXSTYLE) & WS_EX_TOPMOST) != 0) return;
        SetWindowPos(hwnd, new IntPtr(-1) /*HWND_TOPMOST*/, 0, 0, 0, 0, SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE | SWP_NOOWNERZORDER);
    }

    [DllImport("user32.dll")] static extern bool SetWindowDisplayAffinity(IntPtr hwnd, uint affinity);
    [DllImport("user32.dll")] static extern IntPtr MonitorFromPoint(Point pt, uint flags);
    [DllImport("shcore.dll")] static extern int GetDpiForMonitor(IntPtr hmon, int type, out uint dpiX, out uint dpiY);

    /// <summary>Leave this window out of screenshots (Windows 10 2004+); our own grabs see what is behind it.</summary>
    public static void ExcludeFromCapture(IntPtr hwnd)
    {
        try { SetWindowDisplayAffinity(hwnd, 0x11 /*WDA_EXCLUDEFROMCAPTURE*/); } catch { }
    }

    /// <summary>Effective DPI of the monitor containing a screen point.</summary>
    public static int DpiAt(Point p)
    {
        try
        {
            var mon = MonitorFromPoint(p, 2 /*MONITOR_DEFAULTTONEAREST*/);
            if (GetDpiForMonitor(mon, 0 /*MDT_EFFECTIVE_DPI*/, out uint x, out _) == 0 && x > 0) return (int)x;
        }
        catch { }
        return 96;
    }

    public static void RoundCorners(IntPtr hwnd)
    {
        int pref = 2; // DWMWCP_ROUND (Windows 11)
        try { DwmSetWindowAttribute(hwnd, 33, ref pref, 4); } catch { }
    }
}

static class Gfx
{
    public static readonly string IconFont =
        FontFamily.Families.Any(f => f.Name == "Segoe Fluent Icons") ? "Segoe Fluent Icons" : "Segoe MDL2 Assets";
    public static readonly string UiFont =
        FontFamily.Families.Any(f => f.Name == "Segoe UI") ? "Segoe UI" : "Tahoma"; // GDI font-links Thai automatically

    public const string EditGlyph = "\uE70F";   // pencil, in IconFont

    public static GraphicsPath Round(RectangleF r, float rad)
    {
        var p = new GraphicsPath();
        float d = rad * 2;
        if (d <= 0) { p.AddRectangle(r); return p; }
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    public static Rectangle Center(Size s, Rectangle box) =>
        new(box.X + (box.Width - s.Width) / 2, box.Y + (box.Height - s.Height) / 2, s.Width, s.Height);

    public static Bitmap Grab(Rectangle r, PixelFormat fmt)
    {
        var b = new Bitmap(r.Width, r.Height, fmt);
        using var g = Graphics.FromImage(b);
        g.CopyFromScreen(r.Location, Point.Empty, r.Size, CopyPixelOperation.SourceCopy);
        return b;
    }
}

static class Icons
{
    public static readonly Icon App = Make(32);

    static Icon Make(int n)
    {
        using var b = new Bitmap(n, n, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(b))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var gp = Gfx.Round(new RectangleF(1, 1, n - 2, n - 2), n * 0.24f))
            using (var br = new LinearGradientBrush(new Rectangle(0, 0, n, n), Color.FromArgb(96, 165, 250), Color.FromArgb(37, 99, 235), 45f))
                g.FillPath(br, gp);
            using var pen = new Pen(Color.White, n / 11f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
            float a = n * 0.25f, z = n * 0.75f, l = n * 0.17f;
            g.DrawLines(pen, new[] { new PointF(a, a + l), new PointF(a, a), new PointF(a + l, a) });
            g.DrawLines(pen, new[] { new PointF(z - l, a), new PointF(z, a), new PointF(z, a + l) });
            g.DrawLines(pen, new[] { new PointF(z, z - l), new PointF(z, z), new PointF(z - l, z) });
            g.DrawLines(pen, new[] { new PointF(a + l, z), new PointF(a, z), new PointF(a, z - l) });
            float r = n * 0.09f;
            g.FillEllipse(Brushes.White, n / 2f - r, n / 2f - r, r * 2, r * 2);
        }
        return Icon.FromHandle(b.GetHicon());
    }
}
